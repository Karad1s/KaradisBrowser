using System;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Kar.Homepage
{
    public class NetworkSpeedMonitor : IDisposable
    {
        private readonly object _sync = new object();
        private readonly TimeSpan _pollingInterval;
        private readonly Func<(long download, long upload)> _getNetworkBytes;
        private CancellationTokenSource? _cancellationTokenSource;
        private Task? _monitorTask;

        public event Action<double, double>? SpeedUpd;

        public NetworkSpeedMonitor() : this(TimeSpan.FromSeconds(1), GetNetworkBytes)
        {
        }

        internal NetworkSpeedMonitor(
            TimeSpan pollingInterval,
            Func<(long download, long upload)> getNetworkBytes)
        {
            if (pollingInterval <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(pollingInterval));
            }

            _pollingInterval = pollingInterval;
            _getNetworkBytes = getNetworkBytes ?? throw new ArgumentNullException(nameof(getNetworkBytes));
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_cancellationTokenSource != null)
                {
                    return;
                }

                var cancellationTokenSource = new CancellationTokenSource();
                _cancellationTokenSource = cancellationTokenSource;
                _monitorTask = Task.Run(() => MonitorAsync(cancellationTokenSource.Token));
            }
        }

        public void Stop()
        {
            StopAsync().GetAwaiter().GetResult();
        }

        public async Task StopAsync()
        {
            CancellationTokenSource? cancellationTokenSource;
            Task? monitorTask;

            lock (_sync)
            {
                cancellationTokenSource = _cancellationTokenSource;
                monitorTask = _monitorTask;
                _cancellationTokenSource = null;
                _monitorTask = null;

                if (cancellationTokenSource == null)
                {
                    return;
                }

                cancellationTokenSource.Cancel();
            }

            try
            {
                if (monitorTask != null)
                {
                    await monitorTask.ConfigureAwait(false);
                }
            }
            finally
            {
                cancellationTokenSource.Dispose();
            }
        }

        private async Task MonitorAsync(CancellationToken cancellationToken)
        {
            var previous = _getNetworkBytes();
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_pollingInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                var current = _getNetworkBytes();

                double downloadSpeed = current.download - previous.download;
                double uploadSpeed = current.upload - previous.upload;

                previous = current;

                SpeedUpd?.Invoke(downloadSpeed, uploadSpeed);
            }
        }

        private static (long download, long upload) GetNetworkBytes()
        {
            long download = 0;
            long upload = 0;

            foreach(var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up) continue;

                if (networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var stats = networkInterface.GetIPv4Statistics();

                download += stats.BytesReceived;
                upload += stats.BytesSent;
            }
            return (download, upload);
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
