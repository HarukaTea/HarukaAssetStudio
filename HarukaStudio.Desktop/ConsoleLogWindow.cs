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

namespace HarukaStudio.Desktop
{
    sealed class ConsoleLogWindow : ILogger, IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private readonly ILogger fallback;
        private readonly Channel<(LoggerEvent Level, string Message)> messages =
            Channel.CreateUnbounded<(LoggerEvent, string)>(new UnboundedChannelOptions { SingleReader = true });
        private int connected;
        private int disposed;

        public Task<bool> WindowClosed { get; }

        private ConsoleLogWindow(NamedPipeServerStream pipe, ILogger fallback, Process terminal)
        {
            this.pipe = pipe;
            this.fallback = fallback;
            _ = SendMessagesAsync();
            WindowClosed = WaitForWindowAsync(terminal);
        }

        public static ConsoleLogWindow? TryOpen(ILogger fallback)
        {
            var directory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            if (Path.GetFileName(directory).Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(directory, "..", "HarukaStudio.exe")))
                directory = Directory.GetParent(directory)!.FullName;

            var comSpec = Environment.GetEnvironmentVariable("ComSpec");
            var cmd = !string.IsNullOrWhiteSpace(comSpec) && File.Exists(comSpec)
                ? comSpec
                : Path.Combine(Environment.SystemDirectory, "cmd.exe");
            if (!File.Exists(cmd))
                return null;

            var reader = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(reader))
                return null;

            var pipeName = $"HarukaStudio-Log-{Guid.NewGuid():N}";
            var script = $$"""
                $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '{{pipeName}}', [IO.Pipes.PipeDirection]::In)
                $reader = [IO.BinaryReader]::new($pipe)
                try {
                    $pipe.Connect(8000)
                    [Console]::OutputEncoding = [Text.Encoding]::UTF8
                    [Console]::Title = 'HarukaStudio Debug Log'
                    [Console]::TreatControlCAsInput = $true
                    try {
                        $w = [Math]::Min(104, [Console]::LargestWindowWidth)
                        $h = [Math]::Min(26, [Console]::LargestWindowHeight)
                        if ([Console]::BufferWidth -lt $w) { [Console]::BufferWidth = $w }
                        if ([Console]::BufferHeight -lt $h) { [Console]::BufferHeight = $h }
                        [Console]::SetWindowSize($w, $h)
                    } catch {}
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

            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var start = new ProcessStartInfo(cmd)
            {
                UseShellExecute = false,
                WorkingDirectory = directory,
                Arguments = $"/d /c \"\"{reader}\" -NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}\""
            };

            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var process = Process.Start(start);
                if (process is not null)
                    return new ConsoleLogWindow(pipe, fallback, process);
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

        private async Task<bool> WaitForWindowAsync(Process terminal)
        {
            using (terminal)
            {
                await terminal.WaitForExitAsync().ConfigureAwait(false);
                return Volatile.Read(ref disposed) == 0 && Volatile.Read(ref connected) != 0;
            }
        }

        private async Task SendMessagesAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                Volatile.Write(ref connected, 1);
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
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            messages.Writer.TryComplete();
            pipe.Dispose();
        }
    }
}
