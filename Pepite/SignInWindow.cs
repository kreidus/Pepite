using System;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.WinForms;
using Forms = System.Windows.Forms;

namespace Pepite
{
    /// <summary>
    /// Google / YouTube sign-in shown inside Pépite. It uses the same WebView2 profile as the wallpaper
    /// players, so once signed in they play with the account (YouTube Premium = no ads).
    /// Closes by itself as soon as YouTube sees the account.
    /// </summary>
    internal sealed class SignInWindow : Forms.Form
    {
        private const string SignInUrl =
            "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F";

        private readonly WebView2 _web = new WebView2 { Dock = Forms.DockStyle.Fill };

        public bool SignedIn { get; private set; }

        public SignInWindow()
        {
            Text = "Connexion à YouTube — Pépite";
            Icon = App.AppIcon;
            StartPosition = Forms.FormStartPosition.CenterScreen;
            Size = new System.Drawing.Size(560, 760);
            BackColor = System.Drawing.Color.FromArgb(0x14, 0x15, 0x1A);
            _web.DefaultBackgroundColor = BackColor;
            Controls.Add(_web);
            Load += async (s, e) => await StartAsync();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitleBar(Handle, 0x14151A);
        }

        private async Task StartAsync()
        {
            try
            {
                await _web.EnsureCoreWebView2Async(await YouTube.EnvironmentAsync());
                _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _web.CoreWebView2.NavigationCompleted += async (s, e) => await CheckAsync();

                if (await YouTube.IsSignedInAsync(_web.CoreWebView2))
                {
                    SignedIn = true;
                    Close();
                    return;
                }
                _web.CoreWebView2.Navigate(SignInUrl);
            }
            catch (Exception ex)
            {
                Dialogs.Message(null, "Impossible d'ouvrir la connexion", ex.Message);
                Close();
            }
        }

        private async Task CheckAsync()
        {
            if (SignedIn || _web.CoreWebView2 == null) return;
            var host = new Uri(_web.CoreWebView2.Source).Host;
            if (!host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)) return;
            if (await YouTube.IsSignedInAsync(_web.CoreWebView2))
            {
                SignedIn = true;
                Close();
            }
        }

        protected override void OnFormClosed(Forms.FormClosedEventArgs e)
        {
            _web.Dispose();
            base.OnFormClosed(e);
        }
    }
}
