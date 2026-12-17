using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every <see cref="AnimationComponent"/> while the simulation plays
    /// and pushes the current slice onto its sprite through the sprite's runtime
    /// override surface (<see cref="SpriteComponent.OverrideTexture"/> /
    /// <see cref="SpriteComponent.OverrideSourceRectangle"/>), never through the
    /// sprite's authored fields. Sheets load lazily per path; stopping the
    /// simulation clears overrides and restores each animation's start frame.
    /// </summary>
    public class AnimationSystem : GameSystem
    {
        private sealed class AnimEntry
        {
            public AnimEntry(AnimationComponent component)
            {
                Component = component;
                StartFrame = component.CurrentFrame;
            }

            public AnimationComponent Component;
            public Spritesheet? Sheet;
            public string SheetPath = string.Empty;
            public float Accumulator;
            public int StartFrame;
            public SpriteComponent? TouchedSprite;
            public bool WarnedBadPath;
            public bool WarnedBadFrame;
            public bool WarnedNoCells;
        }

        private readonly Dictionary<AnimationComponent, AnimEntry> _entries = new();
        private ContentManager? _content;

        public override IComponentQuery RequiredComponents { get; set; }

        public AnimationSystem(Func<string, Spritesheet?>? sheetResolver = null)
        {
            RequiredComponents = Query.Has<AnimationComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            SheetResolver = sheetResolver;
        }

        /// <summary>
        /// Resolves a .sprsheet key to a sheet; the default reads through the
        /// ContentManager handed to <see cref="SetContentManager"/>. Hosts and
        /// tests can inject a resolver (e.g. for pre-built sheets).
        /// </summary>
        public Func<string, Spritesheet?>? SheetResolver { get; set; }

        /// <summary>Wired by SystemsManager.Render, like SpriteRenderSystem's ContentManager.</summary>
        public void SetContentManager(ContentManager content)
        {
            _content = content;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (ContextScene?.Context.PlayState != true)
                return;

            Reconcile(gameObjects);

            foreach(var entry in _entries.Values)
            {
                var component = entry.Component;
                if(!component.isEnabled)
                    continue;

                if(!EnsureSheet(entry))
                    continue;

                // Authored Frames win; empty means every cell of the bound sheet
                // in row-major order — the slicer already arranged them.
                var frames = ResolveFrameIndices(component, entry.Sheet!);
                if(frames.Count == 0)
                {
                    LogWarningOnce(
                        entry,
                        entry.Sheet!.Name,
                        ref entry.WarnedNoCells,
                        "[Animation] Sheet '{0}' has no cells; nothing to animate.");
                    continue;
                }

                Advance(entry, Math.Max(0f, deltaTime), frames.Count);
                PushFrame(entry, frames);
            }
        }

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            // SystemsManager.Render always runs; the stop watcher lives here.
            TickWhenNotPlaying();
        }

        /// <summary>
        /// Always-on tick: once the simulation stops, hand the authored look back
        /// and re-seed state so the next play session starts at the authored frame.
        /// </summary>
        public void TickWhenNotPlaying()
        {
            if (ContextScene?.Context.PlayState == true)
                return;

            foreach(var entry in _entries.Values)
            {
                entry.TouchedSprite?.ResetToDefault();
                entry.Component.CurrentFrame = entry.StartFrame;
            }

            _entries.Clear();
        }

        private void Reconcile(HashSet<GameObject> gameObjects)
        {
            var live = new HashSet<AnimationComponent>();
            foreach(var entity in gameObjects)
            {
                var component = entity.GetComponent<AnimationComponent>();
                if(component is null)
                    continue;

                live.Add(component);
                if(!_entries.TryGetValue(component, out var entry))
                {
                    entry = new AnimEntry(component);
                    _entries[component] = entry;
                }
            }

            foreach(var stale in _entries.Keys.Where(key => !live.Contains(key)).ToList())
            {
                _entries[stale].TouchedSprite?.ResetToDefault();
                _entries.Remove(stale);
            }
        }

        private bool EnsureSheet(AnimEntry entry)
        {
            var path = entry.Component.SpriteSheetPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                LogWarningOnce(entry, entry.Component.gameObject?.Name ?? "animation", ref entry.WarnedBadPath, "[Animation] '{0}' has no SpriteSheetPath.");
                return false;
            }

            if (entry.Sheet is not null && entry.SheetPath == path)
                return true;

            // Freshly swapped hosts can run an update tick before the first
            // render pass wires the ContentManager (e.g. editor Stop reload with
            // a stale play flag). Defer silently and retry next frame instead of
            // calling LoadTexture(null), which threw NullReferenceException.
            if (SheetResolver is null && _content is null)
                return false;

            var sheet = SheetResolver?.Invoke(path) ?? LoadFromContent(path);
            if (sheet is null)
            {
                LogWarningOnce(entry, path, ref entry.WarnedBadPath, "[Animation] No .sprsheet loaded for key '{0}'.");
                return false;
            }

            entry.Sheet = sheet;
            entry.SheetPath = path;
            entry.WarnedBadPath = false;
            return true;
        }

        private Spritesheet? LoadFromContent(string path)
        {
            if (_content is null)
                return null;

            // The live scene context is authoritative: the static
            // EngineContext.Current is not synced by every host, so the
            // ContentManager-only fallback would look under the build output.
            var sheet = Spritesheet.TryLoad(_content, path, ContextScene?.Context);
            if (sheet is null)
                return null;

            try
            {
                sheet.LoadTexture(_content);
            }
            catch (Exception exception)
            {
                Utilities.Log.Error($"[Animation] Sheet '{path}' texture failed to load: {exception.Message}");
                return null;
            }

            return sheet;
        }

        /// <summary>
        /// Authored <see cref="AnimationComponent.Frames"/> win when non-empty;
        /// otherwise every cell of the bound sheet plays in row-major order.
        /// </summary>
        private static List<int> ResolveFrameIndices(AnimationComponent component, Spritesheet sheet)
        {
            if (component.Frames.Count > 0)
                return component.Frames;

            var cellCount = Math.Max(0, sheet.Columns) * Math.Max(0, sheet.Rows);
            var frames = new List<int>(cellCount);
            for (var index = 0; index < cellCount; index++)
                frames.Add(index);
            return frames;
        }

        private void Advance(AnimEntry entry, float deltaTime, int frameCount)
        {
            var component = entry.Component;
            var frameDuration = 1f / Math.Max(0.01f, component.Fps);
            entry.Accumulator += deltaTime * Math.Max(0f, component.Speed);

            while (entry.Accumulator >= frameDuration && component.Playing)
            {
                entry.Accumulator -= frameDuration;

                var next = component.CurrentFrame + 1;
                if (next >= frameCount)
                {
                    if (component.Loop)
                    {
                        next = 0;
                    }
                    else
                    {
                        next = frameCount - 1;
                        component.Playing = false;
                    }
                }

                component.CurrentFrame = next;
            }
        }

        private void PushFrame(AnimEntry entry, IReadOnlyList<int> frames)
        {
            var component = entry.Component;
            var sprite = component.gameObject?.GetComponent<SpriteComponent>();
            if (sprite is null)
                return;

            var frameIndex = Math.Clamp(component.CurrentFrame, 0, frames.Count - 1);
            var sliceIndex = frames[frameIndex];
            var sheet = entry.Sheet!;

            Rectangle slice;
            try
            {
                slice = sheet.CellRectangle(sliceIndex);
            }
            catch (ArgumentOutOfRangeException)
            {
                LogWarningOnce(
                    entry,
                    sliceIndex.ToString(),
                    ref entry.WarnedBadFrame,
                    "[Animation] Slice {0} is out of range for sheet '{1}'." + $" (sheet '{sheet.Name}')");
                return;
            }

            entry.TouchedSprite = sprite;
            sprite.OverrideTexture = sheet.Texture;
            sprite.OverrideSourceRectangle = slice;
        }

        private static void LogWarningOnce(AnimEntry entry, string detail, ref bool warned, string format)
        {
            if (warned)
                return;

            warned = true;
            Utilities.Log.Warning(string.Format(format, detail, entry.Sheet?.Name ?? string.Empty));
        }
    }
}
