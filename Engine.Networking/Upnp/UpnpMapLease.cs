using System;
using System.Threading;
using System.Threading.Tasks;

namespace Engine.Networking.Upnp;

/// <summary>
/// Owns one bounded UPnP UDP port mapping for the lifetime of a hosted session:
/// adds it on <see cref="StartAsync"/>, renews it at roughly half the lease in
/// the background, and deletes it safely on <see cref="StopAsync"/> /
/// <see cref="DisposeAsync"/>. Never touches mappings for other ports.
/// </summary>
public sealed class UpnpMapLease : IAsyncDisposable, IDisposable
{
    private readonly UpnpGatewayClient _client;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _renewalTask;
    private bool _running;
    private bool _mappingAdded;
    private bool _stopRequested;
    private bool _disposed;
    private volatile bool _isRenewalHealthy = true;
    private int _renewalCount;

    public UpnpMapLease(UpnpGatewayClient client, int port, int leaseSeconds)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (port < 1 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
        if (leaseSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(leaseSeconds), leaseSeconds, "Lease seconds must be positive.");

        _client = client;
        Port = port;
        LeaseSeconds = leaseSeconds;
        RenewInterval = TimeSpan.FromSeconds(Math.Max(leaseSeconds / 2.0, 0.1));
        RetryInterval = TimeSpan.FromSeconds(Math.Min(Math.Max(RenewInterval.TotalSeconds, 0.1), 5.0));
    }

    /// <summary>UDP port this lease maps.</summary>
    public int Port { get; }

    /// <summary>Lease requested from the router on add/renew.</summary>
    public int LeaseSeconds { get; }

    /// <summary>Delay between successful renewals (half the lease, minimum 100 ms).</summary>
    public TimeSpan RenewInterval { get; }

    /// <summary>Retry delay after a failed renewal (capped at 5 s).</summary>
    public TimeSpan RetryInterval { get; }

    /// <summary>True while the mapping is active and the renewal loop is running.</summary>
    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    /// <summary>
    /// False after a renewal failure (and until a later renewal succeeds). The
    /// loop keeps retrying; callers can downgrade their status UI on
    /// <see cref="RenewalFailed"/> without dropping the session.
    /// </summary>
    public bool IsRenewalHealthy
    {
        get => _isRenewalHealthy;
        private set => _isRenewalHealthy = value;
    }

    /// <summary>Number of successful renewals since start.</summary>
    public int RenewalCount => Volatile.Read(ref _renewalCount);

    /// <summary>Raised once when renewal transitions healthy → failing.</summary>
    public event Action? RenewalFailed;

    /// <summary>Raised once when renewal recovers after a failure.</summary>
    public event Action? RenewalRecovered;

    /// <summary>
    /// Adds the mapping. Returns false if the router refused (mapping not
    /// started); on success the background renewal loop is running.
    /// </summary>
    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_disposed || _stopRequested) return false;
            if (_running) return true;
        }

        var added = await _client.AddUdpMapping(Port, LeaseSeconds, cancellationToken).ConfigureAwait(false);
        if (!added) return false;

        var stopImmediately = false;
        lock (_gate)
        {
            if (_disposed || _stopRequested)
            {
                stopImmediately = true;
            }
            else
            {
                _mappingAdded = true;
                _running = true;
                IsRenewalHealthy = true;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _renewalTask = Task.Run(() => RenewLoopAsync(token));
            }
        }

        if (stopImmediately)
        {
            try
            {
                await _client.DeleteUdpMapping(Port).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup of a lease that raced with shutdown.
            }
            return false;
        }

        return true;
    }

    /// <summary>
    /// Stops the renewal loop and deletes the mapping. Idempotent; swallows
    /// transport errors so shutdown never throws.
    /// </summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        bool deleteMapping;
        lock (_gate)
        {
            _stopRequested = true;
            cts = _cts;
            loop = _renewalTask;
            _cts = null;
            _renewalTask = null;
            _running = false;
            deleteMapping = _mappingAdded;
            _mappingAdded = false;
        }

        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            if (loop != null)
            {
                try
                {
                    await loop.ConfigureAwait(false);
                }
                catch
                {
                    // Renewal loop swallows its own errors; guard anyway.
                }
            }
            cts.Dispose();
        }

        if (deleteMapping)
        {
            try
            {
                await _client.DeleteUdpMapping(Port).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup: the short lease still expires on its own.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        await StopAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try
        {
            StopAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Dispose must not throw on shutdown.
        }
    }

    private async Task RenewLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = IsRenewalHealthy ? RenewInterval : RetryInterval;
            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (cancellationToken.IsCancellationRequested) break;

            bool renewed;
            try
            {
                renewed = await _client.AddUdpMapping(Port, LeaseSeconds, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                renewed = false;
            }

            if (cancellationToken.IsCancellationRequested) break;

            if (renewed)
            {
                Interlocked.Increment(ref _renewalCount);
                if (!IsRenewalHealthy)
                {
                    IsRenewalHealthy = true;
                    RaiseSafe(RenewalRecovered);
                }
            }
            else if (IsRenewalHealthy)
            {
                IsRenewalHealthy = false;
                RaiseSafe(RenewalFailed);
            }
        }
    }

    private static void RaiseSafe(Action? handler)
    {
        if (handler == null) return;
        try
        {
            handler();
        }
        catch
        {
            // Subscriber failures must not kill the renewal loop.
        }
    }
}
