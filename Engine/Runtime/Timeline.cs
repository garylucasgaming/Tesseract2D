using Engine.Core.ECS;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>What a timeline action does when the chain walk reaches it.</summary>
    public enum TimelineActionKind
    {
        /// <summary>Advances accumulated time before the following actions.</summary>
        Wait,

        /// <summary>Fires one GameEvent (target GameObject + component + method).</summary>
        Event,

        /// <summary>
        /// A type token this build does not implement (newer schema or
        /// hand-authored). Playback skips it without failing, and the
        /// serializer preserves the raw token so files round-trip until the
        /// type gets real semantics.
        /// </summary>
        Unknown
    }

    /// <summary>
    /// One entry in a timeline chain: either a <c>Wait</c> (duration in seconds)
    /// or an <c>Event</c> (the same target/component/method triple the inspector
    /// GameEvent widget authors). Delay-from-previous-entry emerges from Wait
    /// placement: an event fires once the accumulated time crosses every Wait
    /// ahead of it in the chain.
    /// </summary>
    public sealed class TimelineAction
    {
        public TimelineActionKind Kind { get; set; } = TimelineActionKind.Wait;

        /// <summary>
        /// Original type token for <see cref="TimelineActionKind.Unknown"/>
        /// actions (empty for known kinds); kept so the serializer can
        /// round-trip types this build does not implement yet.
        /// </summary>
        public string RawType { get; set; } = string.Empty;

        /// <summary>Wait duration in seconds; ignored for Event actions.</summary>
        public float Seconds { get; set; }

        /// <summary>Id of the scene GameObject the Event targets; Event only.</summary>
        public Guid TargetGameObjectId { get; set; } = Guid.Empty;

        public string TargetComponentTypeName { get; set; } = string.Empty;

        public string MethodName { get; set; } = string.Empty;

        // Per-load GameEvent binding: each Play() reloads the asset, so a cache
        // on the action lives for exactly one playback run and keeps the
        // reflective method delegate warm across repeated fires.
        private GameEvent? _boundEvent;

        /// <summary>
        /// Returns the reusable GameEvent for this action with the resolved
        /// target bound. A null target (unresolvable id) still yields an event —
        /// invoking it is a safe no-op, mirroring GameEvent's own guard.
        /// </summary>
        public GameEvent Bind(GameObject? target)
        {
            if (_boundEvent is null)
            {
                _boundEvent = new GameEvent
                {
                    TargetGameObject = target,
                    TargetComponentTypeName = TargetComponentTypeName,
                    MethodName = MethodName,
                };
            }

            return _boundEvent;
        }
    }

    /// <summary>One named, free-form chain: a flat ordered sequence of actions.</summary>
    public sealed class TimelineChain
    {
        public string Name { get; set; } = string.Empty;
        public List<TimelineAction> Actions { get; set; } = new();

        /// <summary>Chain length in seconds: the sum of Wait durations.</summary>
        public float TotalDuration
        {
            get
            {
                var total = 0f;
                foreach (var action in Actions)
                {
                    if (action.Kind == TimelineActionKind.Wait)
                        total += Math.Max(0f, action.Seconds);
                }

                return total;
            }
        }
    }

    /// <summary>
    /// Runtime form of a <c>.timeline</c> asset: named event chains with waits —
    /// not a cutscene/tween timeline. Chains are authored in the timeline editor
    /// tool and played by <see cref="Engine.Core.ECS.Components.TimelineComponent"/>
    /// via <see cref="Engine.Core.ECS.Systems.TimelineSystem"/>.
    /// </summary>
    public sealed class Timeline
    {
        public string Name { get; set; } = string.Empty;
        public List<TimelineChain> Chains { get; set; } = new();

        /// <summary>
        /// Finds a chain by name (ordinal ignore-case). Null when absent —
        /// chain names are free-form, so a stale chain reference is a normal
        /// authoring state, not an error.
        /// </summary>
        public TimelineChain? FindChain(string? chainName)
        {
            if (string.IsNullOrWhiteSpace(chainName))
                return null;

            foreach (var chain in Chains)
            {
                if (string.Equals(chain.Name, chainName, StringComparison.OrdinalIgnoreCase))
                    return chain;
            }

            return null;
        }

        /// <summary>
        /// Resolves a <c>.timeline</c> asset key relative to the project's
        /// Timelines folder. Returns null when no project is mounted or the key
        /// is empty — timelines are editor-authored data assets with no
        /// content-root fallback.
        /// </summary>
        public static string? ResolvePath(string assetKey, IEngineContext? context = null)
        {
            if (string.IsNullOrWhiteSpace(assetKey))
                return null;

            var effectiveContext = context ?? EngineContext.Current;
            if (!effectiveContext.IsProjectLoaded)
                return null;

            var cleanKey = assetKey.Replace('\\', '/').Trim().TrimStart('/');
            if (cleanKey.EndsWith(".timeline", StringComparison.OrdinalIgnoreCase))
                cleanKey = cleanKey[..^".timeline".Length];

            return Path.Combine(effectiveContext.TimelinesPath, cleanKey + ".timeline");
        }

        /// <summary>
        /// Loads the <c>.timeline</c> file for an asset key. Returns null with a
        /// warning instead of throwing so a stale timeline reference cannot break
        /// a gameplay update.
        /// </summary>
        public static Timeline? TryLoad(string assetKey, IEngineContext? context = null)
        {
            var path = ResolvePath(assetKey, context);
            if (path is null || !File.Exists(path))
            {
                Log.Warning($"[Timeline] No .timeline file for key '{assetKey}' (looked at '{path ?? "unresolvable"}').");
                return null;
            }

            try
            {
                return Serialization.TimelineSerializer.Load(path);
            }
            catch (Exception exception)
            {
                Log.Error($"[Timeline] Failed to load '{path}': {exception.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// One active play-through of a chain: play-once semantics with a cursor.
    /// <see cref="Advance"/> consumes delta time against the chain's Waits, fires
    /// Event actions in order as the cursor crosses them, and reports the chain
    /// finished once every action has fired. Re-invoking Play builds a fresh
    /// playback, so restart is just remove-and-re-add.
    /// </summary>
    public sealed class TimelineChainPlayback
    {
        private float _waitRemaining;

        public TimelineChainPlayback(TimelineChain chain, string chainName)
        {
            Chain = chain ?? throw new ArgumentNullException(nameof(chain));
            ChainName = chainName ?? string.Empty;
        }

        public TimelineChain Chain { get; }

        public string ChainName { get; }

        /// <summary>Cursor: index of the next action that has not fired yet.</summary>
        public int NextActionIndex { get; private set; }

        /// <summary>True while the cursor sits on a Wait (time still to burn).</summary>
        public bool IsWaiting => Chain.Actions is { Count: > 0 } actions &&
            NextActionIndex < actions.Count &&
            actions[NextActionIndex].Kind == TimelineActionKind.Wait;

        /// <summary>
        /// Advances playback by <paramref name="deltaTime"/>, firing every Event
        /// the cursor reaches. <paramref name="resolveTarget"/> maps an Event
        /// action to its target GameObject (null is allowed; the event then
        /// no-ops). Returns false once the chain has fully fired; the caller
        /// should drop the playback then.
        /// </summary>
        public bool Advance(float deltaTime, Func<TimelineAction, GameObject?>? resolveTarget)
        {
            var actions = Chain.Actions;
            while (true)
            {
                if (NextActionIndex >= actions.Count)
                    return false;

                var action = actions[NextActionIndex];

                if (action.Kind == TimelineActionKind.Unknown)
                {
                    // Types this build does not implement are skipped: a
                    // future schema can neither wedge playback into an event
                    // fire nor stall it.
                    NextActionIndex++;
                    continue;
                }

                if (action.Kind == TimelineActionKind.Event)
                {
                    // Events have zero duration: fire on the frame the cursor
                    // reaches them and keep walking. Consecutive events fire in
                    // order within the same frame.
                    action.Bind(resolveTarget?.Invoke(action)).Invoke();
                    NextActionIndex++;
                    continue;
                }

                // Entered a new Wait: arm its full duration once.
                if (_waitRemaining <= 0f)
                    _waitRemaining = Math.Max(0f, action.Seconds);

                if (deltaTime >= _waitRemaining)
                {
                    deltaTime -= _waitRemaining;
                    _waitRemaining = 0f;
                    NextActionIndex++;
                    continue;
                }

                _waitRemaining -= Math.Max(0f, deltaTime);
                return true;
            }
        }
    }
}
