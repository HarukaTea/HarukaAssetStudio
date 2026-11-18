using System;
using System.Globalization;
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
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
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
