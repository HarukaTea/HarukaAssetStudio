using System.ComponentModel;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Windows;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Settings = HarukaStudio.Desktop.Properties.Settings;

namespace HarukaStudio.Desktop;

internal sealed partial class Workspace
{
    private DesktopMcpServer mcp;
    private string mcpExportRoot;
    private readonly string windowId = RandomNumberGenerator.GetHexString(12);

    private void StopMcp()
    {
        mcp?.Dispose();
        mcp = null;
        mcpExportRoot = null;
    }

    private void HandleMcpMenu(string id)
    {
        var settings = Settings.Default;
        if (id == "mcpToggle")
        {
            if (mcp != null)
            {
                StopMcp();
                SetStatus("已关闭本窗口的 MCP 服务。");
                return;
            }
            if (settings.mcpToken is not { Length: 64 } || !settings.mcpToken.All(char.IsAsciiHexDigit))
            {
                settings.mcpToken = RandomNumberGenerator.GetHexString(64);
                settings.Save();
            }
            try
            {
                mcp = new DesktopMcpServer(settings.mcpToken, McpServerTool.Create(GetWorkspace),
                    McpServerTool.Create(SearchAssets), McpServerTool.Create(SelectDesktopAsset), McpServerTool.Create(ExportDesktopAsset));
                SetStatus($"MCP 已开启 · {DesktopMcpServer.Url} · 可在 MCP 菜单复制 Codex 配置，导出未授权。");
            }
            catch (HttpListenerException ex)
            {
                SetStatus($"无法启动 MCP，请检查其他窗口是否已启用或端口被占用。{ex.Message}");
            }
            return;
        }
        if (mcp == null) return;
        if (id == "mcpExport")
        {
            mcpExportRoot = mcpExportRoot == null ? PickFolder("允许 MCP 导出到此目录", true) : null;
            SetStatus(mcpExportRoot == null ? "已关闭 MCP 导出。" : $"允许 MCP 导出到 {mcpExportRoot}");
            return;
        }
        Clipboard.SetText(id switch
        {
            "mcpUrl" => DesktopMcpServer.Url,
            "mcpToken" => settings.mcpToken,
            _ => $"[mcp_servers.haruka]\r\nurl = \"{DesktopMcpServer.Url}\"\r\n" +
                 $"http_headers = {{ Authorization = \"Bearer {settings.mcpToken}\" }}\r\n"
        });
        SetStatus(id == "mcpUrl" ? "已复制 MCP 连接地址。" : id == "mcpToken" ? "已复制访问令牌，请勿分享。" :
            @"已复制 Codex 配置，请粘贴到 %USERPROFILE%\.codex\config.toml。配置含访问令牌，请勿分享。");
    }

    // Read the current list and check its revision on the same dispatcher turn as the action.
    private Task<T> OnDesktop<T>(Func<T> action, CancellationToken token) => window.Dispatcher.InvokeAsync(() =>
    {
        token.ThrowIfCancellationRequested();
        if (disposed || mcp == null) throw new McpException("Desktop MCP is closed.");
        if (busy || activeDialog != "") throw new McpException("Desktop is busy or a dialog is open. Retry when the workspace is ready.");
        return action();
    }).Task;

    [McpServerTool(Name = "get_workspace", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read the connected HarukaGIStudio window, active game, list filter and selected asset rows (first 25).")]
    private Task<DesktopState> GetWorkspace(CancellationToken token) => OnDesktop(() =>
        new DesktopState(window.Title, Studio.Game.Name, Studio.exportableAssets.Count, visibleAssets.Count, assetSearch,
            selectedAssets.Count, selectedAssets.Order().Take(25).Select(DescribeRow).ToArray(), mcpExportRoot != null), token);

    [McpServerTool(Name = "search_assets", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search the desktop's current filtered asset list without changing it. Query matches name, container or PathID. Type is an exact Unity class. Limit 1-100.")]
    private Task<DesktopPage> SearchAssets(CancellationToken token, string query = "", string type = "",
        bool selectedOnly = false, int offset = 0, int limit = 25) => OnDesktop(() =>
    {
        if (offset < 0 || limit is < 1 or > 100) throw new McpException("Use offset >= 0 and limit between 1 and 100.");
        var items = new List<DesktopAsset>();
        int total = 0;
        for (int i = 0; i < visibleAssets.Count; i++)
        {
            var item = visibleAssets[i];
            if (selectedOnly && !selectedAssets.Contains(i)) continue;
            if (!string.IsNullOrEmpty(type) && !item.TypeString.Equals(type, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(query) && !item.Text.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Container.Contains(query, StringComparison.OrdinalIgnoreCase) && !item.m_PathID.ToString().Contains(query)) continue;
            if (total++ >= offset && items.Count < limit) items.Add(DescribeRow(i));
        }
        return new DesktopPage(total, items);
    }, token);

    [McpServerTool(Name = "select_asset", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Replace the desktop selection with one asset from get_workspace or search_assets. Reveal its row and refresh the desktop preview.")]
    private Task<DesktopAsset> SelectDesktopAsset(string assetId, CancellationToken token) => OnDesktop(() =>
    {
        int index = ResolveRow(assetId);
        SelectTab("resources", 1);
        SelectTab("preview", 0);
        SelectAsset(index, false, false);
        SendAssetState(index);
        return DescribeRow(index);
    }, token);

    [McpServerTool(Name = "export_asset", Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Export a loaded asset by assetId into a new subdirectory under the folder allowed in the desktop MCP menu. Does not change selection.")]
    private Task<DesktopExport> ExportDesktopAsset(string assetId, CancellationToken token, ExportType format = ExportType.Convert)
        => OnDesktop(async () =>
    {
        if (mcpExportRoot == null) throw new McpException("Choose MCP → 允许导出到… in the desktop window first.");
        var item = visibleAssets[ResolveRow(assetId)];
        if (item.Text.TrimEnd(' ', '.').Length == 0) throw new McpException("Invalid export name.");
        var folder = Path.Combine(mcpExportRoot, $"haruka-{Guid.NewGuid():N}");
        int count = 0;
        await RunOperation(async () =>
        {
            // Never derive directories from container paths supplied by an asset.
            count = await Studio.ExportAssets(folder, [item], format, false, AssetGroupOption.None);
        });
        if (count == 0) throw new McpException("Export cancelled or failed. Check the desktop status and export format.");
        return new DesktopExport(folder, Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f)).ToArray());
    }, token).Unwrap();

    private DesktopAsset DescribeRow(int index)
    {
        var item = visibleAssets[index];
        return new($"{windowId}-{assetRevision}-{index}", item.Text, item.TypeString, item.Container,
            Path.GetFileName(item.RawSourcePath ?? item.SourceFile?.SourcePath),
            item.RawSourcePath == null ? item.m_PathID.ToString() : null, item.FullSize, selectedAssets.Contains(index));
    }

    private int ResolveRow(string assetId)
    {
        var prefix = $"{windowId}-{assetRevision}-";
        if (assetId == null || !assetId.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(assetId.AsSpan(prefix.Length), out int index) || index < 0 || index >= visibleAssets.Count)
            throw new McpException("Invalid or stale assetId. Search the current desktop list again.");
        return index;
    }

    private record DesktopAsset(string AssetId, string Name, string Type, string Container, string Source, string PathId, long Size, bool Selected);
    private record DesktopState(string Title, string Game, int Loaded, int Visible, string Search, int SelectedCount,
        DesktopAsset[] Selected, bool ExportEnabled);
    private record DesktopPage(int Total, List<DesktopAsset> Items);
    private record DesktopExport(string Directory, string[] Files);
}
