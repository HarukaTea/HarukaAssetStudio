using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace HarukaStudio.Desktop;

internal static partial class Program
{
    internal static string DisplayVersion { get; } =
        "v" + typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;

    [STAThread]
    private static void Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        var app = new Application();
        var background = System.Drawing.Color.FromArgb(0x32, 0x32, 0x37);
        var browser = new WebView2 { DefaultBackgroundColor = background };
        var workArea = SystemParameters.WorkArea;
        const double initialWindowScale = 0.7;
        double width = workArea.Width * initialWindowScale;
        double height = workArea.Height * initialWindowScale;
        var window = new Window
        {
            Title = $"HarukaStudio {DisplayVersion}",
            Width = width, Height = height,
            MinWidth = Math.Min(680, width), MinHeight = Math.Min(440, height),
            Left = workArea.Left + (workArea.Width - width) / 2,
            Top = workArea.Top + (workArea.Height - height) / 2,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(background.R, background.G, background.B)),
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Resources/as.ico")),
            Content = browser
        };
        window.SourceInitialized += (_, _) =>
        {
            int dark = 1;
            var handle = new WindowInteropHelper(window).Handle;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
            // DWMWA_CAPTION_COLOR takes a Windows COLORREF (0x00BBGGRR).
            int captionColor = 0x211d1d;
            DwmSetWindowAttribute(handle, 35, ref captionColor, sizeof(int));
            window.WindowState = WindowState.Maximized;
        };
        using var workspace = new Workspace(window, browser, args is ["--web-dev"]);
        window.Loaded += async (_, _) =>
        {
            try { await workspace.Start(args is ["--web-dev"] ? [] : args); }
            catch (Exception ex)
            {
                MessageBox.Show(window, ex.Message, "无法启动 HarukaStudio", MessageBoxButton.OK, MessageBoxImage.Error);
                window.Close();
            }
        };
        app.Run(window);
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
