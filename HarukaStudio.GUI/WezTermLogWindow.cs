#nullable enable

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace HarukaStudio.GUI
{
    sealed class WezTermLogWindow : ILogger, IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private readonly ILogger fallback;
        private readonly Channel<(LoggerEvent Level, string Message)> messages =
            Channel.CreateUnbounded<(LoggerEvent, string)>(new UnboundedChannelOptions { SingleReader = true });

        private WezTermLogWindow(NamedPipeServerStream pipe, ILogger fallback)
        {
            this.pipe = pipe;
            this.fallback = fallback;
            _ = SendMessagesAsync();
        }

        public static WezTermLogWindow? TryOpen(ILogger fallback)
        {
            var directory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            var wezTerm = Path.Combine(directory, "terminal", "wezterm", "wezterm-gui.exe");
            var bundled = File.Exists(wezTerm);
            if (!bundled)
            {
                wezTerm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WezTerm", "wezterm-gui.exe");
                foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = Path.Combine(path.Trim('"'), "wezterm-gui.exe");
                    if (File.Exists(candidate))
                    {
                        wezTerm = candidate;
                        break;
                    }
                }
                if (!File.Exists(wezTerm))
                    return null;
            }

            var pipeName = $"HarukaStudio-Log-{Guid.NewGuid():N}";
            var start = new ProcessStartInfo(wezTerm) { UseShellExecute = false };
            var config = Path.Combine(directory, "HarukaStudio.WezTerm.lua");
            if (bundled && File.Exists(config) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEZTERM_CONFIG_FILE")))
                start.Environment["WEZTERM_CONFIG_FILE"] = config;

            var reader = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var script = $$"""
                $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '{{pipeName}}', [IO.Pipes.PipeDirection]::In)
                $reader = [IO.BinaryReader]::new($pipe)
                try {
                    $pipe.Connect(8000)
                    [Console]::OutputEncoding = [Text.Encoding]::UTF8
                    [Console]::Title = 'HarukaStudio 调试日志'
                    $foreground = [Console]::ForegroundColor
                    while ($true) {
                        $level = $reader.ReadByte()
                        if ($level -eq 0) { [Console]::Clear(); continue }
                        $label = $reader.ReadString()
                        $message = $reader.ReadString()
                        if (!$env:NO_COLOR) {
                            [Console]::ForegroundColor = switch ($level) {
                                4 { 'Cyan' }
                                8 { 'Yellow' }
                                16 { 'Red' }
                                default { 'DarkGray' }
                            }
                        }
                        [Console]::Write($label)
                        [Console]::ForegroundColor = $foreground
                        [Console]::WriteLine($message)
                    }
                } catch [IO.IOException], [TimeoutException] {
                } finally {
                    $reader.Dispose()
                }
                """;
            foreach (var argument in new[] { "start", "--always-new-process", "--no-auto-connect", "--cwd", directory,
                "--", reader, "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            {
                start.ArgumentList.Add(argument);
            }

            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                using var process = Process.Start(start);
                if (process is not null)
                    return new WezTermLogWindow(pipe, fallback);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(ex.Message);
            }

            pipe?.Dispose();
            return null;
        }

        public void Log(LoggerEvent loggerEvent, string message)
        {
            if (!messages.Writer.TryWrite((loggerEvent, message)))
                fallback.Log(loggerEvent, message);
        }

        public void Clear() => messages.Writer.TryWrite((LoggerEvent.None, ""));

        private async Task SendMessagesAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                using var writer = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true);
                await foreach (var (level, message) in messages.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    writer.Write((byte)level);
                    if (level == LoggerEvent.None)
                        continue;

                    writer.Write($"[{UiText.LogLevel(level)}]");
                    writer.Write($" {message}");
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                Debug.WriteLine(ex.Message);
            }
            finally
            {
                messages.Writer.TryComplete();
                pipe.Dispose();
            }
        }

        public void Dispose()
        {
            messages.Writer.TryComplete();
            pipe.Dispose();
        }
    }
}
