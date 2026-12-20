using System.IO;
using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HarukaStudio.Desktop;

// The window exposes its own tools over loopback HTTP only while enabled.
internal sealed class DesktopMcpServer : IDisposable
{
    internal const string Url = "http://127.0.0.1:48679/mcp/";
    private readonly HttpListener listener = new();
    private readonly CancellationTokenSource stop = new();
    private readonly string authorization;
    private readonly McpServerTool[] tools;

    internal DesktopMcpServer(string token, params McpServerTool[] tools)
    {
        authorization = "Bearer " + token;
        this.tools = tools;
        listener.Prefixes.Add(Url);
        try { listener.Start(); }
        catch { Dispose(); throw; }
        var cancellationToken = stop.Token;
        _ = Task.Run(() => ListenAsync(cancellationToken));
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Close();
        stop.Dispose();
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var context = await listener.GetContextAsync();
                _ = RespondAsync(context, cancellationToken);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task RespondAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        using var response = context.Response;
        try
        {
            if (!IPAddress.IsLoopback(request.RemoteEndPoint.Address) || request.Url.AbsoluteUri != Url ||
                request.Headers["Origin"] is { } origin && origin != request.Url.GetLeftPart(UriPartial.Authority))
            {
                response.StatusCode = 403;
                return;
            }
            if (request.Headers["Authorization"] != authorization)
            {
                response.StatusCode = 401;
                response.Headers["WWW-Authenticate"] = "Bearer";
                return;
            }
            if (request.HttpMethod != "POST")
            {
                response.StatusCode = 405;
                response.Headers["Allow"] = "POST";
                return;
            }
            if (!string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = 415;
                return;
            }
            const int maxBytes = 262144;
            if (request.ContentLength64 > maxBytes) { response.StatusCode = 413; return; }
            var buffer = new byte[maxBytes + 1];
            int length = await request.InputStream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
            if (length > maxBytes) { response.StatusCode = 413; return; }
            var message = JsonSerializer.Deserialize<JsonRpcMessage>(buffer.AsSpan(0, length), McpJsonUtilities.DefaultOptions);
            if (message == null) { response.StatusCode = 400; return; }

            // Each POST has its own request IDs and transport. Only the desktop workspace is shared.
            var transport = new StreamableHttpServerTransport { Stateless = true };
            await using var server = McpServer.Create(transport, new McpServerOptions
            {
                ServerInfo = new() { Name = "HarukaGIStudio", Version = Program.DisplayVersion },
                ToolCollection = [.. tools],
                ResourceCollection = []
            });
            var running = server.RunAsync(cancellationToken);
            using var body = new MemoryStream();
            if (await transport.HandlePostRequestAsync(message, body, cancellationToken))
            {
                response.ContentType = "text/event-stream";
                response.ContentLength64 = body.Length;
                body.Position = 0;
                await body.CopyToAsync(response.OutputStream, cancellationToken);
            }
            else response.StatusCode = 202;
            await transport.DisposeAsync();
            await running;
        }
        catch (JsonException) { response.StatusCode = 400; }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpListenerException) { }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            response.StatusCode = 500;
        }
    }
}
