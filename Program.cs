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
    private const int WS_CHILD = 0x40000000;

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly WebView2 _studioWeb = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, (TabPage Tab, Panel Host, Process? Proc, IntPtr Hwnd)> _engines = new();

    public UnifiedShellForm()
    {
        Text = "LiteCAD Unified Studio — STEP Analyzer + SolidCraft + LibreCAD + OrcaSlicer";
        Width = 1520;
        Height = 940;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 28, 34);

        var tStudio = new TabPage("LiteCAD Studio (STEP / FilletXpert)") { BackColor = BackColor };
        tStudio.Controls.Add(_studioWeb);
        _tabs.TabPages.Add(tStudio);

        foreach (var name in new[] { "SolidCraft", "LibreCAD", "OrcaSlicer" })
        {
            var tp = new TabPage(name) { BackColor = BackColor };
            var host = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
            var lbl = new Label
            {
                Text = $"Click to launch bundled {name} inside this tab (or send a file from LiteCAD Studio).",
                ForeColor = Color.LightGray, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter
            };
            host.Controls.Add(lbl);
            tp.Controls.Add(host);
            _tabs.TabPages.Add(tp);
            _engines[name] = (tp, host, null, IntPtr.Zero);
            host.Resize += (_, _) => ResizeEmbedded(name);
        }

        _tabs.SelectedIndexChanged += async (_, _) =>
        {
            var title = _tabs.SelectedTab?.Text ?? "";
            if (_engines.ContainsKey(title) && _engines[title].Proc == null)
                await LaunchEmbeddedEngineAsync(title, null);
            else if (_engines.ContainsKey(title))
                ResizeEmbedded(title);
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
        await _studioWeb.EnsureCoreWebView2Async();
        _studioWeb.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _studioWeb.CoreWebView2.WebMessageReceived += OnWebMessage;
        var htmlPath = Path.Combine(AppContext.BaseDirectory, "assets", "index.html");
        if (File.Exists(htmlPath)) _studioWeb.CoreWebView2.Navigate(new Uri(htmlPath).AbsoluteUri);
    }

    private static string? ResolveBundledExe(string engine)
    {
        var baseDir = AppContext.BaseDirectory;
        var map = new Dictionary<string, string[]>
        {
            ["OrcaSlicer"] = new[] { Path.Combine(baseDir, "engines", "orcaslicer", "orca-slicer.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OrcaSlicer", "orca-slicer.exe") },
            ["LibreCAD"]   = new[] { Path.Combine(baseDir, "engines", "librecad", "LibreCAD.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreCAD", "LibreCAD.exe") },
            ["SolidCraft"] = new[] { Path.Combine(baseDir, "engines", "solidcraft", "solidcraft.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "SolidCraft", "solidcraft.exe") }
        };
        if (map.TryGetValue(engine, out var paths))
            foreach (var p in paths) if (File.Exists(p)) return p;
        return null;
    }

    private void ResizeEmbedded(string engine)
    {
        if (!_engines.TryGetValue(engine, out var slot) || slot.Hwnd == IntPtr.Zero) return;
        MoveWindow(slot.Hwnd, 0, 0, slot.Host.ClientSize.Width, slot.Host.ClientSize.Height, true);
    }

    private async Task LaunchEmbeddedEngineAsync(string engine, string? fileArg)
    {
        if (!_engines.TryGetValue(engine, out var slot)) return;
        var exe = ResolveBundledExe(engine);
        if (exe == null)
        {
            MessageBox.Show($"Bundled {engine} binary not found in engines\\{engine.ToLowerInvariant()}\\.\nRun Build_AllInOne_Installer.ps1 or the GitHub Actions workflow to bundle all 3 engines.", "LiteCAD Unified", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            if (slot.Proc != null && !slot.Proc.HasExited)
            {
                if (!string.IsNullOrEmpty(fileArg)) Process.Start(new ProcessStartInfo(exe, $"\"{fileArg}\"") { UseShellExecute = true });
                _tabs.SelectedTab = slot.Tab;
                return;
            }
            var psi = new ProcessStartInfo(exe, string.IsNullOrEmpty(fileArg) ? "" : $"\"{fileArg}\"") { WorkingDirectory = Path.GetDirectoryName(exe) };
            var proc = Process.Start(psi);
            if (proc == null) return;
            _tabs.SelectedTab = slot.Tab;

            // Wait up to 8s for engine main window handle and dock it inside the tab via Win32 SetParent!
            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 80 && hwnd == IntPtr.Zero; i++)
            {
                await Task.Delay(100);
                proc.Refresh();
                hwnd = proc.MainWindowHandle;
            }
            if (hwnd != IntPtr.Zero)
            {
                slot.Host.Controls.Clear();
                int style = GetWindowLong(hwnd, GWL_STYLE);
                SetWindowLong(hwnd, GWL_STYLE, (style & ~WS_CAPTION & ~WS_THICKFRAME) | WS_CHILD);
                SetParent(hwnd, slot.Host.Handle);
                _engines[engine] = (slot.Tab, slot.Host, proc, hwnd);
                ResizeEmbedded(engine);
            }
            else
            {
                _engines[engine] = (slot.Tab, slot.Host, proc, IntPtr.Zero);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not embed {engine}: {ex.Message}", "LiteCAD Unified", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            var msgType = root.TryGetProperty("type", out var t) ? t.GetString() : "";
            if (msgType == "saveFile")
            {
                var filename = root.GetProperty("filename").GetString() ?? "export.txt";
                var content = root.GetProperty("content").GetString() ?? "";
                var ext = Path.GetExtension(filename).TrimStart('.');
                using var dlg = new SaveFileDialog { FileName = filename, Filter = string.IsNullOrEmpty(ext) ? "All files (*.*)|*.*" : $"{ext.ToUpperInvariant()} (*.{ext})|*.{ext}|All (*.*)|*.*" };
                if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dlg.FileName, content, Encoding.UTF8);
            }
            else if (msgType == "launchEngine")
            {
                var engine = root.GetProperty("engine").GetString() ?? "";
                var filename = root.GetProperty("filename").GetString() ?? "part.stl";
                var content = root.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() : null;
                var tmp = Path.Combine(Path.GetTempPath(), "LiteCADUnified"); Directory.CreateDirectory(tmp);
                var outPath = Path.Combine(tmp, filename);
                if (!string.IsNullOrEmpty(content)) File.WriteAllText(outPath, content, Encoding.UTF8);
                await LaunchEmbeddedEngineAsync(engine, outPath);
            }
        }
        catch { }
    }
}
