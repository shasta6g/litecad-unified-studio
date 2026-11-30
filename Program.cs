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

namespace LiteCADUnified;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new UnifiedShellForm());
    }
}

sealed class UnifiedShellForm : Form
{
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly WebView2 _studioWeb = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, (TabPage Tab, Panel Host, Process? Proc, IntPtr Hwnd)> _engines = new();

    private static string GetWebView2UserDataFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "WebView2");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public UnifiedShellForm()
    {
        Text = "InfiniCAD — Parametric CAD + LibreCAD + OrcaSlicer + SolidCraft";
        Size = new Size(1600, 960);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(11, 14, 20);

        var studioTab = new TabPage("InfiniCAD Studio (Parametric + Mesh)");
        studioTab.Controls.Add(_studioWeb);
        _tabs.TabPages.Add(studioTab);

        AddEngineTab("librecad", "2D Drafting (LibreCAD)");
        AddEngineTab("orcaslicer", "3D Slicer (OrcaSlicer)");
        AddEngineTab("solidcraft", "B-Rep SolidCAD (SolidCraft)");

        _tabs.SelectedIndexChanged += async (_, _) =>
        {
            if (_tabs.SelectedTab == null) return;
            foreach (var kv in _engines)
                if (kv.Value.Tab == _tabs.SelectedTab && kv.Value.Proc == null)
                    await LaunchEmbeddedEngineAsync(kv.Key, null);
        };

        Controls.Add(_tabs);
        Load += OnFormLoad;
        FormClosing += (_, _) =>
        {
            foreach (var kv in _engines.Values)
            {
                try { if (kv.Proc != null && !kv.Proc.HasExited) kv.Proc.Kill(true); } catch { }
            }
        };
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, GetWebView2UserDataFolder());
        await _studioWeb.EnsureCoreWebView2Async(env);
        _studioWeb.CoreWebView2.WebMessageReceived += OnWebMessage;
        var htmlPath = Path.Combine(AppContext.BaseDirectory, "assets", "studio.html");
        if (!File.Exists(htmlPath)) htmlPath = Path.Combine(AppContext.BaseDirectory, "index.html");
        if (File.Exists(htmlPath)) _studioWeb.CoreWebView2.Navigate(new Uri(htmlPath).AbsoluteUri);
        else _studioWeb.NavigateToString("<html><body style='background:#0b0e14;color:#e6edf3;font-family:sans-serif;padding:40px'><h2>assets/studio.html missing</h2></body></html>");
    }

    private void AddEngineTab(string key, string title)
    {
        var tab = new TabPage(title) { BackColor = Color.FromArgb(11, 14, 20) };
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(11, 14, 20) };
        host.Resize += (_, _) =>
        {
            if (_engines.TryGetValue(key, out var e) && e.Hwnd != IntPtr.Zero)
                MoveWindow(e.Hwnd, 0, 0, host.Width, host.Height, true);
        };
        tab.Controls.Add(host);
        _tabs.TabPages.Add(tab);
        _engines[key] = (tab, host, null, IntPtr.Zero);
    }

    private static string? ResolveEngineExe(string engine)
    {
        var baseDir = Path.Combine(AppContext.BaseDirectory, "engines", engine);
        if (!Directory.Exists(baseDir)) return null;
        string[] candidates = engine switch
        {
            "orcaslicer" => new[] { "orca-slicer.exe", "OrcaSlicer.exe" },
            "librecad" => new[] { "LibreCAD.exe", "librecad.exe" },
            "solidcraft" => new[] { "solidcraft.exe", "SolidCraft.exe" },
            _ => Array.Empty<string>()
        };
        foreach (var c in candidates)
        {
            var hit = Directory.GetFiles(baseDir, c, SearchOption.AllDirectories);
            if (hit.Length > 0) return hit[0];
        }
        return null;
    }

    private async Task LaunchEmbeddedEngineAsync(string engine, string? fileArg)
    {
        if (!_engines.TryGetValue(engine, out var slot)) return;
        if (slot.Proc != null && !slot.Proc.HasExited) return;

        var exe = ResolveEngineExe(engine);
        if (exe == null)
        {
            if (engine == "solidcraft")
            {
                if (slot.Host.Controls.Count == 0)
                {
                    var wv = new WebView2 { Dock = DockStyle.Fill };
                    slot.Host.Controls.Add(wv);
                    var env = await CoreWebView2Environment.CreateAsync(null, GetWebView2UserDataFolder());
                    await wv.EnsureCoreWebView2Async(env);
                    wv.CoreWebView2.Navigate("https://solidcraft.io/app");
                }
                return;
            }
            MessageBox.Show($"{engine} engine not bundled in engines\\{engine}. Run Build_InfiniCAD_Installer.ps1 to bundle all engines.", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            Arguments = fileArg != null ? $"\"{fileArg}\"" : ""
        };
        var proc = Process.Start(psi);
        if (proc == null) return;

        IntPtr hwnd = IntPtr.Zero;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(250);
            if (proc.HasExited) break;
            proc.Refresh();
            if (proc.MainWindowHandle != IntPtr.Zero) { hwnd = proc.MainWindowHandle; break; }
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)proc.Id) { hwnd = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (hwnd != IntPtr.Zero) break;
        }

        if (hwnd != IntPtr.Zero)
        {
            SetParent(hwnd, slot.Host.Handle);
            int style = GetWindowLong(hwnd, GWL_STYLE);
            SetWindowLong(hwnd, GWL_STYLE, style & ~WS_CAPTION & ~WS_THICKFRAME);
            MoveWindow(hwnd, 0, 0, slot.Host.Width, slot.Host.Height, true);
        }
        _engines[engine] = (slot.Tab, slot.Host, proc, hwnd);
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString();
            if (action == "launchEngine")
            {
                var engine = root.GetProperty("engine").GetString() ?? "";
                string? tempFile = null;
                if (root.TryGetProperty("payload", out var payload) && root.TryGetProperty("filename", out var fn))
                {
                    var tmpDir = Path.Combine(Path.GetTempPath(), "InfiniCAD");
                    Directory.CreateDirectory(tmpDir);
                    tempFile = Path.Combine(tmpDir, fn.GetString() ?? "model.stl");
                    await File.WriteAllTextAsync(tempFile, payload.GetString() ?? "", Encoding.UTF8);
                }
                if (_engines.TryGetValue(engine, out var slot))
                {
                    _tabs.SelectedTab = slot.Tab;
                    await LaunchEmbeddedEngineAsync(engine, tempFile);
                }
            }
            else if (action == "setTab")
            {
                var engine = root.GetProperty("engine").GetString() ?? "";
                if (_engines.TryGetValue(engine, out var slot)) _tabs.SelectedTab = slot.Tab;
            }
        }
        catch { }
    }
}
