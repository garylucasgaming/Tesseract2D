using Engine.Core.ECS;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>The four directional navigation axes (doc 35 sec. 3.4).</summary>
    public enum UIFocusDirection
    {
        Up,
        Down,
        Left,
        Right
    }

    /// <summary>
    /// One focusable element with this frame's screen rect (computed through
    /// the shared <see cref="UICanvasLayoutMath"/> the render and hit-test
    /// passes use, so navigation can never disagree with what is on screen).
    /// </summary>
    public struct UIFocusCandidate
    {
        public UIElementComponent? Element;
        public Vector2 TopLeft;
        public Vector2 Size;
    }

    /// <summary>Elements that expose an opt-out focus flag (doc 35 sec. 3.4).</summary>
    public interface IUIFocusable
    {
        /// <summary>True by default; authoring false removes the element from focus navigation.</summary>
        bool IsFocusable { get; set; }
    }

    /// <summary>
    /// Focused elements that do something on Submit (the same events a click
    /// fires). Buttons press/release, toggles flip; sliders and plain elements
    /// are not activatable.
    /// </summary>
    public interface IUIFocusActivatable
    {
        void ActivateByFocus();
    }

    /// <summary>
    /// The action-map action names the UI focus system reads (doc 35
    /// sec. 3.4). If the scene's <c>InputActionMap</c> authors an action with
    /// one of these names, it fully owns that UI input (no fallback is used);
    /// otherwise the built-in keyboard/gamepad fallback applies. Templates'
    /// existing <c>Cancel</c> actions are adopted as-is.
    /// </summary>
    public static class UIInputActions
    {
        public const string Submit = "Submit";
        public const string Cancel = "Cancel";
        public const string NavigateUp = "NavigateUp";
        public const string NavigateDown = "NavigateDown";
        public const string NavigateLeft = "NavigateLeft";
        public const string NavigateRight = "NavigateRight";
    }

    /// <summary>
    /// Pure focus-selection math (doc 35 sec. 3.4): directional movement
    /// between rects and Tab-style ordered cycling over
    /// <see cref="UICanvasComponent.ChildElements"/> draw order. Only visible
    /// + interactive elements ever become candidates (the caller filters with
    /// <see cref="UIElementVisibility.IsInteractive"/>), so hidden and
    /// disabled elements are skipped by construction.
    /// </summary>
    public static class UIFocusNavigation
    {
        /// <summary>How strongly a perpendicular misalignment penalizes a directional candidate.</summary>
        private const float SecondaryWeight = 4f;

        /// <summary>
        /// True when <paramref name="element"/> participates in focus
        /// navigation: buttons, sliders and toggles via their own
        /// <see cref="IUIFocusable.IsFocusable"/> flag, any other UI element
        /// only through an attached <see cref="UIFocusTargetComponent"/>.
        /// </summary>
        public static bool IsFocusable(UIElementComponent element, GameObject? go)
        {
            if(element is ButtonComponent button)
                return button.IsFocusable;

            if(element is UISliderComponent slider)
                return slider.IsFocusable;

            if(element is UIToggleComponent toggle)
                return toggle.IsFocusable;

            if(go != null)
            {
                var target = go.GetComponent<UIFocusTargetComponent>();
                if(target != null && target.isEnabled && target.IsFocusable)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Index of <paramref name="focused"/> in <paramref name="candidates"/>,
        /// or -1 when nothing is focused (or the focused element is not a
        /// candidate this frame).
        /// </summary>
        public static int IndexOf(IReadOnlyList<UIFocusCandidate> candidates, UIElementComponent? focused)
        {
            for(var index = 0; index < candidates.Count; index++)
            {
                if(ReferenceEquals(candidates[index].Element, focused))
                    return index;
            }

            return -1;
        }

        /// <summary>
        /// Nearest candidate in <paramref name="direction"/> from
        /// <paramref name="currentIndex"/>, scoring center-to-center primary
        /// distance plus the perpendicular rect gap (0 when the rects
        /// overlap on that axis). Ties keep the lower index (draw order).
        /// Returns null when nothing lies in the direction (no wrap).
        /// </summary>
        public static int? PickDirectional(UIFocusDirection direction,
            IReadOnlyList<UIFocusCandidate> candidates, int currentIndex)
        {
            if(candidates.Count == 0 || currentIndex < 0 || currentIndex >= candidates.Count)
                return null;

            var source = candidates[currentIndex];
            Vector2 sourceCenter = source.TopLeft + source.Size * 0.5f;

            float dirX = direction == UIFocusDirection.Left ? -1f : direction == UIFocusDirection.Right ? 1f : 0f;
            float dirY = direction == UIFocusDirection.Up ? -1f : direction == UIFocusDirection.Down ? 1f : 0f;

            int? best = null;
            float bestScore = float.MaxValue;

            for(var index = 0; index < candidates.Count; index++)
            {
                if(index == currentIndex)
                    continue;

                var candidate = candidates[index];
                Vector2 candidateCenter = candidate.TopLeft + candidate.Size * 0.5f;
                Vector2 delta = candidateCenter - sourceCenter;

                float primary = delta.X * dirX + delta.Y * dirY;
                if(primary <= 0f)
                    continue;

                float gap;
                if(dirY != 0f)
                {
                    float gapLeft = MathF.Max(source.TopLeft.X, candidate.TopLeft.X);
                    float gapRight = MathF.Min(source.TopLeft.X + source.Size.X, candidate.TopLeft.X + candidate.Size.X);
                    gap = MathF.Max(0f, gapLeft - gapRight);
                }
                else
                {
                    float gapTop = MathF.Max(source.TopLeft.Y, candidate.TopLeft.Y);
                    float gapBottom = MathF.Min(source.TopLeft.Y + source.Size.Y, candidate.TopLeft.Y + candidate.Size.Y);
                    gap = MathF.Max(0f, gapTop - gapBottom);
                }

                float score = primary + gap * SecondaryWeight;
                if(score < bestScore)
                {
                    bestScore = score;
                    best = index;
                }
            }

            return best;
        }

        /// <summary>
        /// Tab-style cycling over the candidate list in draw order, wrapping
        /// at both ends. Nothing focused: forward enters at the first
        /// candidate, backward at the last.
        /// </summary>
        public static int PickOrdered(IReadOnlyList<UIFocusCandidate> candidates,
            int currentIndex, bool forward)
        {
            if(candidates.Count == 0)
                return -1;

            if(currentIndex < 0)
                return forward ? 0 : candidates.Count - 1;

            if(forward)
                return (currentIndex + 1) % candidates.Count;

            return (currentIndex - 1 + candidates.Count) % candidates.Count;
        }
    }
}
