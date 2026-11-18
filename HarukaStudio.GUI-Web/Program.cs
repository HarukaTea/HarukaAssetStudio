using System;
using System.Windows.Forms;

namespace HarukaStudio.GuiWeb
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new WebViewForm(useDevServer: args is ["--web-dev"]));
        }
    }
}
