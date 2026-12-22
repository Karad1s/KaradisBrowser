using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CefSharp;
using CefSharp.Wpf;

namespace Kar
{
    public static class TabMemoryMetrics
    {
        private const string CefSubprocessName = "CefSharp.BrowserSubprocess";

        public static string FormatBytes(long? bytes)
        {
            return bytes is >= 0
                ? (bytes.Value / (1024d * 1024d)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " MB"
                : "—";
        }

        public static async Task<long?> GetJavascriptHeapBytesAsync(ChromiumWebBrowser browser)
        {
            var response = await browser.EvaluateScriptAsync(
                "performance && performance.memory ? performance.memory.usedJSHeapSize : null",
                TimeSpan.FromSeconds(3))
                .ConfigureAwait(false);

            if (!response.Success)
            {
                Debug.WriteLine($"[Memory] Не удалось получить JS heap: {response.Message}");
                return null;
            }

            return response.Result switch
            {
                double value when double.IsFinite(value) && value >= 0 && value <= long.MaxValue => (long)value,
                long value when value >= 0 => value,
                int value when value >= 0 => value,
                _ => null
            };
        }

        public static long? GetSharedCefWorkingSetBytes()
        {
            var processes = Process.GetProcessesByName(CefSubprocessName);
            if (processes.Length == 0)
            {
                return null;
            }

            long totalBytes = 0;
            var measuredAnyProcess = false;

            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        totalBytes += process.WorkingSet64;
                        measuredAnyProcess = true;
                    }
                    catch (InvalidOperationException ex)
                    {
                        Debug.WriteLine($"[Memory] CEF subprocess завершился во время замера: {ex.Message}");
                    }
                    catch (Win32Exception ex)
                    {
                        Debug.WriteLine($"[Memory] Не удалось прочитать память CEF subprocess: {ex.Message}");
                    }
                }
            }

            return measuredAnyProcess ? totalBytes : null;
        }
    }
}
