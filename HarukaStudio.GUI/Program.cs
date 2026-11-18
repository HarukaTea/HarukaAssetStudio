using System;
using System.Windows.Forms;
using HarukaStudio.GuiWeb;

namespace HarukaStudio.GUI
{
    static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new System.Globalization.CultureInfo("zh-CN");
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture;
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Form window = args switch
            {
                ["--web"] => new WebViewForm(useDevServer: false),
                ["--web-dev"] => new WebViewForm(useDevServer: true),
                _ => new MainForm()
            };
            Application.Run(window);
        }
    }
}
