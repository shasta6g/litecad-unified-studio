using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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
        Application.Run(new InfiniCADBridgeForm());
    }
}

sealed class InfiniCADBridgeForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly string _workspaceDir;

    public InfiniCADBridgeForm()
    {
        Text = "InfiniCAD v0.1-beta — SolidCraft · LibreCAD · OrcaSlicer Interface Layer";
        Width = 1360;
        Height = 860;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(20, 24, 31);
        _workspaceDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "InfiniCAD", "Workspace");
        Directory.CreateDirectory(_workspaceDir);
        Controls.Add(_web);
        Load += OnFormLoad;
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        try
        {
            var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfiniCAD", "WebView2");
            Directory.CreateDirectory(userData);
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await _web.EnsureCoreWebView2Async(env);
            _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _web.CoreWebView2.WebMessageReceived += OnWebMessage;

            var htmlPath = Path.Combine(AppContext.BaseDirectory, "assets", "index.html");
            if (!File.Exists(htmlPath)) htmlPath = Path.Combine(AppContext.BaseDirectory, "index.html");
            if (File.Exists(htmlPath)) _web.CoreWebView2.Navigate(new Uri(htmlPath).AbsoluteUri);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"WebView2 startup error: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string? FindEngine(string engine)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDir = AppContext.BaseDirectory;

        string[] candidates = engine switch
        {
            "SolidCraft" => new[] {
                Path.Combine(local, "Programs", "SolidCraft", "solidcraft.exe"),
                Path.Combine(pf, "SolidCraft", "solidcraft.exe"),
                Path.Combine(appDir, "engines", "solidcraft", "solidcraft.exe")
            },
            "LibreCAD" => new[] {
                Path.Combine(pf86, "LibreCAD", "LibreCAD.exe"),
                Path.Combine(pf, "LibreCAD", "LibreCAD.exe"),
                Path.Combine(appDir, "engines", "librecad", "LibreCAD.exe")
            },
            "OrcaSlicer" => new[] {
                Path.Combine(pf, "OrcaSlicer", "orca-slicer.exe"),
                Path.Combine(local, "Programs", "OrcaSlicer", "orca-slicer.exe"),
                Path.Combine(pf86, "OrcaSlicer", "orca-slicer.exe"),
                Path.Combine(appDir, "engines", "orcaslicer", "orca-slicer.exe")
            },
            _ => Array.Empty<string>()
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;
        return null;
    }

    private void SendStatusToUI()
    {
        var payload = JsonSerializer.Serialize(new
        {
            type = "engineStatus",
            workspace = _workspaceDir,
            engines = new Dictionary<string, string?>
            {
                ["SolidCraft"] = FindEngine("SolidCraft"),
                ["LibreCAD"] = FindEngine("LibreCAD"),
                ["OrcaSlicer"] = FindEngine("OrcaSlicer")
            }
        });
        _web.CoreWebView2?.PostWebMessageAsString(payload);
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            var msgType = root.TryGetProperty("type", out var t) ? t.GetString() : "";

            if (msgType == "getStatus")
            {
                SendStatusToUI();
            }
            else if (msgType == "openWorkspace")
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_workspaceDir}\"") { UseShellExecute = true });
            }
            else if (msgType == "saveFile")
            {
                var fn = root.GetProperty("filename").GetString() ?? "export.txt";
                var ct = root.GetProperty("content").GetString() ?? "";
                var ext = Path.GetExtension(fn).TrimStart('.');
                using var dlg = new SaveFileDialog
                {
                    InitialDirectory = _workspaceDir,
                    FileName = fn,
                    Filter = string.IsNullOrEmpty(ext) ? "All files (*.*)|*.*" : $"{ext.ToUpperInvariant()} (*.{ext})|*.{ext}|All (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dlg.FileName, ct, Encoding.UTF8);
            }
            else if (msgType == "launchEngine")
            {
                var engine = root.GetProperty("engine").GetString() ?? "";
                var fn = root.TryGetProperty("filename", out var fEl) ? fEl.GetString() : null;
                var ct = root.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() : null;
                string? outPath = null;
                if (!string.IsNullOrEmpty(fn) && !string.IsNullOrEmpty(ct))
                {
                    outPath = Path.Combine(_workspaceDir, fn);
                    File.WriteAllText(outPath, ct, Encoding.UTF8);
                }
                var exe = FindEngine(engine);
                if (exe != null)
                {
                    // Launch natively in its own crash-isolated Windows process (NEVER SetParent!)
                    var args = string.IsNullOrEmpty(outPath) ? "" : $"\"{outPath}\"";
                    Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                }
                else if (engine == "SolidCraft")
                {
                    Process.Start(new ProcessStartInfo("https://solidcraft.io/app") { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show($"{engine} is not installed yet.\nClick 'Install Engines' in InfiniCAD to install the official x64 {engine} automatically.", $"InfiniCAD → {engine}", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                SendStatusToUI();
            }
            else if (msgType == "installEngines")
            {
                var cmd = engineInstallCmd();
                Process.Start(new ProcessStartInfo("powershell.exe", $"-NoExit -ExecutionPolicy Bypass -Command \"{cmd}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Bridge action failed: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string engineInstallCmd() =>
        "Write-Host 'Installing Official Windows x64 CAD & Slicer Engines...' -ForegroundColor Cyan; " +
        "winget install --id SoftFever.OrcaSlicer --architecture x64 -e --accept-source-agreements --accept-package-agreements; " +
        "winget install --id LibreCAD.LibreCAD -e --accept-source-agreements --accept-package-agreements; " +
        "Start-Process 'https://github.com/tangency-labs/solidcraft/releases'; " +
        "Write-Host 'Done! Click Refresh Status in InfiniCAD.' -ForegroundColor Green";
}
