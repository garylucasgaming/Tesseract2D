using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Core.ECS
{
    /// <summary>
    /// Snapshot of the SpriteBatch render state a host had active when it opened
    /// the batch that scene systems draw into. <see cref="Systems.SpriteRenderSystem"/>
    /// owns short per-effect sub-batches: it must close the host's batch and
    /// re-open it with this state plus an effect so the sampler/blend/transform
    /// parity is preserved across hosts (the editor camera batch runs with the
    /// default LinearClamp sampler, play-mode hosts run PointClamp).
    /// Property defaults mirror <c>SpriteBatch.Begin()</c> defaults.
    /// </summary>
    public sealed class SpriteBatchState
    {
        /// <summary>Defaults to Deferred — the sort mode every current host uses.</summary>
        public SpriteSortMode SortMode { get; init; } = SpriteSortMode.Deferred;

        public BlendState BlendState { get; init; } = BlendState.AlphaBlend;

        public SamplerState SamplerState { get; init; } = SamplerState.LinearClamp;

        public DepthStencilState DepthStencilState { get; init; } = DepthStencilState.None;

        public RasterizerState RasterizerState { get; init; } = RasterizerState.CullCounterClockwise;

        /// <summary>Null matches the hosts' transform-less Begin calls (identity).</summary>
        public Matrix? TransformMatrix { get; init; } = null;

        /// <summary>Re-opens a batch with this state, optionally injecting an effect.</summary>
        public void Begin(SpriteBatch spriteBatch, Effect? effect = null)
        {
            spriteBatch.Begin(SortMode, BlendState, SamplerState, DepthStencilState, RasterizerState, effect, TransformMatrix);
        }
    }
}
