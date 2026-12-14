using System.Text.Json;
using System.Threading.Channels;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Core.Utilities;
using Engine.Frontend.Shell;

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
    private readonly ShellWebviewGate? _shellGate;
    private readonly IDisposable _subscription;
    private readonly TimeProvider _timeProvider;
    private readonly object _logThrottleGate = new();
    private readonly Dictionary<string, long> _lastLogSeen = new(StringComparer.Ordinal);
    private readonly Channel<object> _outgoing = Channel.CreateUnbounded<object>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
    });
    private int _outgoingDepth;
    private readonly CancellationTokenSource _deliveryCts = new();
    private readonly Task _deliveryWorker;
    private bool _disposed;

    public BackendBridge(
        CommandDispatcher dispatcher,
        EventBus eventBus,
        Action<string> sendToWeb,
        TimeProvider? timeProvider = null,
        ShellWebviewGate? shellGate = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(sendToWeb);

        _dispatcher = dispatcher;
        _sendToWeb = sendToWeb;
        _shellGate = shellGate;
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
            if (DiagnosticSwitches.ToolDiag)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Diag] command received: requestId={requestId} command={commandId}",
                    "frontend",
                    "diag");
            }

            var stopwatch = DiagnosticSwitches.ToolDiag ? System.Diagnostics.Stopwatch.StartNew() : null;
            var result = await _dispatcher
                .DispatchAsync(new CommandRequest(commandId, input, requestId), cancellationToken)
                .ConfigureAwait(false);
            SendResult(result, requestId);
            if (stopwatch is not null)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Diag] command completed in {stopwatch.ElapsedMilliseconds}ms success={result.Success} requestId={requestId} command={commandId}",
                    "frontend",
                    "diag");
            }
        }
        catch (Exception exception)
        {
            // The web message handler must never let a backend failure escape.
            if (DiagnosticSwitches.ToolDiag)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Diag] dispatch THREW: requestId={requestId} command={commandId}: {exception.GetType().Name}: {exception.Message}",
                    "frontend",
                    "diag");
            }

            SendResult(CommandResult.FromFailure(CommandErrors.CommandFailed, Array.Empty<EditorEvent>()), requestId);
        }
    }

    /// <summary>
    /// Completes when every message enqueued so far has been handed to the web
    /// broadcaster. Hang-proof by construction: the idle marker rides the SAME
    /// FIFO channel as the messages, so the worker can only complete it after
    /// delivering everything queued ahead of it — no counters or signals to race.
    /// </summary>
    public Task WaitForIdleDeliveryAsync()
    {
        if (_disposed)
            return Task.CompletedTask;

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _outgoing.Writer.TryWrite(completion);
        return completion.Task;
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
            await foreach (var item in _outgoing.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (item is TaskCompletionSource idleMarker)
                {
                    // Everything queued before this marker has been delivered.
                    idleMarker.TrySetResult();
                    continue;
                }

                var (message, enqueuedAt) = item is ToolLifecycleMessage diag
                    ? (diag.Text, diag.EnqueuedAt)
                    : (item as string, -1L);

                try
                {
                    if (message is not null)
                    {
                        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                        _sendToWeb(message);
                        Interlocked.Decrement(ref _outgoingDepth);
                        if (enqueuedAt >= 0)
                        {
                            var age = System.Diagnostics.Stopwatch.GetTimestamp() - enqueuedAt;
                            if (DiagnosticSwitches.ToolDiag)
                            {
                                Engine.Core.Utilities.Log.Warning(
                                    $"[Diag] delivered lifecycle event in {stopwatch.ElapsedMilliseconds}ms "
                                    + $"(queued {TimeSpan.FromTicks(age).TotalMilliseconds:F0}ms, backlog {_outgoingDepth}): {message}",
                                    "frontend",
                                    "diag");
                            }
                        }
                    }
                    else
                    {
                        Interlocked.Decrement(ref _outgoingDepth);
                    }
                }
                catch (Exception exception)
                {
                    // A closed webview must not break delivery for the others.
                    if (DiagnosticSwitches.ToolDiag)
                    {
                        Engine.Core.Utilities.Log.Warning(
                            $"[Diag] bridge delivery THREW: {exception.GetType().Name}: {exception.Message}",
                            "frontend",
                            "diag");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown: pending messages are moot.
        }
    }

    private sealed record ToolLifecycleMessage(string Text, long EnqueuedAt);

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
        if (IsDiagLog(editorEvent))
            return false;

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

    private static bool IsDiagLog(EditorEvent editorEvent)
    {
        var payload = editorEvent.Payload;
        if (payload.ValueKind != JsonValueKind.Object)
            return false;

        static string Read(JsonElement payload, string propertyName)
            => payload.TryGetProperty(propertyName, out var value) ? value.ToString() : string.Empty;

        return string.Equals(Read(payload, "category"), "diag", StringComparison.Ordinal);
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

    /// <summary>Queues one outgoing item (message or idle marker) behind prior work.</summary>
    private void Enqueue(object item)
    {
        if (_disposed)
            return;

        // Teardown gate: a result or event queued to a webview being torn
        // down is natively buffered by Photino and flushes inside its message
        // loop where a fault is fatal (2026-12-14 crash). Drop instead of
        // queueing — the caller gets no reply, which is moot during teardown.
        if (_shellGate is { IsClosed: true })
        {
            _shellGate.LogDropped("bridge.Enqueue", item as string ?? item.GetType().Name);
            return;
        }

        if (item is string text
            && (text.Contains("\"name\":\"ToolClosed\"") || text.Contains("\"name\":\"ToolOpened\"")))
        {
            Interlocked.Increment(ref _outgoingDepth);
            _outgoing.Writer.TryWrite(new ToolLifecycleMessage(text, System.Diagnostics.Stopwatch.GetTimestamp()));
            return;
        }

        Interlocked.Increment(ref _outgoingDepth);
        _outgoing.Writer.TryWrite(item);
    }
}
