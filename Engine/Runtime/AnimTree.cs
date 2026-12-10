using Engine.Core.ECS;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Runtime form of a <c>.animtree</c> asset: a Unity-Animator-style state
    /// machine over <c>.sprsheet</c> playback. States are pure machine nodes
    /// bound to reusable <see cref="AnimTreeAnimation"/> clips (Slice: states
    /// and animations are separate node types; legacy trees with inline sheet
    /// payloads load through synthesized implicit clips — see
    /// <see cref="ResolveStateAnimation"/>). <c>AnimTreeComponent</c> drives the
    /// entity's existing <c>AnimationComponent</c> from them; transitions carry
    /// a trigger name, component-data conditions, exit time, and a priority.
    /// Parameters are not stored — conditions reference entity component
    /// properties by name.
    /// </summary>
    public sealed class AnimTree
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>Id of the state playback starts in (the implicit entry node).</summary>
        public string EntryStateId { get; set; } = string.Empty;

        /// <summary>
        /// Editor canvas position of the implicit Any State node (any-state
        /// edges are transitions with an empty from-state — the node itself is
        /// editor-only metadata). Null when absent: trees authored before the
        /// node existed keep their computed anchor.
        /// </summary>
        public float? AnyStateX { get; set; }
        public float? AnyStateY { get; set; }

        public List<AnimTreeAnimation> Animations { get; } = new();

        public List<AnimTreeState> States { get; } = new();

        public List<AnimTreeTransition> Transitions { get; } = new();

        public AnimTreeState? FindState(string stateId) =>
            States.Find(state => string.Equals(state.Id, stateId, StringComparison.OrdinalIgnoreCase));

        public AnimTreeAnimation? FindAnimation(string animationId) =>
            Animations.Find(animation =>
                string.Equals(animation.Id, animationId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The animation a state plays: the clip its binding edge points at.
        /// States bound inline by legacy trees were already given a synthesized
        /// <see cref="AnimTreeAnimation"/> plus an <see cref="AnimTreeState.AnimationId"/>
        /// by the loader, so both file shapes resolve through this one call.
        /// Null when the state has no binding (a validation warning).
        /// </summary>
        public AnimTreeAnimation? ResolveStateAnimation(AnimTreeState state) =>
            string.IsNullOrWhiteSpace(state.AnimationId) ? null : FindAnimation(state.AnimationId);

        /// <summary>
        /// Transitions leaving one state ordered by descending priority — the
        /// order the runtime evaluates them in (highest satisfied wins).
        /// </summary>
        public List<AnimTreeTransition> TransitionsFrom(string stateId)
        {
            var result = Transitions.FindAll(transition =>
                string.Equals(transition.FromStateId, stateId, StringComparison.OrdinalIgnoreCase));
            result.Sort((a, b) => b.Priority.CompareTo(a.Priority));
            return result;
        }

        /// <summary>
        /// Transitions the runtime evaluates while in <paramref name="stateId"/>:
        /// the state's own outgoing transitions plus any-state edges (empty
        /// from-state, Slice D), ordered by descending priority with a stable
        /// sort so equal priorities keep authoring order — the first satisfied
        /// transition wins.
        /// </summary>
        public List<AnimTreeTransition> TransitionsForEvaluation(string stateId)
        {
            return Transitions
                .Where(transition =>
                    string.IsNullOrWhiteSpace(transition.FromStateId) ||
                    string.Equals(transition.FromStateId, stateId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(transition => transition.Priority)
                .ToList();
        }

        /// <summary>
        /// Resolves a <c>.animtree</c> asset key relative to the project's
        /// AnimTrees folder. Returns null when no project is mounted or the key
        /// is empty — animation trees are editor-authored data assets, so there
        /// is no content-root fallback.
        /// </summary>
        public static string? ResolvePath(string assetKey, IEngineContext? context = null)
        {
            if (string.IsNullOrWhiteSpace(assetKey))
                return null;

            var effectiveContext = context ?? EngineContext.Current;
            if (!effectiveContext.IsProjectLoaded)
                return null;

            var cleanKey = assetKey.Replace('\\', '/').Trim().TrimStart('/');
            if (cleanKey.EndsWith(".animtree", StringComparison.OrdinalIgnoreCase))
                cleanKey = cleanKey[..^".animtree".Length];

            return Path.Combine(effectiveContext.AnimTreesPath, cleanKey + ".animtree");
        }

        /// <summary>
        /// Loads the <c>.animtree</c> file for an asset key. Returns null with a
        /// warning instead of throwing so a stale tree reference cannot break a
        /// gameplay update — the same contract as <see cref="Curve.TryLoad"/> and
        /// <see cref="NodeGraph.TryLoad"/>.
        /// </summary>
        public static AnimTree? TryLoad(string assetKey, IEngineContext? context = null)
        {
            var path = ResolvePath(assetKey, context);
            if (path is null || !File.Exists(path))
            {
                Log.Warning($"[AnimTree] No .animtree file for key '{assetKey}' (looked at '{path ?? "unresolvable"}').");
                return null;
            }

            try
            {
                return Serialization.AnimTreeSerializer.Load(path);
            }
            catch (Exception exception)
            {
                Log.Error($"[AnimTree] Failed to load '{path}': {exception.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// One playback state: a pure machine node in the graph. Its animation is
    /// a separate <see cref="AnimTreeAnimation"/> clip bound by an edge
    /// (<see cref="AnimationId"/>, one animation per state; one animation can
    /// serve many states). Fps/Loop/Speed stay here as per-state playback
    /// overrides — null keeps the bound animation's value.
    /// </summary>
    public sealed class AnimTreeState
    {
        public string Id { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        /// <summary>
        /// Id of the <see cref="AnimTreeAnimation"/> this state plays, authored
        /// as a binding edge animation → state in the editor tool. Empty when
        /// the state has no animation bound yet.
        /// </summary>
        public string AnimationId { get; set; } = string.Empty;

        /// <summary>Frames-per-second override; null keeps the bound animation's value.</summary>
        public float? Fps { get; set; }

        /// <summary>Loop override; null keeps the bound animation's value.</summary>
        public bool? Loop { get; set; }

        /// <summary>Playback speed override; null keeps the bound animation's value.</summary>
        public float? Speed { get; set; }

        /// <summary>Editor canvas position of the state node.</summary>
        public float X { get; set; }
        public float Y { get; set; }
    }

    /// <summary>
    /// One reusable animation clip: everything intrinsic to a playback
    /// definition — the spritesheet asset, its frame list, playback defaults
    /// and per-cell events. Bound into states by id so several states can
    /// share one sheet with different overrides.
    /// </summary>
    public sealed class AnimTreeAnimation
    {
        public string Id { get; set; } = string.Empty;

        /// <summary>Content asset key of the <c>.sprsheet</c> to play (resolved via Spritesheet.TryLoad).</summary>
        public string SheetPath { get; set; } = string.Empty;

        /// <summary>Slice indices to play in order; empty means every cell of the sheet.</summary>
        public List<int> Frames { get; } = new();

        /// <summary>Frames-per-second default; a state override wins when set.</summary>
        public float? Fps { get; set; }

        /// <summary>Loop default; a state override wins when set.</summary>
        public bool? Loop { get; set; }

        /// <summary>Playback speed default; a state override wins when set.</summary>
        public float? Speed { get; set; }

        /// <summary>Per-cell GameEvents, fired when playback crosses the carrying cell.</summary>
        public List<AnimTreeCellEvent> CellEvents { get; } = new();

        /// <summary>Editor canvas position of the animation node.</summary>
        public float X { get; set; }
        public float Y { get; set; }

        /// <summary>When true, cells that carry events are exposed as typed output ports on the node.</summary>
        public bool ExposeCellPorts { get; set; }
    }

    /// <summary>
    /// One per-cell GameEvent: the same TargetGameObjectId / component / method
    /// triple <see cref="TimelineAction"/> embeds, bound to a live entity the
    /// same way (<see cref="Bind(GameObject?)"/>, mirroring
    /// <c>TimelineAction.Bind</c>). Guid.Empty targets the tree's own entity.
    /// </summary>
    public sealed class AnimTreeCellEvent
    {
        /// <summary>Sheet slice index the event fires on.</summary>
        public int CellIndex { get; set; }

        public Guid TargetGameObjectId { get; set; } = Guid.Empty;

        public string TargetComponentTypeName { get; set; } = string.Empty;

        public string MethodName { get; set; } = string.Empty;

        /// <summary>
        /// Returns the <see cref="GameEvent"/> for this cell with the resolved
        /// target bound. A null target (unresolvable id) still yields an event —
        /// invoking it is a safe no-op, mirroring GameEvent's own guard.
        /// </summary>
        public GameEvent Bind(GameObject? target)
        {
            return new GameEvent
            {
                TargetGameObject = target,
                TargetComponentTypeName = TargetComponentTypeName,
                MethodName = MethodName,
            };
        }
    }

    /// <summary>One directed transition between two states.</summary>
    public sealed class AnimTreeTransition
    {
        public string FromStateId { get; set; } = string.Empty;

        public string ToStateId { get; set; } = string.Empty;

        /// <summary>Trigger name set via the runtime component's SetTrigger; empty when unused.</summary>
        public string Trigger { get; set; } = string.Empty;

        /// <summary>Component-data conditions; all must hold (component properties, referenced by name).</summary>
        public List<AnimTreeCondition> Conditions { get; } = new();

        /// <summary>Auto-transition once playback passes this fraction (0..1) of the state's animation; 1 = on completion.</summary>
        public float ExitTimeFraction { get; set; } = 1f;

        /// <summary>
        /// Timer gate in seconds: when set above 0, the transition fires once the
        /// from-state has been active that long, taking the place of the exit
        /// time fraction. Null (the serialized default) means no timer.
        /// </summary>
        public float? TimerSeconds { get; set; }

        /// <summary>Higher-priority transitions are evaluated first.</summary>
        public int Priority { get; set; }

        /// <summary>Any-state edge: empty from-state leaves whatever state is current (Slice D).</summary>
        public bool IsAnyState => string.IsNullOrWhiteSpace(FromStateId);
    }

    /// <summary>One component-data condition, e.g. PhysicsBody.IsGrounded == true.</summary>
    public sealed class AnimTreeCondition
    {
        /// <summary>Short or full name of the component type to read.</summary>
        public string ComponentType { get; set; } = string.Empty;

        /// <summary>Property name on that component.</summary>
        public string PropertyName { get; set; } = string.Empty;

        /// <summary>Comparison operator: ==, !=, &gt;, &lt;, IsTrue, IsFalse.</summary>
        public string Operator { get; set; } = string.Empty;

        /// <summary>Right-hand side as authored; the runtime parses it per operator.</summary>
        public string Value { get; set; } = string.Empty;
    }
}
