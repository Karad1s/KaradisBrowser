using Kar;
using Xunit;

namespace Kar.Tests;

public class TabMemoryMetricsTests
{
    [Theory]
    [InlineData(0, "0.0 MB")]
    [InlineData(1048576, "1.0 MB")]
    [InlineData(1572864, "1.5 MB")]
    public void FormatBytes_FormatsMemory(long bytes, string expected)
    {
        Assert.Equal(expected, TabMemoryMetrics.FormatBytes(bytes));
    }

    [Fact]
    public void FormatBytes_UsesPlaceholderWhenUnavailable()
    {
        Assert.Equal("—", TabMemoryMetrics.FormatBytes(null));
    }
}
