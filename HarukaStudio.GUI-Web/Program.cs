using System;
using System.Globalization;
using System.Windows.Forms;

namespace HarukaStudio.GuiWeb
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            ApplicationConfiguration.Initialize();
            Application.Run(new WebViewForm(useDevServer: args is ["--web-dev"]));
        }
    }
}
