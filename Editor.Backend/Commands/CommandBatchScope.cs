using System;
using System.Collections.Generic;
using System.Threading;

namespace Editor.Backend.Commands;

/// <summary>
/// Ambient context opened by the dispatcher around a <c>command.batch</c>
/// sub-request loop. Command handlers consult <see cref="Current"/> to defer
/// per-operation heavy work (e.g. Map.RebuildTileDataGrid) for the whole
/// batch: they register one deferral scope per key, and disposing the batch
/// scope disposes every tracked deferral, flushing the coalesced work once.
///
/// The scope itself is generic — it never references maps or any handler
/// type, so the dispatcher stays decoupled from the commands it runs.
/// <see cref="Current"/> is <see cref="AsyncLocal"/> so concurrent batches
/// (separate frontend requests) each see their own scope, and the value
/// flows across the dispatcher's awaits. Top-level (non-batch) dispatches
/// never open a scope, so <see cref="Current"/> is null there and handlers
/// keep their immediate single-operation behavior.
/// </summary>
public sealed class CommandBatchScope : IDisposable
{
    private static readonly AsyncLocal<CommandBatchScope?> CurrentScope = new();

    /// <summary>The scope of the command.batch currently executing, or null outside a batch.</summary>
    public static CommandBatchScope? Current => CurrentScope.Value;

    private readonly Dictionary<object, IDisposable> _deferred = new();
    private bool _disposed;

    private CommandBatchScope()
    {
    }

    /// <summary>Opens a batch scope and makes it <see cref="Current"/> for this async flow.</summary>
    public static CommandBatchScope Begin()
    {
        var scope = new CommandBatchScope();
        CurrentScope.Value = scope;
        return scope;
    }

    /// <summary>
    /// Tracks one deferral scope per key (e.g. a Map instance) for the rest of
    /// the batch. The first call for a key creates the deferral via
    /// <paramref name="factory"/>; later calls for the same key are no-ops so
    /// per-operation handlers can call this unconditionally.
    /// </summary>
    public void Defer(object key, Func<IDisposable> factory)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        if (_deferred.ContainsKey(key))
            return;

        _deferred[key] = factory();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CurrentScope.Value = null;

        // Flush in registration order; a failing flush must not lose the
        // batch result, so each deferral is disposed defensively.
        foreach (var deferral in _deferred.Values)
        {
            try
            {
                deferral.Dispose();
            }
            catch (Exception ex)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"command.batch deferred-work flush failed: {ex.Message}", source: "CommandBatch");
            }
        }

        _deferred.Clear();
    }
}
