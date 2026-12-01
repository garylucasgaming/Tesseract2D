using System.Text.Json;
using System.Threading.Channels;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Engine.Frontend.Bridge;

/// <summary>
/// Connects one web message channel to the command dispatcher and the single
/// EventBus channel. Events are forwarded only from the bus; result-attached events
/// are deliberately ignored so a command can never deliver the same event twice.
/// Outgoing delivery runs on a single ordered background worker: publishers
/// (the viewport render thread, dispatch continuations, native close callbacks)
/// must never block on Photino's cross-thread Invokes — a busy or closing
/// webview used to freeze the whole app that way.
/// </summary>
public sealed class BackendBridge : IDisposable
{
    private const int MaxThrottledLogKeys = 256;
    private static readonly TimeSpan LogDedupeWindow = TimeSpan.FromSeconds(1);

    private readonly CommandDispatcher _dispatcher;
    private readonly Action<string> _sendToWeb;
    private readonly IDisposable _subscription;
    private readonly TimeProvider _timeProvider;
    private readonly object _logThrottleGate = new();
    private readonly Dictionary<string, long> _lastLogSeen = new(StringComparer.Ordinal);
    private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly CancellationTokenSource _deliveryCts = new();
    private readonly Task _deliveryWorker;
    private readonly object _drainGate = new();
    private long _enqueuedCount;
    private long _deliveredCount;
    private TaskCompletionSource _drainedSignal = CreateDrainedSignal();
    private bool _disposed;

    public BackendBridge(
        CommandDispatcher dispatcher,
        EventBus eventBus,
        Action<string> sendToWeb,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(sendToWeb);

        _dispatcher = dispatcher;
        _sendToWeb = sendToWeb;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _subscription = eventBus.Subscribe(ForwardEvent);
        _deliveryWorker = Task.Run(() => DeliverAsync(_deliveryCts.Token));
    }

    public async Task HandleAsync(string message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message) || BridgeMessages.IsViewportSlotMessage(message))
            return;

        if (!TryParseEnvelope(message, out var requestId, out var commandId, out var input))
        {
            if (TryReadRequestId(message, out requestId))
                SendResult(CommandResult.FromFailure(CommandErrors.InvalidInput, Array.Empty<EditorEvent>()), requestId);

            return;
        }

        try
        {
            var result = await _dispatcher
                .DispatchAsync(new CommandRequest(commandId, input, requestId), cancellationToken)
                .ConfigureAwait(false);
            SendResult(result, requestId);
        }
        catch (Exception)
        {
            // The web message handler must never let a backend failure escape.
            SendResult(CommandResult.FromFailure(CommandErrors.CommandFailed, Array.Empty<EditorEvent>()), requestId);
        }
    }

    /// <summary>
    /// Completes when every message enqueued so far has been handed to the web
    /// broadcaster. Tests await this instead of relying on delivery timing.
    /// </summary>
    public Task WaitForIdleDeliveryAsync()
    {
        lock (_drainGate)
        {
            if (Interlocked.Read(ref _deliveredCount) >= Interlocked.Read(ref _enqueuedCount))
                return Task.CompletedTask;

            return _drainedSignal.Task;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _subscription.Dispose();
        _deliveryCts.Cancel();
        try
        {
            _deliveryWorker.Wait(TimeSpan.FromSeconds(1));
        }
        catch (Exception)
        {
            // Shutdown must not be blocked by delivery; pending messages are moot.
        }

        _deliveryCts.Dispose();
    }

    private async Task DeliverAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    _sendToWeb(message);
                }
                catch (Exception)
                {
                    // A closed webview must not break delivery for the others.
                }

                SignalDrainedIfIdle();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown: pending messages are moot.
        }
    }

    private void SignalDrainedIfIdle()
    {
        lock (_drainGate)
        {
            if (Interlocked.Read(ref _deliveredCount) >= Interlocked.Read(ref _enqueuedCount))
            {
                _drainedSignal.TrySetResult();
                _drainedSignal = CreateDrainedSignal();
            }
        }
    }

    private static TaskCompletionSource CreateDrainedSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Enqueue(string message)
    {
        if (_disposed)
            return;

        Interlocked.Increment(ref _enqueuedCount);
        _outgoing.Writer.TryWrite(message);
    }

    private static bool TryParseEnvelope(
        string message,
        out string requestId,
        out string commandId,
        out JsonElement input)
    {
        requestId = string.Empty;
        commandId = string.Empty;
        input = default;

        try
        {
            using var document = JsonDocument.Parse(message);
            return BridgeMessages.TryParseCommand(document.RootElement, out requestId, out commandId, out input);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadRequestId(string message, out string requestId)
    {
        requestId = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("requestId", out var property) ||
                property.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            requestId = property.GetString() ?? string.Empty;
            return requestId.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void ForwardEvent(EditorEvent editorEvent)
    {
        if (_disposed)
            return;

        if (editorEvent.Type == EditorEventTypes.LogEntryReceived && !ShouldForwardLog(editorEvent))
            return;

        Enqueue(BridgeMessages.SerializeEvent(editorEvent));
    }

    private bool ShouldForwardLog(EditorEvent editorEvent)
    {
        var key = GetLogEventKey(editorEvent);
        var now = _timeProvider.GetTimestamp();
        var windowTicks = (long)(LogDedupeWindow.TotalSeconds * _timeProvider.TimestampFrequency);

        lock (_logThrottleGate)
        {
            if (_lastLogSeen.TryGetValue(key, out var lastSeen) && now - lastSeen < windowTicks)
            {
                _lastLogSeen[key] = now;
                return false;
            }

            if (_lastLogSeen.Count >= MaxThrottledLogKeys)
                _lastLogSeen.Clear();

            _lastLogSeen[key] = now;
            return true;
        }
    }

    private static string GetLogEventKey(EditorEvent editorEvent)
    {
        var payload = editorEvent.Payload;
        if (payload.ValueKind != JsonValueKind.Object)
            return editorEvent.Type + "|" + payload.GetRawText();

        static string Read(JsonElement payload, string propertyName)
            => payload.TryGetProperty(propertyName, out var value) ? value.ToString() : string.Empty;

        return string.Join(
            '|',
            editorEvent.Type,
            Read(payload, "severity"),
            Read(payload, "source"),
            Read(payload, "category"),
            Read(payload, "message"));
    }

    private void SendResult(CommandResult result, string requestId)
    {
        Enqueue(BridgeMessages.SerializeResult(requestId, result));
    }
}
