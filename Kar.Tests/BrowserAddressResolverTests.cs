using Kar;
using Xunit;

namespace Kar.Tests;

public class BrowserAddressResolverTests
{
    private const string SearchUrl = "https://search.example/?q=";

    [Theory]
    [InlineData("example.com", "https://example.com")]
    [InlineData("http://example.com", "http://example.com")]
    [InlineData("HTTPS://example.com", "HTTPS://example.com")]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("localhost:5000", "http://localhost:5000")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080")]
    [InlineData("two words", "https://search.example/?q=two%20words")]
    [InlineData("Kar Browser", "https://search.example/?q=Kar%20Browser")]
    public void Resolve_ReturnsExpectedAddress(string input, string expected)
    {
        Assert.Equal(expected, BrowserAddressResolver.Resolve(input, SearchUrl));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_EmptyInputReturnsEmpty(string? input)
    {
        Assert.Equal(string.Empty, BrowserAddressResolver.Resolve(input!, SearchUrl));
    }
}
