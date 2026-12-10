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
    sealed class AlacrittyLogWindow : ILogger, IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private readonly ILogger fallback;
        private readonly Channel<(LoggerEvent Level, string Message)> messages =
            Channel.CreateUnbounded<(LoggerEvent, string)>(new UnboundedChannelOptions { SingleReader = true });
        private int connected;

        public Task<bool> WindowClosed { get; }

        private AlacrittyLogWindow(NamedPipeServerStream pipe, ILogger fallback, Process terminal)
        {
            this.pipe = pipe;
            this.fallback = fallback;
            _ = SendMessagesAsync();
            WindowClosed = WaitForWindowAsync(terminal);
        }

        public static AlacrittyLogWindow? TryOpen(ILogger fallback)
        {
            var directory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            if (Path.GetFileName(directory).Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(directory, "..", "HarukaStudio.exe")))
                directory = Directory.GetParent(directory)!.FullName;
            var alacritty = Path.Combine(directory, "terminal", "alacritty", "alacritty.exe");
            var bundled = File.Exists(alacritty);
            if (!bundled)
            {
                alacritty = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Alacritty", "alacritty.exe");
                foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = Path.Combine(path.Trim('"'), "alacritty.exe");
                    if (File.Exists(candidate))
                    {
                        alacritty = candidate;
                        break;
                    }
                }
                if (!File.Exists(alacritty))
                    return null;
            }

            var pipeName = $"HarukaStudio-Log-{Guid.NewGuid():N}";
            var start = new ProcessStartInfo(alacritty) { UseShellExecute = false, WorkingDirectory = directory };
            var config = Environment.GetEnvironmentVariable("HARUKA_ALACRITTY_CONFIG");
            var bundledConfig = Path.Combine(directory, "HarukaStudio.Alacritty.toml");
            if (string.IsNullOrEmpty(config) && bundled && File.Exists(bundledConfig))
                config = bundledConfig;
            if (!string.IsNullOrEmpty(config))
            {
                start.ArgumentList.Add("--config-file");
                start.ArgumentList.Add(config);
            }

            var reader = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var script = $$"""
                $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '{{pipeName}}', [IO.Pipes.PipeDirection]::In)
                $reader = [IO.BinaryReader]::new($pipe)
                try {
                    $pipe.Connect(8000)
                    [Console]::OutputEncoding = [Text.Encoding]::UTF8
                    [Console]::Title = 'HarukaStudio Debug Log'
                    [Console]::TreatControlCAsInput = $true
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
            foreach (var argument in new[] { "--working-directory", directory, "--option", "window.dimensions={columns=104,lines=26}",
                "-e", reader, "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            {
                start.ArgumentList.Add(argument);
            }

            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var process = Process.Start(start);
                if (process is not null)
                    return new AlacrittyLogWindow(pipe, fallback, process);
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
                return terminal.ExitCode == 0 && Volatile.Read(ref connected) != 0;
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
            messages.Writer.TryComplete();
            pipe.Dispose();
        }
    }
}
