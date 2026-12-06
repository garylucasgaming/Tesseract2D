using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Binds one <c>.timeline</c> asset key to the entity and owns that
    /// entity's active chain playbacks. The system advances and fires them;
    /// other code (gameplay scripts, GameEvents) starts/stops chains through
    /// <see cref="Play(string)"/>/<see cref="Stop"/>. The parameterless
    /// <see cref="Play"/> plays the chain named in <see cref="DefaultChain"/>
    /// (falling back to the timeline's first chain) so an InputAction GameEvent
    /// can start a timeline directly — GameEvents invoke parameterless methods.
    /// </summary>
    public class TimelineComponent : GameComponent
    {
        private string _timelinePath = string.Empty;

        /// <summary>Asset key of the .timeline (relative to the project's Timelines folder).</summary>
        [Timeline]
        [HelpBox(".timeline asset key relative to the project's Timelines folder, e.g. \"cinematics/intro\".")]
        public string TimelinePath
        {
            get => _timelinePath;
            set => _timelinePath = value ?? string.Empty;
        }

        /// <summary>
        /// Chain played by the parameterless <see cref="Play"/>; empty falls
        /// back to the timeline's first chain.
        /// </summary>
        [HelpBox("Chain fired by Play() GameEvents; empty plays the timeline's first chain.")]
        public string DefaultChain { get; set; } = string.Empty;

        /// <summary>
        /// Active play-throughs, advanced once per frame by TimelineSystem.
        /// Play-once semantics: each entry fires its chain's events once and is
        /// removed by the system when the chain finishes.
        /// </summary>
        public List<TimelineChainPlayback> ActiveChains { get; } = new();

        /// <summary>
        /// Loads the bound timeline. Returns false when the path is empty or the
        /// file is missing/broken. Reloads the YAML per call so editor edits show
        /// up on the next Play, like CurveComponent.TryGetCurve.
        /// </summary>
        public bool TryGetTimeline(out Timeline? timeline, IEngineContext? context = null)
        {
            timeline = string.IsNullOrWhiteSpace(_timelinePath) ? null : Timeline.TryLoad(_timelinePath, context);
            return timeline is not null;
        }

        /// <summary>
        /// Starts (or restarts) the named chain. Play-once: a chain already
        /// running is reset so repeated triggers restart it from the top.
        /// </summary>
        public void Play(string chainName)
        {
            if (!TryGetTimeline(out var timeline) || timeline is null)
            {
                Utilities.Log.Warning($"[TimelineComponent] No timeline loaded for key '{_timelinePath}'; Play('{chainName}') ignored.");
                return;
            }

            var chain = string.IsNullOrWhiteSpace(chainName)
                ? timeline.FindChain(DefaultChain)
                : timeline.FindChain(chainName);

            if (chain is null)
            {
                // An explicitly named but missing chain is a real miss: warn and
                // do not fire anything. Only the parameterless form (empty
                // chainName) falls back to the timeline's first chain.
                if (string.IsNullOrWhiteSpace(chainName) && timeline.Chains.Count > 0)
                {
                    chain = timeline.Chains[0];
                }
                else
                {
                    Utilities.Log.Warning($"[TimelineComponent] Timeline '{_timelinePath}' has no chain '{(string.IsNullOrWhiteSpace(chainName) ? DefaultChain : chainName)}'.");
                    return;
                }
            }

            // Restart semantics: drop any playback of this chain, then start fresh.
            ActiveChains.RemoveAll(playback =>
                string.Equals(playback.ChainName, chain.Name, StringComparison.OrdinalIgnoreCase));
            ActiveChains.Add(new TimelineChainPlayback(chain, chain.Name));
        }

        /// <summary>
        /// Parameterless GameEvent-callable form: plays <see cref="DefaultChain"/>,
        /// falling back to the timeline's first chain.
        /// </summary>
        public void Play() => Play(DefaultChain);

        /// <summary>Stops every active chain on this component.</summary>
        public void Stop() => ActiveChains.Clear();
    }
}
