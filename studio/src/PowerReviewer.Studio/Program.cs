using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using PowerReview.Harness;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace PowerReviewer.Studio;

public sealed class Program : Window
{
    private const string Origin = "https://studio.powerreview.local";
    private static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerReviewer");
    private readonly WebView2 _web = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, StudioDesk> _desks = [];
    private readonly HashSet<Task<string>> _active = [];
    private Task _arrangements = Task.CompletedTask;
    private StudioDesk _desk = null!;
    private bool _closing;
    private bool _closed;
    private readonly string? _capture;
    private readonly string? _config;
    private int _exitCode;
    private int _publishing;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            SearchPath.Prepare();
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
        Title = $"PowerReviewer Studio v{StudioDesk.Version}";
        Width = Math.Min(1560, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(980, SystemParameters.WorkArea.Height * .94);
        MinWidth = 940; MinHeight = 610;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new(6),
            GlassFrameThickness = new(0), UseAeroCaptionButtons = false, CornerRadius = new(0) });
        Content = _web;
        // This runs once the window is ours alone but not on screen yet, so its
        // first frame already has the workspace's colours.
        ExceptionDispatchInfo? unopened = null;
        SourceInitialized += (_, _) =>
        {
            try { Select(Arg("--workspace")); }
            catch (Exception ex) { unopened = ExceptionDispatchInfo.Capture(ex); }
        };
        Loaded += async (_, _) =>
        {
            try { unopened?.Throw(); await InitializeAsync(); }
            catch (Exception ex)
            {
                _exitCode = 1;
                if (_capture != null) await File.WriteAllTextAsync(_capture + ".error", ex.ToString());
                else if (ex is WebView2RuntimeNotFoundException)
                {
                    if (MessageBox.Show("Studio requires Microsoft Edge WebView2. Open the runtime download page?", Title,
                        MessageBoxButton.YesNo) == MessageBoxResult.Yes) OpenExternal("https://developer.microsoft.com/microsoft-edge/webview2/");
                }
                else MessageBox.Show(ex.Message, "Studio could not start");
                Close();
            }
        };
        Closing += async (_, e) =>
        {
            if (_closing) { e.Cancel = !_closed; return; }
            e.Cancel = true;
            if (_publishing != 0)
            {
                MessageBox.Show("Waiting for Azure DevOps to confirm your submission. Close Studio after it finishes.", Title);
                return;
            }
            if (_desks.Values.Any(d => d.Busy) && MessageBox.Show("AI is still working on a review or a question. Exit and interrupt it?", Title,
                MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _closing = true;
            await _stop.CancelAsync();
            await Task.WhenAll(_active.ToArray());
            _active.Clear();
            if (_web.CoreWebView2?.Source == Origin + "/index.html")
            {
                try
                {
                    var snapshot = await _web.ExecuteScriptAsync("window.studioArrangement?.()")
                        .WaitAsync(TimeSpan.FromSeconds(1));
                    using var layout = JsonDocument.Parse(snapshot);
                    if (layout.RootElement.ValueKind == JsonValueKind.Object)
                        await _desk.DispatchAsync("arrange", layout.RootElement);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Trace.TraceWarning("Saving layout: {0}", ex.Message); }
            }
            foreach (var d in _desks.Values) await d.DisposeAsync();
            _web.Dispose();
            _closed = true;
            _ = Dispatcher.BeginInvoke(Close);
        };
    }

    private void Select(string? workspace)
    {
        var files = new StudioFiles(workspace, _config);
        if (!_desks.TryGetValue(files.Workspace, out _desk!)) _desks[files.Workspace] = _desk = new(files);
        Dress();
    }

    // The window shows before the page does, and while it is being resized. Give
    // both the page's own background (--desk in theme.css), so nothing flashes white.
    private void Dress()
    {
        var (r, g, b) = _desk.Theme switch
        {
            "light" => ((byte)0xc8, (byte)0xca, (byte)0xc1),
            "graphite" => ((byte)0x0c, (byte)0x0d, (byte)0x0e),
            "wine" => ((byte)0x31, (byte)0x0e, (byte)0x1b),
            _ => ((byte)0x0d, (byte)0x28, (byte)0x24)
        };
        Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(r, g, b);
    }

    private async Task InitializeAsync()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!File.Exists(Path.Combine(assets, "index.html"))) throw new FileNotFoundException("Studio bundle missing. Rebuild the desktop project.");
        await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Path.Combine(Data, "WebView")));
        var core = _web.CoreWebView2;
        core.Settings.IsNonClientRegionSupportEnabled = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.SetVirtualHostNameToFolderMapping("studio.powerreview.local", assets, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Origin + "/index.html";
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated) OpenExternal(e.Uri); };
        core.DownloadStarting += (_, e) => e.Cancel = true;
        // Paste in Studio's own menus. Only this page runs here, and it asks when somebody clicks.
        core.PermissionRequested += (_, e) =>
        {
            if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.IsUserInitiated && e.Uri.StartsWith(Origin + "/", StringComparison.Ordinal))
                e.State = CoreWebView2PermissionState.Allow;
        };
        core.WebMessageReceived += Receive;
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.studioTheme={ReviewJson.Write(_desk.Theme)}");
        _web.Source = new Uri(Origin + "/index.html");
    }

    private static void OpenExternal(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    /// <param name="needs">Agents that can't go on without the user. They come before anything that is merely finished.</param>
    private void ShowAttention(int count, int needs)
    {
        var app = $"PowerReviewer Studio v{StudioDesk.Version}";
        Title = needs > 0 ? $"{(needs == 1 ? "An agent needs you" : $"{needs} agents need you")} · {app}" : count > 0 ? $"{count} AI ready · {app}" : app;
        TaskbarItemInfo ??= new();
        TaskbarItemInfo.Description = Title;
        if (count <= 0 && needs <= 0) { TaskbarItemInfo.Overlay = null; return; }
        var badge = new DrawingGroup();
        using (var canvas = badge.Open())
        {
            // Citron means "the AI did it" everywhere in Studio.
            var ink = new SolidColorBrush(Color.FromRgb(20, 17, 12));
            canvas.DrawEllipse(new SolidColorBrush(needs > 0 ? Color.FromRgb(255, 143, 168) : Color.FromRgb(243, 217, 91)), new Pen(ink, 1), new(8, 8), 7.5, 7.5);
            var pen = new Pen(ink, 2.2) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
            if (needs > 0) canvas.DrawGeometry(null, pen, Geometry.Parse("M5.6,5.8 A2.5,2.4 0 1 1 9.4,7.7 Q8,8.5 8,9.6 M8,12 L8,12.1"));
            else
            {
                canvas.DrawLine(pen, new(4, 8), new(7, 11));
                canvas.DrawLine(pen, new(7, 11), new(12, 5));
            }
        }
        TaskbarItemInfo.Overlay = new DrawingImage(badge);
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
            string method = root.Required("method");
            switch (method)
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
                case "attention": ShowAttention(p.GetProperty("count").GetInt32(), p.TryGetProperty("needs", out var needs) ? needs.GetInt32() : 0); break;
                case "switch": Select(p.Required("workspace")); break;
                case "path_leftovers": data = SearchPath.Leftovers(); break;
                case "path_cleanup": data = await Task.Run(() => SearchPath.Clean(Data)); break;
                default:
                    bool publishing = method is "vote" or "submit" or "pr_state";
                    if (publishing) _publishing++;
                    // Preserve WebView message order across asynchronous disk writes,
                    // including when a review is reopened or discarded immediately.
                    var prior = _arrangements;
                    var task = Task.Run(async () =>
                    {
                        if (method is "arrange" or "open" or "discard") await prior;
                        return await Bridge.DispatchAsync(desk, message, _stop.Token);
                    });
                    if (method == "arrange") _arrangements = task;
                    _active.Add(task);
                    try
                    {
                        var result = await task;
                        if (method == "settings" && desk == _desk) Dress();
                        if (!_closing) _web.CoreWebView2.PostWebMessageAsJson(result);
                    }
                    finally { _active.Remove(task); if (publishing) _publishing--; }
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
