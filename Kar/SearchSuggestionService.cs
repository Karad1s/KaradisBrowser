using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kar
{
    public static class SearchSuggestionService
    {
        private const int MaxSuggestions = 8;
        private static readonly HttpClient HttpClient = new()
        {
            Timeout = TimeSpan.FromSeconds(3)
        };

        public static async Task<IReadOnlyList<string>> FetchAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Array.Empty<string>();
            }

            string url = $"{BrowserConfig.GoogleSuggestionsApiUrl}{Uri.EscapeDataString(query.Trim())}";
            using var response = await HttpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseResponse(json);
        }

        public static IReadOnlyList<string> ParseResponse(string json)
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array ||
                root.GetArrayLength() < 2 ||
                root[1].ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            return root[1]
                .EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()?.Trim())
                .Where(suggestion => !string.IsNullOrWhiteSpace(suggestion))
                .Select(suggestion => suggestion!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxSuggestions)
                .ToArray();
        }
    }
}
