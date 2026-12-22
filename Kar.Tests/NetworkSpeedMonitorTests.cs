using Kar.Homepage;
using Xunit;

namespace Kar.Tests;

public class NetworkSpeedMonitorTests
{
    [Fact]
    public async Task StopAsync_WaitsForPollingToStop()
    {
        var sampleCount = 0;
        var samplesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new NetworkSpeedMonitor(
            TimeSpan.FromMilliseconds(10),
            () =>
            {
                if (Interlocked.Increment(ref sampleCount) >= 3)
                {
                    samplesStarted.TrySetResult();
                }

                return (sampleCount, sampleCount);
            });

        monitor.Start();
        await samplesStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await monitor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

        var samplesWhenStopped = Volatile.Read(ref sampleCount);
        await Task.Delay(50);

        Assert.Equal(samplesWhenStopped, Volatile.Read(ref sampleCount));
    }
}
