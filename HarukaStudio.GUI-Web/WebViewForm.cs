using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace HarukaStudio.GuiWeb
{
    public sealed class WebViewForm : Form
    {
        private readonly WebView2 webView = new() { Dock = DockStyle.Fill };
        private readonly bool useDevServer;

        public WebViewForm(bool useDevServer)
        {
            this.useDevServer = useDevServer;
            Text = useDevServer ? "HarukaStudio GUI-Web (Development)" : "HarukaStudio GUI-Web";
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            ClientSize = new System.Drawing.Size(960, 640);
            Controls.Add(webView);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var page = new Uri(useDevServer ? "http://127.0.0.1:5173/" : "https://haruka.example/index.html");
            try
            {
                var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HarukaStudio", "WebView2");
                webView.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = profile };
                await webView.EnsureCoreWebView2Async();
                if (IsDisposed) return;

                var core = webView.CoreWebView2;
                if (!useDevServer)
                {
                    var folder = Path.Combine(AppContext.BaseDirectory, "web");
                    core.SetVirtualHostNameToFolderMapping(page.Host, folder, CoreWebView2HostResourceAccessKind.Deny);
                }
                core.NavigationStarting += (_, args) => args.Cancel = !page.IsBaseOf(new Uri(args.Uri));
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.WebMessageReceived += (_, args) =>
                {
                    if (page.IsBaseOf(new Uri(args.Source)) && args.WebMessageAsJson == "\"getVersion\"")
                        core.PostWebMessageAsString(typeof(Program).Assembly.GetName().Version.ToString(3));
                };
                core.NavigationCompleted += (_, args) =>
                {
                    if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        ShowError(useDevServer ? "Start the Vite development server, then reopen this window." : "Check that the application's web directory is complete.");
                };
                core.Navigate(page.AbsoluteUri);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowError("Install the Microsoft Edge WebView2 Runtime, then reopen this window.");
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void ShowError(string message)
        {
            if (IsDisposed || Disposing) return;
            webView.Hide();
            Controls.Add(new Label { AutoSize = true, Text = message });
        }
    }
}
