using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace(Window window, WebView2 browser, bool development) : IDisposable
{
    private static readonly HashSet<string> Views = ["assets", "scene", "classes", "properties", "preview", "dump", "about", "map", "export-options"];
    private readonly Uri page = new(development ? "http://127.0.0.1:5173/" : "https://haruka.example/index.html");
    private CoreWebView2 core;
    private bool ready, busy, disposed;
    private string status = "就绪";
    private int progress;
    private string[] startupPaths = [];
    private AlacrittyLogWindow logWindow;

    public async Task Start(string[] paths)
    {
        startupPaths = paths;
        Logger.Default = new WorkspaceLogger(this);
        Properties.SettingsMigration.ImportPreviousSettings();
        ApplySettings();
        Logger.FileLogging = Settings.Default.enableFileLogging;
        var userTextMap = LoadTextMap(startup: true);
        Progress.Default = new Progress<int>(value =>
        {
            if (progress == value || !busy) return;
            progress = value;
            SendStatus();
        });
        Studio.StatusStripUpdate = SetStatus;
        UpdateConsole();
        StartMcp(startup: true);

        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HarukaStudio", "WebView2");
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
        await browser.EnsureCoreWebView2Async(environment);
        if (disposed) return;
        core = browser.CoreWebView2;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.NavigationStarting += (_, args) => { args.Cancel = !IsPage(args.Uri, false); };
        core.FrameNavigationStarting += (_, args) => { args.Cancel = !IsPage(args.Uri, true); };
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                MessageBox.Show(window, development ? "请启动 Vite 开发服务器后重新打开 HarukaStudio。" :
                    "无法加载工作台。请检查 web 目录。", "HarukaStudio", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        core.WebMessageReceived += OnMessage;
        core.AddWebResourceRequestedFilter(ResourceRoot + "*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += ServePreview;
        if (!development)
            core.SetVirtualHostNameToFolderMapping(page.Host, Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.Deny);
        core.Navigate(page.AbsoluteUri);
        await userTextMap;
    }

    private bool IsPage(string source, bool frame)
    {
        if (frame && source == "about:blank") return true;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            Uri.Compare(uri, page, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped, StringComparison.Ordinal) != 0)
            return false;
        return frame ? uri.Query.StartsWith("?view=", StringComparison.Ordinal) && Views.Contains(uri.Query[6..]) : uri.Query.Length == 0;
    }

    private async void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (disposed || !IsPage(args.Source, false)) return;
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            var message = doc.RootElement;
            var paths = args.AdditionalObjects?.OfType<CoreWebView2File>().Select(x => x.Path).Where(x => !string.IsNullOrEmpty(x)).ToArray();
            // Leave the WebView callback before showing a native dialog or touching the loaded workspace.
            await window.Dispatcher.InvokeAsync(() => { });
            if (disposed) return;
            var type = message.Text("type");
            var view = message.Text("view");
            if (type is "workspaceDrop" or "assetDrop" or "treeDrop" or "previewDrop" or "inspectorDrop")
            {
                if (paths is { Length: > 0 } && view != "map") await Load(paths);
                return;
            }
            switch (view)
            {
                case "": await HandleWorkspace(type, message); break;
                case "assets": HandleAssets(type, message); break;
                case "scene":
                case "classes": HandleTree(view, type, message); break;
                case "properties": if (type == "inspectorReady") SendInspector(); break;
                case "preview":
                case "dump": await HandlePreview(view, type, message); break;
                case "map": await HandleMap(type, message, paths); break;
                case "export-options": HandleOptions(type, message); break;
                case "about": HandleAbout(type, message); break;
            }
        }
        catch (JsonException) { }
        catch (Exception ex) { if (!disposed) Logger.Error(ex.Message); }
    }

    private void Send(object payload, string view = "")
    {
        if (!disposed && core != null)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { view, payload }));
    }

    private void SendStatus()
    {
        if (ready) Send(new { type = "status", text = status, progress, busy });
    }

    private void SetStatus(string message)
    {
        if (disposed) return;
        if (!window.Dispatcher.CheckAccess()) { window.Dispatcher.BeginInvoke(() => SetStatus(message)); return; }
        status = message;
        SendStatus();
    }

    private void ShowError(string message)
    {
        if (!showErrors || disposed) return;
        window.Dispatcher.BeginInvoke(() =>
        {
            if (!disposed) MessageBox.Show(window, message, "HarukaStudio 操作错误", MessageBoxButton.OK, MessageBoxImage.Error);
        });
    }

    private void SetLogStatus(LoggerEvent level)
    {
        if (level == LoggerEvent.Warning) SetStatus("处理时出现警告，请查看日志。");
        if (level == LoggerEvent.Error) SetStatus("操作出错，请查看日志。");
    }

    private async Task RunOperation(Func<Task> action)
    {
        if (busy || disposed) return;
        if (Studio.assetsManager.tokenSource.IsCancellationRequested) Studio.assetsManager.ResetCancellation();
        busy = true;
        SendStatus();
        SendMenus();
        if (activeDialog == "map") SendMapControls();
        try { await action(); }
        finally
        {
            busy = false;
            progress = 0;
            SendStatus();
            SendMenus();
            if (activeDialog == "map") SendMapControls();
        }
    }

    private void UpdateConsole()
    {
        if (Settings.Default.enableConsole && logWindow == null)
        {
            logWindow = AlacrittyLogWindow.TryOpen(new StatusLogger(this));
            if (logWindow != null) _ = CloseWithConsole(logWindow);
        }
        else if (!Settings.Default.enableConsole)
        {
            var previous = logWindow;
            logWindow = null;
            previous?.Dispose();
        }
    }

    private async Task CloseWithConsole(AlacrittyLogWindow terminal)
    {
        if (await terminal.WindowClosed && !disposed && logWindow == terminal) window.Close();
    }

    public void Dispose()
    {
        disposed = true;
        StopMcp();
        mapRefresh?.Cancel();
        mapCancellation?.Cancel();
        Studio.assetsManager.tokenSource.Cancel();
        ReleasePreviewImage();
        DisposeAudio();
        logWindow?.Dispose();
        browser.Dispose();
    }

    private sealed class WorkspaceLogger(Workspace owner) : ILogger
    {
        public void Log(LoggerEvent loggerEvent, string message)
        {
            if (owner.logWindow != null) owner.logWindow.Log(loggerEvent, message);
            owner.SetLogStatus(loggerEvent);
            if (loggerEvent == LoggerEvent.Error) owner.ShowError(message);
        }
    }

    private sealed class StatusLogger(Workspace owner) : ILogger
    {
        public void Log(LoggerEvent loggerEvent, string message) => owner.SetLogStatus(loggerEvent);
    }
}

internal static class MessageFields
{
    public static JsonElement Field(this JsonElement message, string name) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty(name, out var value) ? value : default;

    public static string Text(this JsonElement message, string name) =>
        message.Field(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";

    public static int Int(this JsonElement message, string name, int fallback = -1) =>
        message.Field(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : fallback;

    public static bool Flag(this JsonElement message, string name) => message.Field(name).ValueKind == JsonValueKind.True;
}
