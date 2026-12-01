using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace InfiniCAD;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show($"Recovered from UI error: {e.Exception.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Application.Run(new InfiniCADUnifiedForm());
    }
}

sealed class InfiniCADUnifiedForm : Form
{
    // True In-App Owned Borderless Containment (zero taskbar clutter, locked Z-order, zero SetParent GPU deadlocks)
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hWinEventHook);
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const int OBJID_WINDOW = 0;

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOZORDER = 0x0004;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    private const int SidebarExpandedWidth = 316;
    private const int SidebarCollapsedWidth = 42;

    private sealed class DockSlot
    {
        public required TabPage Tab { get; init; }
        public required Panel Host { get; init; }
        public required Label StatusLabel { get; init; }
        public required Button LaunchButton { get; init; }
        public Process? Proc { get; set; }
        public IntPtr Hwnd { get; set; } = IntPtr.Zero;
        public Rectangle LastBounds { get; set; } = Rectangle.Empty;
        public bool IsLaunching { get; set; }
    }

    private readonly TabControl _tabs = new()
    {
        Dock = DockStyle.Fill,
        DrawMode = TabDrawMode.OwnerDrawFixed,
        SizeMode = TabSizeMode.Fixed,
        ItemSize = new Size(176, 36),
        Padding = new Point(12, 6)
    };
    private readonly Panel _sidebarPanel = new()
    {
        Dock = DockStyle.Right,
        Width = SidebarExpandedWidth,
        BackColor = Color.FromArgb(13, 18, 29)
    };
    private readonly WebView2 _sidebarWeb = new() { Dock = DockStyle.Fill };
    private readonly WebView2 _bridgeWeb = new() { Dock = DockStyle.Fill };

    private readonly Dictionary<string, DockSlot> _docked = new();
    private readonly string _workspaceDir;
    private readonly string _localEnginesDir;
    private CoreWebView2Environment? _wvEnv;
    private readonly System.Windows.Forms.Timer _syncTimer = new() { Interval = 35 };
    private bool _sidebarCollapsed = false;
    private string? _lastModelSummaryJson;
    private string _scRenderer = "cpu"; // "cpu" (crash-free default), "vulkan", or "dx12"
    private readonly string _settingsFile;

    public InfiniCADUnifiedForm()
    {
        Text = "InfiniCAD v0.1-beta — SolidCraft · CADCraft · OrcaSlicer";
        Width = 1560;
        Height = 950;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(11, 16, 27);
        _workspaceDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "InfiniCAD", "Workspace");
        _localEnginesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "engines");
        Directory.CreateDirectory(_workspaceDir);
        Directory.CreateDirectory(_localEnginesDir);
        _settingsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "settings.json");
        LoadSettings();

        try
        {
            var icoPath = ResolveAsset("infinicad.ico");
            if (File.Exists(icoPath)) Icon = new Icon(icoPath);
        }
        catch { }

        _tabs.DrawItem += OnDrawTabItem;

        // EXACT TAB ORDER: 1. SolidCraft -> 2. CADCraft -> 3. OrcaSlicer -> 4. Bridge & Converters
        // ALL THREE run the FULL NATIVE Windows x64 Desktop executables owned & contained inside InfiniCAD!
        foreach (var eng in new[] { "SolidCraft", "CADCraft", "OrcaSlicer" })
        {
            var tp = new TabPage(eng) { BackColor = Color.FromArgb(11, 16, 27) };
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(11, 16, 27) };
            var accent = eng switch
            {
                "SolidCraft" => Color.FromArgb(14, 165, 233),
                "CADCraft" => Color.FromArgb(16, 185, 129),
                _ => Color.FromArgb(20, 184, 166)
            };
            var lbl = new Label
            {
                Text = $"Embedding native {eng} inside InfiniCAD...",
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 10f, FontStyle.Regular),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Width = 420,
                Height = 28
            };
            var btn = new Button
            {
                Text = $"Launch Native {eng} inside InfiniCAD",
                ForeColor = Color.White,
                BackColor = Color.FromArgb(24, 34, 52),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                Width = 340,
                Height = 46,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = accent;
            btn.FlatAppearance.BorderSize = 1;
            btn.Click += async (_, _) => await EnsureDockedEngineAsync(eng, null);
            host.Controls.Add(lbl);
            host.Controls.Add(btn);
            host.Resize += (_, _) =>
            {
                btn.Left = Math.Max(12, (host.Width - btn.Width) / 2);
                btn.Top = Math.Max(12, (host.Height - btn.Height) / 2);
                lbl.Left = Math.Max(12, (host.Width - lbl.Width) / 2);
                lbl.Top = btn.Top - 36;
                SyncActiveDockedWindow(force: true);
            };
            tp.Controls.Add(host);
            _tabs.TabPages.Add(tp);
            _docked[eng] = new DockSlot { Tab = tp, Host = host, StatusLabel = lbl, LaunchButton = btn };
        }

        var tBridge = new TabPage("Bridge & Converters") { BackColor = Color.FromArgb(11, 16, 27) };
        tBridge.Controls.Add(_bridgeWeb);
        _tabs.TabPages.Add(tBridge);

        _sidebarPanel.Controls.Add(_sidebarWeb);

        _tabs.SelectedIndexChanged += async (_, _) =>
        {
            var cur = _tabs.SelectedTab?.Text ?? "";
            HideAllDockedExcept(cur);
            SendTabChangedToSidebar(cur);
            if (_docked.TryGetValue(cur, out var slot))
            {
                if (slot.Proc != null && !slot.Proc.HasExited && slot.Hwnd != IntPtr.Zero && IsWindow(slot.Hwnd))
                    SyncActiveDockedWindow(force: true);
                else if (FindEngineExe(cur) != null)
                    await EnsureDockedEngineAsync(cur, null);
            }
        };

        Controls.Add(_tabs);
        Controls.Add(_sidebarPanel);

        HandleCreated += (_, _) => { try { int v = 1; DwmSetWindowAttribute(Handle, 20, ref v, sizeof(int)); } catch { } };
        Load += OnFormLoad;
        Shown += OnFormShown;
        Move += (_, _) => SyncActiveDockedWindow(force: false);
        LocationChanged += (_, _) => SyncActiveDockedWindow(force: false);
        SizeChanged += (_, _) => { if (WindowState == FormWindowState.Minimized) HideAllDockedExcept(""); else SyncActiveDockedWindow(force: true); };
        Activated += (_, _) => SyncActiveDockedWindow(force: true);
        _syncTimer.Tick += (_, _) => SyncActiveDockedWindow(force: false);
        _syncTimer.Start();

        FormClosing += (_, _) =>
        {
            _syncTimer.Stop();
            foreach (var slot in _docked.Values)
                try { if (slot.Proc != null && !slot.Proc.HasExited) slot.Proc.Kill(true); } catch { }
        };
    }

    private void OnDrawTabItem(object? sender, DrawItemEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var tab = _tabs.TabPages[e.Index];
        bool selected = e.Index == _tabs.SelectedIndex;

        var bg = selected ? Color.FromArgb(26, 38, 58) : Color.FromArgb(13, 18, 29);
        using (var br = new SolidBrush(bg)) g.FillRectangle(br, e.Bounds);

        var rect = new Rectangle(e.Bounds.X + 3, e.Bounds.Y + 3, e.Bounds.Width - 6, e.Bounds.Height - 6);
        if (selected)
        {
            Color accent = tab.Text switch
            {
                "SolidCraft" => Color.FromArgb(56, 189, 248),
                "CADCraft" => Color.FromArgb(52, 211, 153),
                "OrcaSlicer" => Color.FromArgb(45, 212, 191),
                _ => Color.FromArgb(129, 140, 248)
            };
            using var pen = new Pen(Color.FromArgb(95, accent), 1f);
            g.DrawRectangle(pen, rect);
            using var bar = new SolidBrush(accent);
            g.FillRectangle(bar, rect.X + 10, rect.Bottom - 2, rect.Width - 20, 2);
        }

        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var font = new Font("Segoe UI", 9.5f, selected ? FontStyle.Bold : FontStyle.Regular);
        using var textBrush = new SolidBrush(selected ? Color.FromArgb(241, 245, 249) : Color.FromArgb(148, 163, 184));
        g.DrawString(tab.Text, font, textBrush, e.Bounds, sf);
    }

    private async Task<CoreWebView2Environment> GetEnvAsync()
    {
        if (_wvEnv != null) return _wvEnv;
        var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "WebView2");
        Directory.CreateDirectory(userData);
        _wvEnv = await CoreWebView2Environment.CreateAsync(null, userData);
        return _wvEnv;
    }

    private string ResolveAsset(string filename)
    {
        var p = Path.Combine(AppContext.BaseDirectory, "assets", filename);
        if (File.Exists(p)) return p;
        return Path.Combine(AppContext.BaseDirectory, filename);
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        try
        {
            var env = await GetEnvAsync();

            await _bridgeWeb.EnsureCoreWebView2Async(env);
            _bridgeWeb.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _bridgeWeb.CoreWebView2.WebMessageReceived += OnBridgeMessage;
            var bridgeHtml = ResolveAsset("index.html");
            if (File.Exists(bridgeHtml)) _bridgeWeb.CoreWebView2.Navigate(new Uri(bridgeHtml).AbsoluteUri);

            await _sidebarWeb.EnsureCoreWebView2Async(env);
            _sidebarWeb.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _sidebarWeb.CoreWebView2.WebMessageReceived += OnSidebarMessage;
            var sidebarHtml = ResolveAsset("sidebar.html");
            if (File.Exists(sidebarHtml)) _sidebarWeb.CoreWebView2.Navigate(new Uri(sidebarHtml).AbsoluteUri);


        }
        catch (Exception ex)
        {
            MessageBox.Show($"Startup error: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async void OnFormShown(object? sender, EventArgs e)
    {
        if (FindEngineExe("SolidCraft") != null)
            await EnsureDockedEngineAsync("SolidCraft", null);
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsFile)) return;
            using var d = JsonDocument.Parse(File.ReadAllText(_settingsFile));
            if (d.RootElement.TryGetProperty("scRenderer", out var r))
            {
                var v = r.GetString();
                if (v is "cpu" or "vulkan" or "dx12") _scRenderer = v;
            }
        }
        catch { }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new { scRenderer = _scRenderer }));
        }
        catch { }
    }

    private ProcessStartInfo BuildEngineStartInfo(string engine, string exe, string? fileArg)
    {
        var psi = new ProcessStartInfo(exe, string.IsNullOrEmpty(fileArg) ? "" : $"\"{fileArg}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (engine == "SolidCraft")
        {
            // Stable eframe window runner prevents swapchain/custom-titlebar crashes when docked
            psi.Environment["SOLIDCRAFT_WINDOW_RUNNER"] = "eframe";
            if (_scRenderer == "cpu")
            {
                // Official crash-free CPU software renderer (avoids Windows D3D12/Vulkan TDR GPU driver crashes)
                psi.Environment["SOLIDCRAFT_RENDERER"] = "cpu";
                psi.Environment["SOLIDCRAFT_GPU_PROBE"] = "off";
                psi.Environment["SOLIDCRAFT_SAFE_MODE"] = "1";
                psi.Environment.Remove("WGPU_BACKEND");
            }
            else if (_scRenderer == "vulkan")
            {
                psi.Environment.Remove("SOLIDCRAFT_RENDERER");
                psi.Environment.Remove("SOLIDCRAFT_SAFE_MODE");
                psi.Environment["WGPU_BACKEND"] = "vulkan";
            }
            else if (_scRenderer == "dx12")
            {
                psi.Environment.Remove("SOLIDCRAFT_RENDERER");
                psi.Environment.Remove("SOLIDCRAFT_SAFE_MODE");
                psi.Environment["WGPU_BACKEND"] = "dx12";
            }
        }
        return psi;
    }

    private string? FindEngineExe(string engine)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDir = AppContext.BaseDirectory;

        // 1. Prefer bundled {app}\engines\<engine>, then %LocalAppData%\InfiniCAD\engines\<engine>
        var pattern = engine switch { "SolidCraft" => "solidcraft.exe", "CADCraft" => "cadcraft.exe", "OrcaSlicer" => "orca-slicer.exe", _ => "*.exe" };
        foreach (var rootDir in new[] { Path.Combine(appDir, "engines", engine.ToLowerInvariant()), Path.Combine(_localEnginesDir, engine.ToLowerInvariant()) })
        {
            if (!Directory.Exists(rootDir)) continue;
            var hit = Directory.GetFiles(rootDir, pattern, SearchOption.AllDirectories)
                .FirstOrDefault(f => !Path.GetFileName(f).Contains("cli", StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }

        // 2. Fallback to standard Windows Program Files / LocalAppData install paths
        string[] paths = engine switch
        {
            "SolidCraft" => new[] { Path.Combine(pf, "SolidCraft", "solidcraft.exe"), Path.Combine(local, "Programs", "SolidCraft", "solidcraft.exe"), Path.Combine(local, "SolidCraft", "solidcraft.exe") },
            "CADCraft"   => new[] { Path.Combine(pf86, "CADCraft", "cadcraft.exe"), Path.Combine(pf, "CADCraft", "cadcraft.exe") },
            "OrcaSlicer" => new[] { Path.Combine(pf, "OrcaSlicer", "orca-slicer.exe"), Path.Combine(local, "Programs", "OrcaSlicer", "orca-slicer.exe"), Path.Combine(pf86, "OrcaSlicer", "orca-slicer.exe") },
            _ => Array.Empty<string>()
        };
        foreach (var p in paths) if (File.Exists(p)) return p;
        return null;
    }

    private IntPtr FindMainWindowForProcess(Process proc, string exeNameNoExt)
    {
        var candidatePids = new HashSet<uint> { (uint)proc.Id };
        try
        {
            foreach (var p in Process.GetProcessesByName(exeNameNoExt))
                candidatePids.Add((uint)p.Id);
        }
        catch { }

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;

        EnumWindows((hWnd, _) =>
        {
            if (hWnd == this.Handle || !IsWindowVisible(hWnd)) return true;
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (!candidatePids.Contains(pid)) return true;
            if (!GetWindowRect(hWnd, out var rc)) return true;
            long w = rc.Right - rc.Left;
            long h = rc.Bottom - rc.Top;
            // Skip tiny helper/splash windows (< 320x220)
            if (w >= 320 && h >= 220 && w * h > bestArea)
            {
                bestArea = w * h;
                best = hWnd;
            }
            return true;
        }, IntPtr.Zero);

        return best;
    }

    private void AttachWindowInsideInfiniCAD(IntPtr hwnd)
    {
        // Strip titlebar, borders, and system buttons; remove from Windows Taskbar; lock ownership to InfiniCAD
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));

        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle = (exStyle & ~WS_EX_APPWINDOW) | WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

        // Setting GWLP_HWNDPARENT to InfiniCAD's Handle makes InfiniCAD the owner:
        // - Locked to InfiniCAD's Z-order (never floats over unrelated apps)
        // - Automatically hides/minimizes with InfiniCAD
        // - Zero cross-process SetParent GPU deadlocks
        SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, this.Handle);
    }

    private void HideAllDockedExcept(string active)
    {
        foreach (var kv in _docked)
            if (kv.Key != active && kv.Value.Hwnd != IntPtr.Zero && IsWindow(kv.Value.Hwnd))
                ShowWindow(kv.Value.Hwnd, SW_HIDE);
    }

    private void SyncActiveDockedWindow(bool force)
    {
        if (WindowState == FormWindowState.Minimized || !Visible) return;
        var cur = _tabs.SelectedTab?.Text ?? "";
        if (!_docked.TryGetValue(cur, out var slot)) return;

        // If the previous handle closed (e.g. splash screen replaced by main window), re-discover seamlessly
        if ((slot.Hwnd == IntPtr.Zero || !IsWindow(slot.Hwnd)) && slot.Proc != null && !slot.Proc.HasExited)
        {
            var exe = FindEngineExe(cur);
            if (exe != null)
            {
                var found = FindMainWindowForProcess(slot.Proc, Path.GetFileNameWithoutExtension(exe));
                if (found != IntPtr.Zero)
                {
                    AttachWindowInsideInfiniCAD(found);
                    slot.Hwnd = found;
                    slot.LastBounds = Rectangle.Empty;
                    force = true;
                }
            }
        }

        if (slot.Hwnd == IntPtr.Zero || !IsWindow(slot.Hwnd)) return;
        if (slot.Host.Width < 50 || slot.Host.Height < 50) return;

        var pt = slot.Host.PointToScreen(Point.Empty);
        var bounds = new Rectangle(pt.X, pt.Y, slot.Host.Width, slot.Host.Height);
        if (!force && bounds == slot.LastBounds && IsWindowVisible(slot.Hwnd)) return;

        slot.LastBounds = bounds;
        ShowWindow(slot.Hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(slot.Hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOZORDER);
    }

    private async Task EnsureDockedEngineAsync(string engine, string? fileArg)
    {
        if (!_docked.TryGetValue(engine, out var slot) || slot.IsLaunching) return;
        var exe = FindEngineExe(engine);
        if (exe == null)
        {
            if (await ShowInstallPromptAsync(engine)) RunEngineInstaller(engine);
            return;
        }
        slot.IsLaunching = true;
        slot.StatusLabel.Text = $"Starting native {engine} inside InfiniCAD...";
        try
        {
            if (slot.Proc != null && !slot.Proc.HasExited && !string.IsNullOrEmpty(fileArg))
            {
                Process.Start(new ProcessStartInfo(exe, $"\"{fileArg}\"") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                _tabs.SelectedTab = slot.Tab;
                SyncActiveDockedWindow(force: true);
                return;
            }
            var proc = Process.Start(BuildEngineStartInfo(engine, exe, fileArg));
            if (proc == null) return;
            slot.Proc = proc;
            _tabs.SelectedTab = slot.Tab;

            var exeNoExt = Path.GetFileNameWithoutExtension(exe);
            IntPtr hwnd = IntPtr.Zero;
            WinEventDelegate hookProc = (_, _, h, idObj, _, _, _) =>
            {
                if (hwnd != IntPtr.Zero || idObj != OBJID_WINDOW || h == IntPtr.Zero || h == this.Handle) return;
                if (!GetWindowRect(h, out var rc)) return;
                if ((rc.Right - rc.Left) >= 320 && (rc.Bottom - rc.Top) >= 220)
                {
                    hwnd = h;
                    AttachWindowInsideInfiniCAD(h);
                    var pt = slot.Host.PointToScreen(Point.Empty);
                    SetWindowPos(h, IntPtr.Zero, pt.X, pt.Y, Math.Max(100, slot.Host.Width), Math.Max(100, slot.Host.Height), SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOZORDER);
                }
            };
            IntPtr hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, hookProc, (uint)proc.Id, 0, WINEVENT_OUTOFCONTEXT);
            try
            {
                for (int i = 0; i < 1200 && hwnd == IntPtr.Zero; i++)
                {
                    await Task.Delay(15);
                    if (proc.HasExited) break;
                    var found = FindMainWindowForProcess(proc, exeNoExt);
                    if (found != IntPtr.Zero) hwnd = found;
                }
            }
            finally
            {
                if (hook != IntPtr.Zero) UnhookWinEvent(hook);
                GC.KeepAlive(hookProc);
            }
            if (hwnd != IntPtr.Zero)
            {
                AttachWindowInsideInfiniCAD(hwnd);
                slot.Hwnd = hwnd;
                slot.LastBounds = Rectangle.Empty;
                HideAllDockedExcept(engine);
                SyncActiveDockedWindow(force: true);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not launch {engine}: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            slot.IsLaunching = false;
            slot.StatusLabel.Text = $"Native {engine} ready inside InfiniCAD";
        }
    }

    private async Task<bool> ShowInstallPromptAsync(string? targetEngine)
    {
        var html = ResolveAsset("install_prompt.html");
        if (!File.Exists(html))
        {
            var r = MessageBox.Show($"Install official Windows x64 {targetEngine ?? "CAD & Slicer engines"} now?", "InfiniCAD Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            return r == DialogResult.Yes;
        }

        var tcs = new TaskCompletionSource<bool>();
        using var dlg = new Form
        {
            Text = "InfiniCAD Setup",
            Width = 540,
            Height = 400,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Color.FromArgb(11, 16, 27),
            ShowInTaskbar = false
        };
        var wv = new WebView2 { Dock = DockStyle.Fill };
        dlg.Controls.Add(wv);
        dlg.Load += async (_, _) =>
        {
            try
            {
                var env = await GetEnvAsync();
                await wv.EnsureCoreWebView2Async(env);
                wv.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                wv.CoreWebView2.WebMessageReceived += (_, ev) =>
                {
                    try
                    {
                        using var d = JsonDocument.Parse(ev.TryGetWebMessageAsString());
                        var t = d.RootElement.TryGetProperty("type", out var tp) ? tp.GetString() : "";
                        if (t == "ready")
                        {
                            var init = JsonSerializer.Serialize(new
                            {
                                type = "init",
                                target = targetEngine,
                                engines = new Dictionary<string, string?>
                                {
                                    ["SolidCraft"] = FindEngineExe("SolidCraft"),
                                    ["CADCraft"] = FindEngineExe("CADCraft"),
                                    ["OrcaSlicer"] = FindEngineExe("OrcaSlicer")
                                }
                            });
                            wv.CoreWebView2.PostWebMessageAsString(init);
                        }
                        else if (t == "confirm") { tcs.TrySetResult(true); dlg.Close(); }
                        else if (t == "cancel") { tcs.TrySetResult(false); dlg.Close(); }
                    }
                    catch { }
                };
                wv.CoreWebView2.Navigate(new Uri(html).AbsoluteUri);
            }
            catch { tcs.TrySetResult(false); dlg.Close(); }
        };
        dlg.FormClosed += (_, _) => tcs.TrySetResult(false);
        HideAllDockedExcept("");
        dlg.ShowDialog(this);
        SyncActiveDockedWindow(force: true);
        return await tcs.Task;
    }

    private void RunEngineInstaller(string? onlyEngine = null)
    {
        var scDest = Path.Combine(_localEnginesDir, "solidcraft");
        var sb = new StringBuilder("$ErrorActionPreference='Continue'; Write-Host 'Installing Full Native Windows x64 Engines...' -ForegroundColor Cyan; ");
        if (onlyEngine == null || onlyEngine == "SolidCraft")
        {
            sb.Append($"Write-Host '[SolidCraft] Fetching official Windows x64 desktop build...' -ForegroundColor Yellow; ");
            sb.Append("$rel = Invoke-RestMethod 'https://api.github.com/repos/tangency-labs/solidcraft/releases/latest' -Headers @{'User-Agent'='InfiniCAD'}; ");
            sb.Append("$a = $rel.assets | Where-Object { $_.name -match '^solidcraft-.*windows-x64-portable\\.zip$' -or $_.name -eq 'solidcraft-windows-x64-portable.zip' } | Select-Object -First 1; ");
            sb.Append($"if ($a) {{ $z = Join-Path $env:TEMP $a.name; Invoke-WebRequest $a.browser_download_url -OutFile $z; New-Item -ItemType Directory -Force -Path '{scDest}' | Out-Null; Expand-Archive -Path $z -DestinationPath '{scDest}' -Force; Remove-Item $z -Force; Write-Host 'SolidCraft x64 installed!' -ForegroundColor Green }} else {{ Write-Host 'Could not find SolidCraft x64 portable zip' -ForegroundColor Red }}; ");
        }
        if (onlyEngine == null || onlyEngine == "CADCraft")
            sb.Append("Write-Host '[CADCraft] Installing official CADCraft...' -ForegroundColor Yellow; $ccRel = Invoke-RestMethod 'https://api.github.com/repos/storytold/cadcraft/releases/latest' -Headers @{'User-Agent'='InfiniCAD'}; $ca = $ccRel.assets | Where-Object { $_.name -match '^cadcraft-.*windows-x64-portable\\.zip$' } | Select-Object -First 1; if ($ca) { $cz = Join-Path $env:TEMP $ca.name; Invoke-WebRequest $ca.browser_download_url -OutFile $cz; New-Item -ItemType Directory -Force -Path '" + Path.Combine(_localEnginesDir, "cadcraft") + "' | Out-Null; Expand-Archive -Path $cz -DestinationPath '" + Path.Combine(_localEnginesDir, "cadcraft") + "' -Force; Remove-Item $cz -Force; Write-Host 'CADCraft x64 installed!' -ForegroundColor Green }; ");
        if (onlyEngine == null || onlyEngine == "OrcaSlicer")
            sb.Append("Write-Host '[OrcaSlicer] Installing official Windows x64 OrcaSlicer...' -ForegroundColor Yellow; winget install --id SoftFever.OrcaSlicer --architecture x64 -e --accept-source-agreements --accept-package-agreements; ");
        sb.Append("Write-Host 'Done! Click Refresh Status or switch tabs in InfiniCAD.' -ForegroundColor Green");
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoExit -ExecutionPolicy Bypass -Command \"{sb}\"") { UseShellExecute = true });
    }

    private string BuildStatusPayload() => JsonSerializer.Serialize(new
    {
        type = "engineStatus",
        workspace = _workspaceDir,
        scRenderer = _scRenderer,
        engines = new Dictionary<string, string?>
        {
            ["SolidCraft"] = FindEngineExe("SolidCraft"),
            ["CADCraft"] = FindEngineExe("CADCraft"),
            ["OrcaSlicer"] = FindEngineExe("OrcaSlicer")
        }
    });

    private void SendStatusToAll()
    {
        var payload = BuildStatusPayload();
        _bridgeWeb.CoreWebView2?.PostWebMessageAsString(payload);
        _sidebarWeb.CoreWebView2?.PostWebMessageAsString(payload);
    }

    private void SendTabChangedToSidebar(string tabName)
    {
        var payload = JsonSerializer.Serialize(new { type = "tabChanged", tab = tabName, collapsed = _sidebarCollapsed });
        _sidebarWeb.CoreWebView2?.PostWebMessageAsString(payload);
    }

    private void SetSidebarCollapsed(bool collapsed)
    {
        _sidebarCollapsed = collapsed;
        _sidebarPanel.Width = collapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;
        SendTabChangedToSidebar(_tabs.SelectedTab?.Text ?? "SolidCraft");
        SyncActiveDockedWindow(force: true);
    }

    private void SwitchToTab(string tabName)
    {
        foreach (TabPage tp in _tabs.TabPages)
        {
            if (string.Equals(tp.Text, tabName, StringComparison.OrdinalIgnoreCase))
            {
                _tabs.SelectedTab = tp;
                return;
            }
        }
    }

    private async void OnSidebarMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var raw = e.TryGetWebMessageAsString();
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var msgType = root.TryGetProperty("type", out var t) ? t.GetString() : "";

            if (msgType == "sidebarReady")
            {
                _sidebarWeb.CoreWebView2?.PostWebMessageAsString(BuildStatusPayload());
                SendTabChangedToSidebar(_tabs.SelectedTab?.Text ?? "SolidCraft");
                if (!string.IsNullOrEmpty(_lastModelSummaryJson))
                    _sidebarWeb.CoreWebView2?.PostWebMessageAsString(_lastModelSummaryJson);
            }
            else if (msgType == "toggleSidebar")
            {
                bool next = root.TryGetProperty("collapsed", out var c) ? c.GetBoolean() : !_sidebarCollapsed;
                SetSidebarCollapsed(next);
            }
            else if (msgType == "switchTab")
            {
                var target = root.TryGetProperty("tab", out var tb) ? tb.GetString() ?? "" : "";
                SwitchToTab(target);
            }
            else if (msgType == "getStatus") SendStatusToAll();
            else if (msgType == "openWorkspace") Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_workspaceDir}\"") { UseShellExecute = true });
            else if (msgType == "installEngines")
            {
                var only = root.TryGetProperty("engine", out var en) ? en.GetString() : null;
                var target = string.IsNullOrEmpty(only) ? null : only;
                if (await ShowInstallPromptAsync(target)) RunEngineInstaller(target);
            }
            else if (msgType == "setScRenderer")
            {
                var mode = root.TryGetProperty("mode", out var m) ? m.GetString() : "cpu";
                if (mode is "cpu" or "vulkan" or "dx12")
                {
                    _scRenderer = mode;
                    SaveSettings();
                    if (_docked.TryGetValue("SolidCraft", out var scSlot))
                    {
                        try { if (scSlot.Proc != null && !scSlot.Proc.HasExited) scSlot.Proc.Kill(true); } catch { }
                        scSlot.Proc = null;
                        scSlot.Hwnd = IntPtr.Zero;
                        scSlot.LastBounds = Rectangle.Empty;
                    }
                    SendStatusToAll();
                    await EnsureDockedEngineAsync("SolidCraft", null);
                }
            }
            else if (msgType == "launchEngine")
            {
                var eng = root.GetProperty("engine").GetString() ?? "";
                await EnsureDockedEngineAsync(eng, null);
            }
            else if (msgType == "openModelDialog")
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Load .STEP or .STL into InfiniCAD",
                    Filter = "3D CAD Models (*.step;*.stp;*.stl)|*.step;*.stp;*.STEP;*.STP;*.stl;*.STL|All Files (*.*)|*.*",
                    InitialDirectory = _workspaceDir
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    var text = File.ReadAllText(dlg.FileName);
                    var payload = JsonSerializer.Serialize(new { type = "loadModelData", filename = Path.GetFileName(dlg.FileName), content = text });
                    _bridgeWeb.CoreWebView2?.PostWebMessageAsString(payload);
                }
            }
            else if (msgType == "openImageTracer")
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select Image to Trace → CADCraft (.DXF) / .SVG",
                    Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files (*.*)|*.*",
                    InitialDirectory = _workspaceDir
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    var ext = Path.GetExtension(dlg.FileName).TrimStart('.').ToLowerInvariant();
                    if (ext == "jpg") ext = "jpeg";
                    var b64 = Convert.ToBase64String(File.ReadAllBytes(dlg.FileName));
                    var dataUrl = $"data:image/{ext};base64,{b64}";
                    SwitchToTab("Bridge & Converters");
                    _bridgeWeb.CoreWebView2?.PostWebMessageAsString(JsonSerializer.Serialize(new { type = "openImageData", dataUrl }));
                }
                else
                {
                    SwitchToTab("Bridge & Converters");
                    _bridgeWeb.CoreWebView2?.PostWebMessageAsString(JsonSerializer.Serialize(new { type = "showImageOverlay" }));
                }
            }
            else if (msgType == "openDxfDialog")
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Open .DXF in CADCraft",
                    Filter = "DXF Drawings (*.dxf)|*.dxf;*.DXF|All Files (*.*)|*.*",
                    InitialDirectory = _workspaceDir
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    await EnsureDockedEngineAsync("CADCraft", dlg.FileName);
            }
            else if (msgType == "bridgeAction")
            {
                _bridgeWeb.CoreWebView2?.PostWebMessageAsString(raw);
            }
        }
        catch { }
    }

    private async void OnBridgeMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var raw = e.TryGetWebMessageAsString();
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var msgType = root.TryGetProperty("type", out var t) ? t.GetString() : "";
            if (msgType == "getStatus") SendStatusToAll();
            else if (msgType == "openWorkspace") Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_workspaceDir}\"") { UseShellExecute = true });
            else if (msgType == "installEngines") RunEngineInstaller(null);
            else if (msgType == "modelSummary")
            {
                _lastModelSummaryJson = raw;
                _sidebarWeb.CoreWebView2?.PostWebMessageAsString(raw);
            }
            else if (msgType == "saveFile")
            {
                var fn = root.GetProperty("filename").GetString() ?? "export.txt";
                var ct = root.GetProperty("content").GetString() ?? "";
                using var dlg = new SaveFileDialog { InitialDirectory = _workspaceDir, FileName = fn };
                if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dlg.FileName, ct, Encoding.UTF8);
            }
            else if (msgType == "launchEngine")
            {
                var eng = root.GetProperty("engine").GetString() ?? "";
                var fn = root.TryGetProperty("filename", out var fEl) ? fEl.GetString() : null;
                var ct = root.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() : null;
                string? outPath = null;
                if (!string.IsNullOrEmpty(fn) && !string.IsNullOrEmpty(ct))
                {
                    outPath = Path.Combine(_workspaceDir, fn);
                    File.WriteAllText(outPath, ct, Encoding.UTF8);
                }
                await EnsureDockedEngineAsync(eng, outPath);
            }
        }
        catch { }
    }
}
