using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
    // Crash-Free Safe Borderless Dock-Sync (NO SetParent GPU/WDDM deadlocks!)
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);

    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly WebView2 _solidCraftWeb = new() { Dock = DockStyle.Fill };
    private readonly WebView2 _bridgeWeb = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, (TabPage Tab, Panel Host, Process? Proc, IntPtr Hwnd)> _docked = new();
    private readonly string _workspaceDir;
    private CoreWebView2Environment? _wvEnv;
    private readonly System.Windows.Forms.Timer _syncTimer = new() { Interval = 180 };

    public InfiniCADUnifiedForm()
    {
        Text = "InfiniCAD v0.1-beta — SolidCraft · LibreCAD · OrcaSlicer";
        Width = 1520;
        Height = 940;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(20, 24, 31);
        _workspaceDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "InfiniCAD", "Workspace");
        Directory.CreateDirectory(_workspaceDir);

        // EXACT TAB ORDER: 1. SolidCraft -> 2. LibreCAD -> 3. OrcaSlicer -> 4. Bridge & Converters
        var tSC = new TabPage("SolidCraft") { BackColor = BackColor };
        tSC.Controls.Add(_solidCraftWeb);
        _tabs.TabPages.Add(tSC);

        foreach (var eng in new[] { "LibreCAD", "OrcaSlicer" })
        {
            var tp = new TabPage(eng) { BackColor = BackColor };
            var host = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
            var btn = new Button
            {
                Text = $"Launch {eng} inside this tab (or click Install Engines in Bridge)",
                ForeColor = Color.White, BackColor = Color.FromArgb(2, 132, 199),
                FlatStyle = FlatStyle.Flat, Width = 420, Height = 42
            };
            btn.Click += async (_, _) => await EnsureDockedEngineAsync(eng, null);
            host.Controls.Add(btn);
            host.Resize += (_, _) => { btn.Left = (host.Width - btn.Width) / 2; btn.Top = (host.Height - btn.Height) / 2; SyncActiveDockedWindow(); };
            tp.Controls.Add(host);
            _tabs.TabPages.Add(tp);
            _docked[eng] = (tp, host, null, IntPtr.Zero);
        }

        var tBridge = new TabPage("Bridge & Converters") { BackColor = BackColor };
        tBridge.Controls.Add(_bridgeWeb);
        _tabs.TabPages.Add(tBridge);

        _tabs.SelectedIndexChanged += async (_, _) =>
        {
            var cur = _tabs.SelectedTab?.Text ?? "";
            HideAllDockedExcept(cur);
            if (_docked.ContainsKey(cur))
            {
                if (_docked[cur].Proc == null || _docked[cur].Proc!.HasExited)
                    await EnsureDockedEngineAsync(cur, null);
                else
                    SyncActiveDockedWindow();
            }
        };

        Controls.Add(_tabs);
        Load += OnFormLoad;
        Move += (_, _) => SyncActiveDockedWindow();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) HideAllDockedExcept(""); else SyncActiveDockedWindow(); };
        Activated += (_, _) => SyncActiveDockedWindow();
        _syncTimer.Tick += (_, _) => SyncActiveDockedWindow();
        _syncTimer.Start();

        FormClosing += (_, _) =>
        {
            _syncTimer.Stop();
            foreach (var kv in _docked.Values)
                try { if (kv.Proc != null && !kv.Proc.HasExited) kv.Proc.Kill(true); } catch { }
        };
    }

    private async Task<CoreWebView2Environment> GetEnvAsync()
    {
        if (_wvEnv != null) return _wvEnv;
        var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "WebView2");
        Directory.CreateDirectory(userData);
        _wvEnv = await CoreWebView2Environment.CreateAsync(null, userData);
        return _wvEnv;
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        try
        {
            var env = await GetEnvAsync();
            // Tab 1: Real official SolidCraft running natively inside Tab 1 via WebView2!
            await _solidCraftWeb.EnsureCoreWebView2Async(env);
            _solidCraftWeb.CoreWebView2.Navigate("https://solidcraft.io/app");

            // Tab 4: InfiniCAD Bridge & Converters (STEP Analyzer, 3D->DXF, Image->DXF/SVG)
            await _bridgeWeb.EnsureCoreWebView2Async(env);
            _bridgeWeb.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _bridgeWeb.CoreWebView2.WebMessageReceived += OnBridgeMessage;
            var htmlPath = Path.Combine(AppContext.BaseDirectory, "assets", "index.html");
            if (!File.Exists(htmlPath)) htmlPath = Path.Combine(AppContext.BaseDirectory, "index.html");
            if (File.Exists(htmlPath)) _bridgeWeb.CoreWebView2.Navigate(new Uri(htmlPath).AbsoluteUri);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Startup error: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string? FindEngineExe(string engine)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDir = AppContext.BaseDirectory;
        string[] paths = engine switch
        {
            "LibreCAD" => new[] { Path.Combine(pf86, "LibreCAD", "LibreCAD.exe"), Path.Combine(pf, "LibreCAD", "LibreCAD.exe"), Path.Combine(appDir, "engines", "librecad", "LibreCAD.exe") },
            "OrcaSlicer" => new[] { Path.Combine(pf, "OrcaSlicer", "orca-slicer.exe"), Path.Combine(local, "Programs", "OrcaSlicer", "orca-slicer.exe"), Path.Combine(pf86, "OrcaSlicer", "orca-slicer.exe"), Path.Combine(appDir, "engines", "orcaslicer", "orca-slicer.exe") },
            _ => Array.Empty<string>()
        };
        foreach (var p in paths) if (File.Exists(p)) return p;
        return null;
    }

    private void HideAllDockedExcept(string active)
    {
        foreach (var kv in _docked)
            if (kv.Key != active && kv.Value.Hwnd != IntPtr.Zero && IsWindow(kv.Value.Hwnd))
                ShowWindow(kv.Value.Hwnd, SW_HIDE);
    }

    private void SyncActiveDockedWindow()
    {
        if (WindowState == FormWindowState.Minimized) return;
        var cur = _tabs.SelectedTab?.Text ?? "";
        if (!_docked.TryGetValue(cur, out var slot) || slot.Hwnd == IntPtr.Zero || !IsWindow(slot.Hwnd)) return;
        var pt = slot.Host.PointToScreen(Point.Empty);
        if (slot.Host.Width < 50 || slot.Host.Height < 50) return;
        ShowWindow(slot.Hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(slot.Hwnd, IntPtr.Zero, pt.X, pt.Y, slot.Host.Width, slot.Host.Height, SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private async Task EnsureDockedEngineAsync(string engine, string? fileArg)
    {
        if (!_docked.TryGetValue(engine, out var slot)) return;
        var exe = FindEngineExe(engine);
        if (exe == null)
        {
            var r = MessageBox.Show($"{engine} is not installed yet.\n\nInstall the official Windows x64 {engine} now?", $"InfiniCAD — Install {engine}", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) RunEngineInstaller(engine);
            return;
        }
        try
        {
            if (slot.Proc != null && !slot.Proc.HasExited && !string.IsNullOrEmpty(fileArg))
            {
                // Pass file cleanly to running instance
                Process.Start(new ProcessStartInfo(exe, $"\"{fileArg}\"") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                _tabs.SelectedTab = slot.Tab;
                SyncActiveDockedWindow();
                return;
            }
            var proc = Process.Start(new ProcessStartInfo(exe, string.IsNullOrEmpty(fileArg) ? "" : $"\"{fileArg}\"") { WorkingDirectory = Path.GetDirectoryName(exe) });
            if (proc == null) return;
            _tabs.SelectedTab = slot.Tab;

            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 100 && hwnd == IntPtr.Zero; i++)
            {
                await Task.Delay(120);
                if (proc.HasExited) break;
                proc.Refresh();
                hwnd = proc.MainWindowHandle;
            }
            if (hwnd != IntPtr.Zero)
            {
                // Strip title bar & thick border ONLY (NO SetParent -> 100% crash-free GPU!)
                int style = GetWindowLong(hwnd, GWL_STYLE);
                SetWindowLong(hwnd, GWL_STYLE, style & ~WS_CAPTION & ~WS_THICKFRAME);
                _docked[engine] = (slot.Tab, slot.Host, proc, hwnd);
                HideAllDockedExcept(engine);
                SyncActiveDockedWindow();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not dock {engine}: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void RunEngineInstaller(string? onlyEngine = null)
    {
        var sb = new StringBuilder("Write-Host 'Installing Official Windows x64 Engines for InfiniCAD...' -ForegroundColor Cyan; ");
        if (onlyEngine == null || onlyEngine == "OrcaSlicer")
            sb.Append("winget install --id SoftFever.OrcaSlicer --architecture x64 -e --accept-source-agreements --accept-package-agreements; ");
        if (onlyEngine == null || onlyEngine == "LibreCAD")
            sb.Append("winget install --id LibreCAD.LibreCAD -e --accept-source-agreements --accept-package-agreements; ");
        sb.Append("Write-Host 'Done! Switch tabs in InfiniCAD to launch.' -ForegroundColor Green");
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoExit -ExecutionPolicy Bypass -Command \"{sb}\"") { UseShellExecute = true });
    }

    private void SendStatusToBridge()
    {
        var payload = JsonSerializer.Serialize(new
        {
            type = "engineStatus",
            workspace = _workspaceDir,
            engines = new Dictionary<string, string?>
            {
                ["SolidCraft"] = "Built-in Tab (solidcraft.io/app)",
                ["LibreCAD"] = FindEngineExe("LibreCAD"),
                ["OrcaSlicer"] = FindEngineExe("OrcaSlicer")
            }
        });
        _bridgeWeb.CoreWebView2?.PostWebMessageAsString(payload);
    }

    private async void OnBridgeMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            var msgType = root.TryGetProperty("type", out var t) ? t.GetString() : "";
            if (msgType == "getStatus") SendStatusToBridge();
            else if (msgType == "openWorkspace") Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_workspaceDir}\"") { UseShellExecute = true });
            else if (msgType == "installEngines") RunEngineInstaller(null);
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
                if (eng == "SolidCraft") { _tabs.SelectedIndex = 0; HideAllDockedExcept("SolidCraft"); }
                else await EnsureDockedEngineAsync(eng, outPath);
            }
        }
        catch { }
    }
}
