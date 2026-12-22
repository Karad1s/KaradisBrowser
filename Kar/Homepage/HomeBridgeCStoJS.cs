using System;
using System.IO;
using System.Threading.Tasks;
using CefSharp;
using CefSharp.Wpf;

namespace Kar.Homepage
{

    public class HomeBridgeCStoJS : IDisposable
    {
        private readonly ChromiumWebBrowser _browser;
        private readonly NetworkSpeedMonitor _networkSpeedMonitor;
        private bool _disposed;

        public HomeBridgeCStoJS(ChromiumWebBrowser browser)
        {
            _browser = browser ?? throw new ArgumentNullException(nameof(browser));
            _networkSpeedMonitor = new NetworkSpeedMonitor();
            _networkSpeedMonitor.SpeedUpd += OnSpeedUpdated;
            _browser.FrameLoadStart += Browser_FrameLoadStart;
        }

        public void StartNetworkMonitor()
        {
            _networkSpeedMonitor.Start();
        }

        public Task StopNetworkMonitor()
        {
            return _networkSpeedMonitor.StopAsync();
        }

        private void Browser_FrameLoadStart(object? sender, FrameLoadStartEventArgs e)
        {
            if (e.Frame.IsMain && !IsHomepageUrl(e.Url))
            {
                _networkSpeedMonitor.Stop();
            }
        }

        private static bool IsHomepageUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.IsFile &&
                string.Equals(
                    Path.GetFullPath(uri.LocalPath),
                    Path.GetFullPath(BrowserConfig.HomepageHtmlPath),
                    StringComparison.OrdinalIgnoreCase);
        }

        private void OnSpeedUpdated(double download, double upload)
        {
            string script = $@"updateNetworkSpeed({download},{upload});";
            _browser.Dispatcher.BeginInvoke(new Action(() =>
            {
                _browser.ExecuteScriptAsync(script);
            }));
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _browser.FrameLoadStart -= Browser_FrameLoadStart;
            _networkSpeedMonitor.SpeedUpd -= OnSpeedUpdated;
            _networkSpeedMonitor.Dispose();
        }
    }
}