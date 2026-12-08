using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Opt-in animation state-machine controller: binds one <c>.animtree</c>
    /// asset key to the entity and drives the entity's existing
    /// <see cref="AnimationComponent"/> from it (Frames/Fps/Loop/Speed/Playing on
    /// state entry; <c>AnimationSystem</c> keeps stepping). Entities without this
    /// component animate exactly as before. Gameplay code and GameEvents control
    /// it through <see cref="Play"/>/<see cref="Stop"/>/<see cref="SetTrigger(string)"/>
    /// — GameEvents invoke parameterless methods, so the parameterless
    /// <see cref="SetTrigger()"/> fires <see cref="DefaultTrigger"/>, mirroring
    /// TimelineComponent's DefaultChain/Play() pair. Runtime playback state lives
    /// in private fields behind get-only properties so ComponentSerializer skips
    /// it (same rule as TimelineComponent.ActiveChains).
    /// </summary>
    public class AnimTreeComponent : GameComponent
    {
        private string _animTreePath = string.Empty;
        private bool _isPlaying;
        private bool _stoppedByRequest;
        private string _currentStateId = string.Empty;

        /// <summary>Asset key of the .animtree (relative to the project's AnimTrees folder).</summary>
        [AssetRef(typeof(AnimTree))]
        [HelpBox(".animtree asset key relative to the project's AnimTrees folder, e.g. \"player/combat\".")]
        public string AnimTreePath
        {
            get => _animTreePath;
            set => _animTreePath = value ?? string.Empty;
        }

        /// <summary>Trigger fired by the parameterless <see cref="SetTrigger()"/> GameEvent form; empty does nothing.</summary>
        [HelpBox("Trigger fired by the parameterless SetTrigger() GameEvent form, e.g. \"Attack\".")]
        public string DefaultTrigger { get; set; } = string.Empty;

        /// <summary>
        /// Starts the tree from its entry state whenever play mode is running and
        /// the tree is not playing (a deliberate <see cref="Stop"/> keeps it down
        /// until the next <see cref="Play"/>).
        /// </summary>
        [ToggleButton]
        public bool AutoPlay { get; set; }

        /// <summary>True while the tree drives the sibling AnimationComponent.</summary>
        public bool IsPlaying => _isPlaying;

        /// <summary>Set when <see cref="Stop"/> was called, so AutoPlay does not immediately restart it.</summary>
        public bool StoppedByRequest => _stoppedByRequest;

        /// <summary>Id of the state the tree is currently in; empty until the system enters the entry state.</summary>
        public string CurrentStateId => _currentStateId;

        /// <summary>Triggers fired via SetTrigger and not yet consumed by a transition (runtime state, not serialized).</summary>
        public HashSet<string> PendingTriggers { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Loads the bound tree. Returns false when the path is empty or the file
        /// is missing/broken. Reloads the YAML per call so editor edits show up on
        /// the next start, like TimelineComponent.TryGetTimeline.
        /// </summary>
        public bool TryGetAnimTree(out AnimTree? tree, IEngineContext? context = null)
        {
            tree = string.IsNullOrWhiteSpace(_animTreePath) ? null : AnimTree.TryLoad(_animTreePath, context);
            return tree is not null;
        }

        /// <summary>Starts (or restarts) the tree from its entry state.</summary>
        public void Play()
        {
            _isPlaying = true;
            _stoppedByRequest = false;
            _currentStateId = string.Empty; // the system enters the entry state on its next tick
        }

        /// <summary>
        /// Stops driving the sibling AnimationComponent: the animation keeps its
        /// last state's playback settings, the tree just stops evaluating
        /// transitions, and pending triggers are dropped.
        /// </summary>
        public void Stop()
        {
            _isPlaying = false;
            _stoppedByRequest = true;
            _currentStateId = string.Empty;
            PendingTriggers.Clear();
        }

        /// <summary>Fires a named trigger; the first transition that uses it consumes it.</summary>
        public void SetTrigger(string name)
        {
            if (!string.IsNullOrWhiteSpace(name))
                PendingTriggers.Add(name);
        }

        /// <summary>Parameterless GameEvent-callable form: fires <see cref="DefaultTrigger"/>.</summary>
        public void SetTrigger() => SetTrigger(DefaultTrigger);

        /// <summary>AnimTreeSystem-only: records the entered state (runtime state, not serialized).</summary>
        internal void BeginState(string stateId) => _currentStateId = stateId ?? string.Empty;
    }
}
