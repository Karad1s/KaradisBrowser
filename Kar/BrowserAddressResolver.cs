using System;

namespace Kar
{
    public static class BrowserAddressResolver
    {
        public static string Resolve(string input, string searchUrl)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return string.Empty;
            }

            if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }

            if (input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("127.0.0.1", StringComparison.Ordinal))
            {
                return $"http://{input}";
            }

            if (input.Contains(" ") || !input.Contains("."))
            {
                return searchUrl + Uri.EscapeDataString(input);
            }

            return input.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? input
                : $"https://{input}";
        }
    }
}
