using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using ClaudeUsage.Services;

namespace ClaudeUsage;

public partial class MainWindow : Window
{
    private bool _installingUpdate;
    private DesktopUpdater? _updater;
    private readonly WindowPlacement _placement;
    public MainWindow()
    {
        InitializeComponent();
        _placement = new WindowPlacement(this);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await webView.EnsureCoreWebView2Async();
        }
        catch
        {
            return;
        }

        if (webView.CoreWebView2 is null)
            return;

        // Page links (About modal, update banner) use target="_blank". Route those new-window requests
        // to the user's default browser instead of letting WebView2 spawn its own popup window.
        webView.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
        webView.CoreWebView2.WebMessageReceived += OnDesktopMessage;
        _updater = ((App)Application.Current).Updater;
        if (_updater is not null) _updater.StateChanged += OnUpdateStateChanged;

        var port = ((App)Application.Current).SettingsService.Current.ServerPort;
        var vx = typeof(MainWindow).Assembly.GetName().Version;
        var ver = vx is null ? "0" : $"{vx.Major}.{vx.Minor}.{vx.Build}";
        webView.Source = new Uri($"http://localhost:{port}/?v={ver}");
    }

    private bool IsTrustedUpdatePage(string? messageSource = null)
    {
        var port = ((App)Application.Current).SettingsService.Current.ServerPort;
        return DesktopUpdateBridgePolicy.IsTrustedPage(messageSource ?? webView.CoreWebView2?.Source,
            webView.CoreWebView2?.Source, port);
    }

    private void OnUpdateStateChanged(DesktopUpdateState state)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() => SendUpdateState(state)));
    }

    private void SendUpdateState(DesktopUpdateState state)
    {
        try
        {
            if (!IsTrustedUpdatePage() || (_installingUpdate && state.Status != "installing")) return;
            webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "desktop-update-state",
                state
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The window/browser can close between queueing a progress event and dispatching it.
        }
    }

    private async void OnDesktopMessage(object? sender,
        Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsTrustedUpdatePage(e.Source) || _updater is null) return;
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            if (!json.RootElement.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
            switch (type.GetString())
            {
                case "updates:subscribe":
                    SendUpdateState(_updater.Current);
                    break;
                case "updates:check":
                    if (!_installingUpdate)
                    {
                        await _updater.CheckAsync();
                        // Also acknowledge checks skipped by the service's request cooldown.
                        SendUpdateState(_updater.Current);
                    }
                    break;
                case "updates:install":
                    if (_installingUpdate) return;
                    _installingUpdate = true;
                    SendUpdateState(new DesktopUpdateState("installing", _updater.Current.Version, null,
                        "Preparing update. CU will restart shortly.", UpdateRelease.ReleasesPage));
                    try
                    {
                        var ready = await _updater.GetReadyUpdateAsync();
                        await UpdateInstaller.StartAsync(ready.InstallerPath, ready.Version, ready.Sha256);
                        ((App)Application.Current).Quit();
                    }
                    catch
                    {
                        _installingUpdate = false;
                        SendUpdateState(new DesktopUpdateState("error", _updater.Current.Version, null,
                            "Update could not start safely. CU is still running. Try again later or use the download page.",
                            UpdateRelease.ReleasesPage));
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or OperationCanceledException)
        {
            // Ignore malformed bridge messages; never turn them into installation parameters.
        }
    }

    private void OnNewWindowRequested(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;   // don't open a WebView2 popup
        try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); }
        catch { /* no browser / blocked: opening a link must never crash the host */ }
    }

    public void OpenSettings()
    {
        if (webView.CoreWebView2 is { } cw2)
            _ = cw2.ExecuteScriptAsync("typeof window.openSettings === 'function' && window.openSettings()");
    }

    public void SaveWindowPlacement() => _placement.Save();
    public bool ResetWindowPlacement() => _placement.Reset();

    protected override void OnClosing(CancelEventArgs e)
    {
        _placement.Save();
        var app = (App)Application.Current;
        if (!app.IsQuitting && app.TrayIconAvailable && app.SettingsService.Current.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _placement.Dispose();
        if (_updater is not null) _updater.StateChanged -= OnUpdateStateChanged;
        if (webView.CoreWebView2 is { } core) core.WebMessageReceived -= OnDesktopMessage;
        // Do NOT call Application.Shutdown() here. The server and tray run for the full
        // application lifetime -- only App.Quit() (tray "Quit") should stop them.
        // Calling Shutdown() here was the bug: it killed Kestrel whenever CloseToTray
        // was false and the user clicked X, even though the server should keep serving.
        base.OnClosed(e);
    }
}
