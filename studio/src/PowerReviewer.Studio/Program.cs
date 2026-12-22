using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using PowerReview.Harness;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Shell;

namespace PowerReviewer.Studio;

public sealed class Program : Window
{
    private const string Origin = "https://studio.powerreview.local";
    private readonly WebView2 _web = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, StudioDesk> _desks = [];
    private StudioDesk _desk = null!;
    private bool _closing;
    private readonly string? _capture;
    private readonly string? _config;
    private int _exitCode;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var app = new Application();
            var window = new Program(args);
            using var instance = new Mutex(true, "Local\\PowerReviewerStudio-" + ReviewJson.Hash(Environment.UserName + window._capture)[..20], out bool owned);
            if (!owned) { MessageBox.Show("Studio is already running.", "PowerReviewer Studio"); return 1; }
            app.Run(window);
            return window._exitCode;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "PowerReviewer Studio"); return 1; }
    }

    private Program(string[] args)
    {
        string? Arg(string name) => Array.IndexOf(args, name) is var ix && ix >= 0 ? args.ElementAtOrDefault(ix + 1) : null;
        _capture = Arg("--capture");
        _config = Arg("--config");
        Title = "PowerReviewer Studio";
        Width = Math.Min(1560, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(980, SystemParameters.WorkArea.Height * .94);
        MinWidth = 940; MinHeight = 610;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new(6),
            GlassFrameThickness = new(0), UseAeroCaptionButtons = false, CornerRadius = new(0) });
        Content = _web;
        Loaded += async (_, _) =>
        {
            try { Select(Arg("--workspace")); await InitializeAsync(); }
            catch (Exception ex)
            {
                _exitCode = 1;
                if (_capture != null) await File.WriteAllTextAsync(_capture + ".error", ex.ToString());
                else MessageBox.Show(ex.Message, "Studio could not start");
                Close();
            }
        };
        Closing += async (_, e) =>
        {
            if (_closing) return;
            e.Cancel = true;
            if (_desks.Values.Any(d => d.Busy) && MessageBox.Show("There are active reviews. Exit and interrupt them?", Title,
                MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _closing = true;
            await _stop.CancelAsync();
            foreach (var d in _desks.Values) await d.DisposeAsync();
            _web.Dispose();
            _ = Dispatcher.BeginInvoke(Close);
        };
    }

    private void Select(string? workspace)
    {
        var files = new StudioFiles(workspace, _config);
        if (!_desks.TryGetValue(files.Workspace, out _desk!)) _desks[files.Workspace] = _desk = new(files);
    }

    private async Task InitializeAsync()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!File.Exists(Path.Combine(assets, "index.html"))) throw new FileNotFoundException("Studio bundle missing. Rebuild the desktop project.");
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerReviewer", "WebView");
        await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, data));
        var core = _web.CoreWebView2;
        core.Settings.IsNonClientRegionSupportEnabled = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.SetVirtualHostNameToFolderMapping("studio.powerreview.local", assets, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin + "/", StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.WebMessageReceived += Receive;
        _web.Source = new Uri(Origin + "/index.html");
    }

    private static void OpenExternal(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closing || e.Source != Origin + "/index.html") return;
        var message = e.WebMessageAsJson;
        int id = 0;
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            id = root.GetProperty("id").GetInt32();
            var p = root.GetProperty("params");
            object? data = true;
            var desk = _desk;
            switch (root.Required("method"))
            {
                case "window":
                    switch (p.Required("action"))
                    {
                        case "minimize": WindowState = WindowState.Minimized; break;
                        case "maximize": WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
                        case "close": Close(); return;
                    }
                    break;
                case "ready":
                    if (_capture != null)
                    {
                        await using (var file = File.Create(_capture))
                            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
                        Close(); return;
                    }
                    break;
                case "browse":
                    var picker = new OpenFileDialog { Filter = "Text and Markdown|*.md;*.markdown;*.mdx;*.txt;*.log;*.json;*.yaml;*.cs;*.ts;*.html|All files|*.*" };
                    data = picker.ShowDialog(this) == true ? picker.FileName : null;
                    break;
                case "folder":
                    var folder = new OpenFolderDialog();
                    data = folder.ShowDialog(this) == true ? folder.FolderName : null;
                    break;
                case "external": OpenExternal(p.Required("url")); break;
                case "switch": Select(p.Required("workspace")); break;
                default:
                    var result = await Task.Run(() => Bridge.DispatchAsync(desk, message, _stop.Token));
                    if (!_closing) _web.CoreWebView2.PostWebMessageAsJson(result);
                    return;
            }
            if (!_closing) _web.CoreWebView2.PostWebMessageAsJson(ReviewJson.Write(new { id, data }));
        }
        catch (Exception ex)
        {
            if (!_closing) _web.CoreWebView2.PostWebMessageAsJson(ReviewJson.Write(new { id, error = ex.Message }));
        }
    }
}
