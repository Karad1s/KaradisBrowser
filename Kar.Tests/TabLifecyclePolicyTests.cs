using Kar;
using Xunit;

namespace Kar.Tests;

public class TabLifecyclePolicyTests
{
    [Fact]
    public void SelectedTabRemainsActiveRegardlessOfIdleDuration()
    {
        Assert.Equal(
            TabLifecycleState.Active,
            TabLifecyclePolicy.GetState(true, TimeSpan.FromHours(2)));
    }

    [Theory]
    [InlineData(0, 0, TabLifecycleState.Inactive)]
    [InlineData(4, 59, TabLifecycleState.Inactive)]
    [InlineData(5, 0, TabLifecycleState.Background)]
    [InlineData(29, 59, TabLifecycleState.Background)]
    [InlineData(30, 0, TabLifecycleState.Sleeping)]
    public void UnselectedTabTransitionsAtConfiguredIdleThresholds(
        int minutes,
        int seconds,
        TabLifecycleState expected)
    {
        Assert.Equal(
            expected,
            TabLifecyclePolicy.GetState(false, TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds)));
    }
}
