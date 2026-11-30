using System;
using System.Drawing;
using System.IO;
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
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            MessageBox.Show($"Recovered from error: {e.ExceptionObject}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Application.Run(new InfiniCADForm());
    }
}

sealed class InfiniCADForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    public InfiniCADForm()
    {
        Text = "InfiniCAD v0.1-beta — Inbuilt 3D CAD, STEP Analyzer, 2D DXF & Slicer";
        Width = 1480;
        Height = 900;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 28, 34);
        Controls.Add(_web);
        Load += OnFormLoad;
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        try
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InfiniCAD", "WebView2"
            );
            Directory.CreateDirectory(userData);
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await _web.EnsureCoreWebView2Async(env);
            _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _web.CoreWebView2.WebMessageReceived += OnWebMessage;

            var htmlPath = Path.Combine(AppContext.BaseDirectory, "assets", "index.html");
            if (!File.Exists(htmlPath)) htmlPath = Path.Combine(AppContext.BaseDirectory, "index.html");
            if (File.Exists(htmlPath))
                _web.CoreWebView2.Navigate(new Uri(htmlPath).AbsoluteUri);
            else
                MessageBox.Show("Missing assets\\index.html in application folder.", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Startup error: {ex.Message}", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            var msgType = root.TryGetProperty("type", out var t) ? t.GetString() : "";
            if (msgType == "saveFile")
            {
                var fn = root.GetProperty("filename").GetString() ?? "export.txt";
                var ct = root.GetProperty("content").GetString() ?? "";
                var ext = Path.GetExtension(fn).TrimStart('.');
                using var dlg = new SaveFileDialog
                {
                    FileName = fn,
                    Filter = string.IsNullOrEmpty(ext) ? "All files (*.*)|*.*" : $"{ext.ToUpperInvariant()} (*.{ext})|*.{ext}|All (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    File.WriteAllText(dlg.FileName, ct, Encoding.UTF8);
            }
            else if (msgType == "launchEngine")
            {
                var fn = root.GetProperty("filename").GetString() ?? "export.stl";
                var ct = root.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() : null;
                var tmp = Path.Combine(Path.GetTempPath(), "InfiniCAD");
                Directory.CreateDirectory(tmp);
                var op = Path.Combine(tmp, fn);
                if (!string.IsNullOrEmpty(ct)) File.WriteAllText(op, ct, Encoding.UTF8);
                MessageBox.Show($"Exported {fn} to:\n{op}\n\nAll 3D, STEP Analyzer, 2D DXF, and Slicer tools are built right into InfiniCAD.", "InfiniCAD", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch { }
    }
}
