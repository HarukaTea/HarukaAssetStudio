using System.IO;
using System.Text;
using System.Text.Json;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private Stream nativeOutput;
    private bool quitting;

    // Each stdout frame is a UTF-8 JSON header, LF, then exactly 'length' binary bytes.
    // Keep stdout exclusive to the protocol even when a decoder logs to the console.
    public async Task RunNative(string[] paths)
    {
        nativeOutput = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        var bundledText = Initialize();
        SendChrome();
        SendMenus();
        SendStatus();
        var startup = Load(paths);
        SendAssetState();
        SendTreeState("scene");
        SendTreeState("classes");
        while (await input.ReadLineAsync() is { } line)
        {
            // Operations set 'busy' before yielding. Keep reading so Cancel works during a load.
            using var message = JsonDocument.Parse(line);
            _ = NativeCommand(message.RootElement.Clone());
        }
        Studio.assetsManager.tokenSource.Cancel();
        mapCancellation?.Cancel();
        await Task.WhenAll(startup, bundledText);
        while (busy) await Task.Delay(25);
    }

    private async Task NativeCommand(JsonElement message)
    {
        try
        {
            switch (message.Text("type"))
            {
                case "loadPaths":
                    await Load(message.Field("paths").EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray());
                    break;
                case "mapPaths" when activeDialog == "map" && !busy:
                    await OpenMapFiles(message.Field("paths").EnumerateArray().Select(x => x.GetString()).ToArray(), message.Text("slot") switch { "main" => false, "other" => true, _ => mainMap != null });
                    break;
                case "exportTo" when !busy:
                    if (message.Int("revision") != assetRevision || message.Int("selectionRevision") != selectionRevision)
                    {
                        SetStatus("所选资源已改变，请重新选择导出目标。");
                        break;
                    }
                    await ExportSelection("selected", ExportType.Convert, destination: message.Text("directory"));
                    break;
                default:
                    await DispatchMessage(message);
                    break;
            }
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    private void Quit()
    {
        Send(new { type = "quit" });
        quitting = true;
        Studio.assetsManager.tokenSource.Cancel();
        mapCancellation?.Cancel();
    }

    private void Send(object payload, string view = "", byte[] bytes = null)
    {
        if (disposed || quitting || nativeOutput == null) return;
        try
        {
            var header = JsonSerializer.SerializeToUtf8Bytes(new { view, payload, length = bytes?.Length ?? 0 });
            nativeOutput.Write(header);
            nativeOutput.WriteByte(10);
            if (bytes?.Length > 0) nativeOutput.Write(bytes);
            nativeOutput.Flush();
        }
        catch (IOException) { quitting = true; }
    }
}
