using Kar;
using System.Text.Json;
using Xunit;

namespace Kar.Tests;

public class SearchSuggestionServiceTests
{
    [Fact]
    public void ParseResponse_TrimsDeduplicatesAndLimitsSuggestions()
    {
        string response = """
            ["term", [" alpha ", null, 7, "ALPHA", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet"]]
            """;

        var suggestions = SearchSuggestionService.ParseResponse(response);

        Assert.Equal(
            new[] { "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel" },
            suggestions);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[\"term\"]")]
    [InlineData("[\"term\", \"not-an-array\"]")]
    public void ParseResponse_ReturnsNoSuggestionsForUnexpectedResponseShape(string response)
    {
        Assert.Empty(SearchSuggestionService.ParseResponse(response));
    }

    [Fact]
    public void ParseResponse_ThrowsForInvalidJson()
    {
        Assert.ThrowsAny<JsonException>(() => SearchSuggestionService.ParseResponse("not-json"));
    }
}
