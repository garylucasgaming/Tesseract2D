using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Content;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every <see cref="AnimTreeComponent"/> while the simulation plays.
    /// SystemsManager registers it right after <see cref="AnimationSystem"/> (same
    /// FrameUpdate bucket), so on state entry it drives the entity's existing
    /// <see cref="AnimationComponent"/> (Frames/Fps/Loop/Speed/Playing) and the
    /// animation system has already stepped for this tick. Transitions evaluate
    /// trigger, component-data conditions (cached-reflection getters), timers,
    /// completion/exit-time and any-state edges in priority order; per-cell
    /// GameEvents fire from the wrap-aware CurrentFrame diff this system diffs
    /// right after <see cref="TrackProgress"/>.
    /// </summary>
    public class AnimTreeSystem : GameSystem
    {
        private sealed class PlaybackTrack
        {
            public AnimTree? Tree;
            public string TreePath = string.Empty;
            public bool LoadFailed;
            public Spritesheet? Sheet;
            public string SheetPath = string.Empty;
            public int LastObservedFrame;

            /// <summary>Cumulative frames advanced since state entry (wrap-aware), normalized against the frame count for exit time.</summary>
            public float FramesPlayed;

            /// <summary>Frames the last TrackProgress diff advanced (consumed by FireCellEvents; 0 means nothing crossed).</summary>
            public int LastAdvanced;

            /// <summary>Seconds the current state has been active — the timer transition gate.</summary>
            public float TimeInSeconds;

            /// <summary>
            /// The StateComponent state observed on the previous tick — the diff
            /// that drives the Drive From State jump (null clears the tracking).
            /// </summary>
            public string? LastObservedStateComponentState;

            public bool WarnedNoAnim;
            public bool WarnedNoSheet;
            public bool WarnedNoStates;
        }

        private readonly Dictionary<AnimTreeComponent, PlaybackTrack> _tracks = new();
        private ContentManager? _content;

        public override IComponentQuery RequiredComponents { get; set; }

        /// <summary>
        /// Resolves a .sprsheet key to a sheet for states with an empty Frames
        /// list (all cells). The default reads through the ContentManager handed
        /// to <see cref="SetContentManager"/>; hosts and tests can inject a
        /// resolver, exactly like AnimationSystem.SheetResolver.
        /// </summary>
        public Func<string, Spritesheet?>? SheetResolver { get; set; }

        public AnimTreeSystem(Func<string, Spritesheet?>? sheetResolver = null)
        {
            RequiredComponents = Query.Has<AnimTreeComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            SheetResolver = sheetResolver;
        }

        /// <summary>Wired by SystemsManager.Render, like AnimationSystem's ContentManager.</summary>
        public void SetContentManager(ContentManager content) => _content = content;

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (ContextScene?.Context.PlayState != true)
                return;

            var live = new HashSet<AnimTreeComponent>();
            foreach (var entity in gameObjects)
            {
                var component = entity.GetComponent<AnimTreeComponent>();
                if (component is null || !component.isEnabled)
                    continue;

                live.Add(component);
                var track = GetTrack(component);

                var animation = entity.GetComponent<AnimationComponent>();
                if (animation is null)
                {
                    if (!track.WarnedNoAnim)
                    {
                        track.WarnedNoAnim = true;
                        Utilities.Log.Warning($"[AnimTree] '{EntityName(component)}' has an AnimTreeComponent but no AnimationComponent to drive.");
                    }
                    continue;
                }

                // AutoPlay arms the tree whenever play mode runs and nothing
                // stopped it on purpose; a deliberate Stop keeps it down.
                if (!component.IsPlaying)
                {
                    if (component.AutoPlay && !component.StoppedByRequest)
                        component.Play();
                    else
                    {
                        ResetTrack(track);
                        continue;
                    }
                }

                if (!string.Equals(track.TreePath, component.AnimTreePath, StringComparison.OrdinalIgnoreCase))
                    ResetTrack(track, component.AnimTreePath);

                if (track.Tree is null && !track.LoadFailed)
                    LoadTree(component, track);

                if (track.Tree is null)
                    continue;

                // Drive From State: StateComponent is the authority, so an
                // external state change overrides the pending exit-time/trigger
                // evaluation as if that transition had fired.
                var stateComponent = component.DriveFromState
                    ? component.gameObject?.GetComponent<StateComponent>()
                    : null;
                if (stateComponent is not null && TryJumpFromStateComponent(component, animation, stateComponent, track))
                    continue;

                var state = track.Tree.FindState(component.CurrentStateId);
                if (state is null)
                {
                    // Fresh start (Play() just cleared the id, or the current
                    // state vanished from the tree): enter the entry state,
                    // falling back to the first one.
                    state = track.Tree.FindState(track.Tree.EntryStateId) ?? track.Tree.States.FirstOrDefault();
                    if (state is null)
                    {
                        if (!track.WarnedNoStates)
                        {
                            track.WarnedNoStates = true;
                            Utilities.Log.Warning($"[AnimTree] Tree '{track.TreePath}' has no states; nothing to play.");
                        }
                        continue;
                    }

                    EnterState(component, animation, state, track);
                }

                // Timer gate: seconds the current state has been active; state
                // entry (above, or from a transition below) restarts it.
                track.TimeInSeconds += deltaTime;

                TrackProgress(animation, state, track);
                FireCellEvents(entity, component, state, track);
                EvaluateTransitions(component, animation, state, track);

                // Record the StateComponent's post-tick state: transitions may
                // have written back into it, and that write-back must not read
                // as an external change on the next tick.
                if (stateComponent is not null)
                    track.LastObservedStateComponentState = stateComponent.CurrentState;
            }

            // Drop tracking for entities that left the query (destroyed/disabled).
            foreach (var stale in _tracks.Keys.Where(key => !live.Contains(key)).ToList())
                _tracks.Remove(stale);
        }

        private PlaybackTrack GetTrack(AnimTreeComponent component)
        {
            if (!_tracks.TryGetValue(component, out var track))
            {
                track = new PlaybackTrack();
                _tracks[component] = track;
            }
            return track;
        }

        private static void ResetTrack(PlaybackTrack track, string? treePath = null)
        {
            track.Tree = null;
            track.LoadFailed = false;
            track.Sheet = null;
            track.SheetPath = string.Empty;
            track.FramesPlayed = 0f;
            track.LastObservedFrame = 0;
            track.LastAdvanced = 0;
            track.TimeInSeconds = 0f;
            track.WarnedNoSheet = false;
            track.WarnedNoStates = false;
            track.LastObservedStateComponentState = null;
            track.TreePath = treePath ?? track.TreePath;
        }

        private void LoadTree(AnimTreeComponent component, PlaybackTrack track)
        {
            track.TreePath = component.AnimTreePath;
            track.Tree = component.TryGetAnimTree(out var tree, ContextScene?.Context) ? tree : null;
            track.LoadFailed = track.Tree is null;
            // TryGetAnimTree already logged a warning for the missing/broken file.

            // Drive From State population runs on track (re)initialization only:
            // TryGetAnimTree reloads per call, so merging every tick would be
            // churn — AddState no-ops on duplicates, but the sync point still
            // belongs here, not in the per-tick path.
            if (track.Tree is not null && component.DriveFromState)
                MergeStatesIntoStateComponent(component, track.Tree);
        }

        /// <summary>
        /// State entry: the tree owns playback while playing — the bound
        /// animation's sheet and frames are authoritative, and the state's
        /// non-null overrides win over the animation's defaults (null keeps the
        /// AnimationComponent's current value, the authored semantics of
        /// AnimTreeState).
        /// </summary>
        private static void EnterState(AnimTreeComponent component, AnimationComponent animation, AnimTreeState state, PlaybackTrack track)
        {
            var clip = track.Tree?.ResolveStateAnimation(state);

            component.BeginState(state.Id);

            animation.SpriteSheetPath = clip?.SheetPath ?? string.Empty;
            animation.Frames = clip is null ? new List<int>() : new List<int>(clip.Frames);
            if (state.Fps.HasValue)
                animation.Fps = state.Fps.Value;
            else if (clip?.Fps is { } fps)
                animation.Fps = fps;
            if (state.Loop.HasValue)
                animation.Loop = state.Loop.Value;
            else if (clip?.Loop is { } loop)
                animation.Loop = loop;
            if (state.Speed.HasValue)
                animation.Speed = state.Speed.Value;
            else if (clip?.Speed is { } speed)
                animation.Speed = speed;
            animation.CurrentFrame = 0;
            animation.Playing = true;

            track.Sheet = null;
            track.SheetPath = string.Empty;
            track.LastObservedFrame = 0;
            track.FramesPlayed = 0f;
            track.LastAdvanced = 0;
            track.TimeInSeconds = 0f;

            WriteBackToStateComponent(component, state);
        }

        /// <summary>
        /// Drive From State write-back: tree auto-transitions (exit time, timer,
        /// conditions) publish the entered state into the entity's
        /// StateComponent. SetState no-ops when the name is unregistered or
        /// already current, so the write-back never echoes and tree states with
        /// no registered name simply do not map.
        /// </summary>
        private static void WriteBackToStateComponent(AnimTreeComponent component, AnimTreeState state)
        {
            if (!component.DriveFromState)
                return;

            var stateComponent = component.gameObject?.GetComponent<StateComponent>();
            if (stateComponent is null)
                return;

            stateComponent.SetState(StateName(state));
        }

        /// <summary>
        /// Drive From State jump: when the entity's StateComponent changed state
        /// since the last tick, the tree enters the state whose authored name
        /// (DisplayName when set, else Id) matches the new CurrentState. The
        /// diff is consumed even when nothing matches, so a state the tree
        /// reached by its own write-back never echoes back as an external
        /// change. Returns true when a jump happened; the caller skips the rest
        /// of the tick, mirroring the transition path.
        /// </summary>
        private static bool TryJumpFromStateComponent(AnimTreeComponent component, AnimationComponent animation, StateComponent stateComponent, PlaybackTrack track)
        {
            var current = stateComponent.CurrentState;
            if (string.Equals(current, track.LastObservedStateComponentState, StringComparison.Ordinal))
                return false;

            track.LastObservedStateComponentState = current; // consumed regardless of the outcome
            if (string.IsNullOrWhiteSpace(current) || track.Tree is null)
                return false;

            var target = FindStateByName(track.Tree, current);
            if (target is null || string.Equals(target.Id, component.CurrentStateId, StringComparison.OrdinalIgnoreCase))
                return false;

            EnterState(component, animation, target, track);
            return true;
        }

        /// <summary>The StateComponent-facing name of a tree state: DisplayName when authored, else the Id.</summary>
        private static string StateName(AnimTreeState state) =>
            string.IsNullOrWhiteSpace(state.DisplayName) ? state.Id : state.DisplayName;

        /// <summary>
        /// Drive From State lookup: the tree state whose authored name equals the
        /// StateComponent name exactly (ordinal, like StateComponent matching).
        /// </summary>
        private static AnimTreeState? FindStateByName(AnimTree tree, string name) =>
            tree.States.FirstOrDefault(state => string.Equals(StateName(state), name, StringComparison.Ordinal));

        /// <summary>
        /// Drive From State population: merges the tree's state names into the
        /// entity's StateComponent so SetState write-back finds them. Merge,
        /// never replace: AddState only registers missing names, so hand-added
        /// extras stay.
        /// </summary>
        private static void MergeStatesIntoStateComponent(AnimTreeComponent component, AnimTree tree)
        {
            var stateComponent = component.gameObject?.GetComponent<StateComponent>();
            if (stateComponent is null)
                return;

            foreach (var state in tree.States)
                stateComponent.AddState(StateName(state));
        }

        /// <summary>
        /// Accumulates how far the animation has played since state entry. Runs
        /// after AnimationSystem, so <see cref="AnimationComponent.CurrentFrame"/>
        /// is post-step; the delta is wrap-aware because looping sheets wrap back
        /// to 0 and AnimationSystem may advance several frames in one tick.
        /// </summary>
        private void TrackProgress(AnimationComponent animation, AnimTreeState state, PlaybackTrack track)
        {
            var frameCount = ResolveFrameCount(state, track);
            var current = animation.CurrentFrame;

            if (frameCount <= 0)
            {
                track.LastObservedFrame = current;
                return;
            }

            if (current != track.LastObservedFrame)
            {
                var advanced = current > track.LastObservedFrame
                    ? current - track.LastObservedFrame
                    : animation.Loop
                        ? frameCount - track.LastObservedFrame + current
                        : frameCount - track.LastObservedFrame;
                track.FramesPlayed += advanced;
                track.LastObservedFrame = current;
                track.LastAdvanced = advanced; // consumed by FireCellEvents below
            }

            // A non-looping animation AnimationSystem stopped has played everything.
            // The completion clamp is bookkeeping only: it must not fire cell
            // events, so LastAdvanced stays 0 on ticks that only clamp.
            if (!animation.Playing && !animation.Loop)
                track.FramesPlayed = Math.Max(track.FramesPlayed, frameCount);
        }

        /// <summary>
        /// Slice E: fires the bound animation's per-cell GameEvents when
        /// playback crossed an event-bearing cell this tick. Runs after
        /// AnimationSystem, so the crossings come from the wrap-aware cumulative
        /// count <see cref="TrackProgress"/> just advanced — absolute position
        /// <c>(start, end]</c> maps to cells via modulo, so a cell fires exactly
        /// once per crossing, dwelling on it never re-fires, and loop
        /// wrap-around keeps firing on every pass. A shared animation fires its
        /// events in whichever state is playing it.
        /// </summary>
        private void FireCellEvents(GameObject entity, AnimTreeComponent component, AnimTreeState state, PlaybackTrack track)
        {
            var advanced = track.LastAdvanced;
            track.LastAdvanced = 0; // consume: dwell ticks (no diff) must not re-fire
            var clip = track.Tree?.ResolveStateAnimation(state);
            var cellEvents = clip?.CellEvents;
            if (advanced <= 0 || cellEvents is null || cellEvents.Count == 0)
                return;

            var frameCount = ResolveFrameCount(state, track);
            if (frameCount <= 0)
                return;

            var end = (long)track.FramesPlayed; // integral: FramesPlayed only accumulates whole frames
            var start = end - advanced;
            for (var absolute = start + 1; absolute <= end; absolute++)
            {
                var cellIndex = (int)(absolute % frameCount);
                foreach (var cellEvent in cellEvents)
                {
                    if (cellEvent.CellIndex != cellIndex)
                        continue;

                    cellEvent.Bind(ResolveTarget(cellEvent, component)).Invoke();
                }
            }
        }

        /// <summary>
        /// Cell-event targets follow <see cref="TimelineSystem.ResolveTarget"/>:
        /// Guid.Empty is the tree's own entity; anything else is looked up by
        /// Guid in the live scene (an unresolvable id binds null, and invoking
        /// that GameEvent is a safe no-op).
        /// </summary>
        private GameObject? ResolveTarget(AnimTreeCellEvent cellEvent, AnimTreeComponent component)
        {
            if (cellEvent.TargetGameObjectId == Guid.Empty)
                return component.gameObject;

            return ContextScene?.Entities.Find(cellEvent.TargetGameObjectId);
        }

        private void EvaluateTransitions(AnimTreeComponent component, AnimationComponent animation, AnimTreeState state, PlaybackTrack track)
        {
            var tree = track.Tree!;
            var frameCount = ResolveFrameCount(state, track);

            // TransitionsForEvaluation yields the state's own transitions plus
            // any-state edges (Slice D), ordered by descending priority; the
            // first satisfied one wins and only one transition runs per tick.
            foreach (var transition in tree.TransitionsForEvaluation(state.Id))
            {
                // An any-state edge aimed at the state we are already in would
                // re-enter it every tick — never satisfied.
                if (transition.IsAnyState &&
                    string.Equals(transition.ToStateId, state.Id, StringComparison.OrdinalIgnoreCase))
                    continue;

                var target = tree.FindState(transition.ToStateId);
                if (target is null)
                {
                    Utilities.Log.Warning($"[AnimTree] Transition from '{transition.FromStateId}' targets unknown state '{transition.ToStateId}' in '{track.TreePath}'.");
                    continue;
                }

                if (!HasTimeGateBeenReached(transition, animation, frameCount, track))
                    continue;
                if (!IsTriggerSatisfied(transition, component))
                    continue;
                if (!AreConditionsSatisfied(component, transition))
                    continue;

                if (!string.IsNullOrWhiteSpace(transition.Trigger))
                    component.PendingTriggers.Remove(transition.Trigger);

                EnterState(component, animation, target, track);
                return;
            }
        }

        /// <summary>
        /// Timer transitions (Slice D) replace exit time: when a timer is set
        /// above zero, the transition fires once the state has been active that
        /// long. Otherwise the authored exit-time fraction gates playback.
        /// </summary>
        private static bool HasTimeGateBeenReached(AnimTreeTransition transition, AnimationComponent animation, int frameCount, PlaybackTrack track)
        {
            var timer = transition.TimerSeconds;
            if (timer.HasValue && timer.Value > 0f)
                return track.TimeInSeconds >= timer.Value;

            var fraction = transition.ExitTimeFraction;
            if (fraction <= 0f)
                return true;

            if (frameCount > 0)
            {
                if (track.FramesPlayed / frameCount >= fraction)
                    return true;
                return false;
            }

            // Frame count unknown (sheet unresolved): only hard completion gates.
            return !animation.Playing && !animation.Loop;
        }

        private static bool IsTriggerSatisfied(AnimTreeTransition transition, AnimTreeComponent component) =>
            string.IsNullOrWhiteSpace(transition.Trigger) || component.PendingTriggers.Contains(transition.Trigger);

        /// <summary>
        /// Component-data conditions via cached-reflection getters (Slice D):
        /// every authored condition must hold, and anything unresolvable —
        /// component absent from the entity, unknown property, bad coercion —
        /// evaluates false rather than throwing.
        /// </summary>
        private static bool AreConditionsSatisfied(AnimTreeComponent component, AnimTreeTransition transition) =>
            AnimTreeConditionEvaluator.AreSatisfied(component.gameObject, transition.Conditions);

        /// <summary>
        /// Authored Frames win; empty means every cell of the bound
        /// animation's sheet in row-major order — the same rule
        /// AnimationSystem applies.
        /// </summary>
        private int ResolveFrameCount(AnimTreeState state, PlaybackTrack track)
        {
            var clip = track.Tree?.ResolveStateAnimation(state);
            if (clip is not null && clip.Frames.Count > 0)
                return clip.Frames.Count;

            var sheetPath = clip?.SheetPath;
            var sheet = EnsureSheet(sheetPath, track);
            if (sheet is null)
            {
                // Deferred content wiring (pre-render Update on a fresh host) is
                // not a bad path; wait for the ContentManager instead of warning.
                var canLoadSheet = SheetResolver is not null || _content is not null;
                if (canLoadSheet && !track.WarnedNoSheet && !string.IsNullOrWhiteSpace(sheetPath))
                {
                    track.WarnedNoSheet = true;
                    Utilities.Log.Warning($"[AnimTree] No .sprsheet loaded for key '{sheetPath}'; exit-time fractions fall back to hard completion.");
                }
                return 0;
            }

            return Math.Max(0, sheet.Columns) * Math.Max(0, sheet.Rows);
        }

        private Spritesheet? EnsureSheet(string path, PlaybackTrack track)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            if (track.Sheet is not null && track.SheetPath == path)
                return track.Sheet;

            if (SheetResolver is null && _content is null)
                return null;

            var sheet = SheetResolver?.Invoke(path) ?? LoadFromContent(path);
            if (sheet is null)
                return null;

            track.Sheet = sheet;
            track.SheetPath = path;
            return sheet;
        }

        private Spritesheet? LoadFromContent(string path)
        {
            if (_content is null)
                return null;

            // The live scene context is authoritative, mirroring AnimationSystem.
            var sheet = Spritesheet.TryLoad(_content, path, ContextScene?.Context);
            if (sheet is null)
                return null;

            try
            {
                sheet.LoadTexture(_content);
            }
            catch (Exception exception)
            {
                Utilities.Log.Error($"[AnimTree] Sheet '{path}' texture failed to load: {exception.Message}");
                return null;
            }

            return sheet;
        }

        private static string EntityName(AnimTreeComponent component) =>
            component.gameObject?.Name ?? "<unnamed>";
    }
}
