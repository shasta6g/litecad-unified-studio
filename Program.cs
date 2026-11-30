using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
    // Crash-Free Safe Borderless Dock-Sync (NO SetParent GPU deadlocks, NO WebView2 WebGPU crash!)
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
    private readonly WebView2 _bridgeWeb = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, (TabPage Tab, Panel Host, Process? Proc, IntPtr Hwnd)> _docked = new();
    private readonly string _workspaceDir;
    private readonly string _localEnginesDir;
    private CoreWebView2Environment? _wvEnv;
    private readonly System.Windows.Forms.Timer _syncTimer = new() { Interval = 180 };

    public InfiniCADUnifiedForm()
    {
        Text = "InfiniCAD v0.1-beta — Full Native SolidCraft · LibreCAD · OrcaSlicer";
        Width = 1520;
        Height = 940;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(20, 24, 31);
        _workspaceDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "InfiniCAD", "Workspace");
        _localEnginesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "engines");
        Directory.CreateDirectory(_workspaceDir);
        Directory.CreateDirectory(_localEnginesDir);

        // EXACT TAB ORDER: 1. SolidCraft -> 2. LibreCAD -> 3. OrcaSlicer -> 4. Bridge & Converters
        // ALL THREE run the FULL NATIVE Windows x64 Desktop executables (NEVER WebView2 WebGPU!)
        foreach (var eng in new[] { "SolidCraft", "LibreCAD", "OrcaSlicer" })
        {
            var tp = new TabPage(eng) { BackColor = BackColor };
            var host = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
            var btn = new Button
            {
                Text = $"Launch Full Native {eng} (x64) inside this tab",
                ForeColor = Color.White, BackColor = Color.FromArgb(2, 132, 199),
                FlatStyle = FlatStyle.Flat, Width = 380, Height = 44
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
                if (_docked[cur].Proc != null && !_docked[cur].Proc!.HasExited) SyncActiveDockedWindow();
                else if (FindEngineExe(cur) != null) await EnsureDockedEngineAsync(cur, null);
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
            await _bridgeWeb.EnsureCoreWebView2Async(env);
            _bridgeWeb.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _bridgeWeb.CoreWebView2.WebMessageReceived += OnBridgeMessage;
            var htmlPath = Path.Combine(AppContext.BaseDirectory, "assets", "index.html");
            if (!File.Exists(htmlPath)) htmlPath = Path.Combine(AppContext.BaseDirectory, "index.html");
            if (File.Exists(htmlPath)) _bridgeWeb.CoreWebView2.Navigate(new Uri(htmlPath).AbsoluteUri);
            if (FindEngineExe("SolidCraft") != null) await EnsureDockedEngineAsync("SolidCraft", null);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Startup error: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private string? FindEngineExe(string engine)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDir = AppContext.BaseDirectory;

        // 1. Check %LocalAppData%\InfiniCAD\engines\<engine> recursively (auto-installed portable x64 builds)
        var pattern = engine switch { "SolidCraft" => "solidcraft.exe", "LibreCAD" => "LibreCAD.exe", "OrcaSlicer" => "orca-slicer.exe", _ => "*.exe" };
        foreach (var rootDir in new[] { Path.Combine(_localEnginesDir, engine.ToLowerInvariant()), Path.Combine(appDir, "engines", engine.ToLowerInvariant()) })
        {
            if (!Directory.Exists(rootDir)) continue;
            var hit = Directory.GetFiles(rootDir, pattern, SearchOption.AllDirectories)
                .FirstOrDefault(f => !Path.GetFileName(f).Contains("cli", StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }

        // 2. Check standard Windows Program Files / LocalAppData install paths
        string[] paths = engine switch
        {
            "SolidCraft" => new[] { Path.Combine(pf, "SolidCraft", "solidcraft.exe"), Path.Combine(local, "Programs", "SolidCraft", "solidcraft.exe"), Path.Combine(local, "SolidCraft", "solidcraft.exe") },
            "LibreCAD"   => new[] { Path.Combine(pf86, "LibreCAD", "LibreCAD.exe"), Path.Combine(pf, "LibreCAD", "LibreCAD.exe") },
            "OrcaSlicer" => new[] { Path.Combine(pf, "OrcaSlicer", "orca-slicer.exe"), Path.Combine(local, "Programs", "OrcaSlicer", "orca-slicer.exe"), Path.Combine(pf86, "OrcaSlicer", "orca-slicer.exe") },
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
            var r = MessageBox.Show($"Full native Windows x64 {engine} is not installed yet.\n\nDownload & install the official x64 {engine} automatically now?", $"InfiniCAD — Install {engine}", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) RunEngineInstaller(engine);
            return;
        }
        try
        {
            if (slot.Proc != null && !slot.Proc.HasExited && !string.IsNullOrEmpty(fileArg))
            {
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
                int style = GetWindowLong(hwnd, GWL_STYLE);
                SetWindowLong(hwnd, GWL_STYLE, style & ~WS_CAPTION & ~WS_THICKFRAME);
                _docked[engine] = (slot.Tab, slot.Host, proc, hwnd);
                HideAllDockedExcept(engine);
                SyncActiveDockedWindow();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not launch {engine}: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RunEngineInstaller(string? onlyEngine = null)
    {
        var scDest = Path.Combine(_localEnginesDir, "solidcraft");
        var sb = new StringBuilder("$ErrorActionPreference='Continue'; Write-Host 'Installing Full Native Windows x64 Engines...' -ForegroundColor Cyan; ");
        if (onlyEngine == null || onlyEngine == "SolidCraft")
        {
            // Downloads the exact official Windows x64 SolidCraft desktop portable build (never ARM64, never WebView2 WASM!)
            sb.Append($"Write-Host '[SolidCraft] Fetching official Windows x64 desktop build...' -ForegroundColor Yellow; ");
            sb.Append("$rel = Invoke-RestMethod 'https://api.github.com/repos/tangency-labs/solidcraft/releases/latest' -Headers @{'User-Agent'='InfiniCAD'}; ");
            sb.Append("$a = $rel.assets | Where-Object { $_.name -match '^solidcraft-.*windows-x64-portable\\.zip$' -or $_.name -eq 'solidcraft-windows-x64-portable.zip' } | Select-Object -First 1; ");
            sb.Append($"if ($a) {{ $z = Join-Path $env:TEMP $a.name; Invoke-WebRequest $a.browser_download_url -OutFile $z; New-Item -ItemType Directory -Force -Path '{scDest}' | Out-Null; Expand-Archive -Path $z -DestinationPath '{scDest}' -Force; Remove-Item $z -Force; Write-Host 'SolidCraft x64 installed!' -ForegroundColor Green }} else {{ Write-Host 'Could not find SolidCraft x64 portable zip' -ForegroundColor Red }}; ");
        }
        if (onlyEngine == null || onlyEngine == "LibreCAD")
            sb.Append("Write-Host '[LibreCAD] Installing official LibreCAD...' -ForegroundColor Yellow; winget install --id LibreCAD.LibreCAD -e --accept-source-agreements --accept-package-agreements; ");
        if (onlyEngine == null || onlyEngine == "OrcaSlicer")
            sb.Append("Write-Host '[OrcaSlicer] Installing official Windows x64 OrcaSlicer...' -ForegroundColor Yellow; winget install --id SoftFever.OrcaSlicer --architecture x64 -e --accept-source-agreements --accept-package-agreements; ");
        sb.Append("Write-Host 'Done! Click Refresh Status or switch tabs in InfiniCAD.' -ForegroundColor Green");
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
                ["SolidCraft"] = FindEngineExe("SolidCraft"),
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
                await EnsureDockedEngineAsync(eng, outPath);
            }
        }
        catch { }
    }
}
