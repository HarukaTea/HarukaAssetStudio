using System.IO;
using System.Text.Json;
using System.Windows;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace(Window window) : IDisposable
{
    private bool busy, disposed;
    private string status = "就绪";
    private int progress;
    private AlacrittyLogWindow logWindow;

    private Task Initialize()
    {
        Logger.Default = new WorkspaceLogger(this);
        Properties.SettingsMigration.ImportPreviousSettings();
        ApplySettings();
        Logger.FileLogging = Settings.Default.enableFileLogging;
        var bundledText = LoadTextMap(startup: true);
        Progress.Default = new Progress<int>(value =>
        {
            if (progress == value || !busy) return;
            progress = value;
            SendStatus();
        });
        Studio.StatusStripUpdate = SetStatus;
        UpdateConsole();
        return bundledText;
    }

    private async Task DispatchMessage(JsonElement message)
    {
        var type = message.Text("type");
        var view = message.Text("view");
        switch (view)
        {
            case "": await HandleWorkspace(type, message); break;
            case "assets": HandleAssets(type, message); break;
            case "scene":
            case "classes": HandleTree(view, type, message); break;
            case "properties": if (type == "inspectorReady") SendInspector(); break;
            case "preview":
            case "dump": await HandlePreview(view, type, message); break;
            case "map": await HandleMap(type, message); break;
            case "export-options": HandleOptions(type, message); break;
            case "about": HandleAbout(type, message); break;
        }
    }

    private void SendStatus()
    {
        Send(new { type = "status", text = status, progress, busy });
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
            if (disposed) return;
            SetStatus(message);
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
        if (await terminal.WindowClosed && !disposed && logWindow == terminal) Quit();
    }

    public void Dispose()
    {
        disposed = true;
        mapRefresh?.Cancel();
        Studio.assetsManager.tokenSource.Cancel();
        ReleasePreviewImage();
        DisposeAudio();
        logWindow?.Dispose();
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
