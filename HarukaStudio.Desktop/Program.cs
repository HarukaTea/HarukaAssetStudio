using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;

namespace HarukaStudio.Desktop;

internal static class Program
{
    internal static string DisplayVersion { get; } =
        "v" + typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["--gpui", ..])
        {
            // dotnet run and the backend apphost open the same frontend as the release launcher.
            var directory = AppContext.BaseDirectory;
            var frontend = Path.Combine(directory, "HarukaStudio.exe");
            if (!File.Exists(frontend)) frontend = Path.GetFullPath(Path.Combine(directory, "..", "HarukaStudio.exe"));
            try
            {
                var start = new ProcessStartInfo(frontend) { UseShellExecute = false };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start);
                return 0;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "HarukaStudio"); return 1; }
        }

        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var owner = new Window { ShowInTaskbar = false };
        if (long.TryParse(Environment.GetEnvironmentVariable("HARUKA_WINDOW_OWNER"), out var hwnd) && hwnd != 0)
        {
            var helper = new WindowInteropHelper(owner) { Owner = (IntPtr)hwnd };
            helper.EnsureHandle();
        }
        using var workspace = new Workspace(owner);
        app.Startup += async (_, _) =>
        {
            try { await workspace.RunNative(args[1..]); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { app.Shutdown(Environment.ExitCode); }
        };
        return app.Run();
    }
}
