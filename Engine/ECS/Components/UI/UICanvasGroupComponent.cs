using Engine.Core.ECS;
using Microsoft.Xna.Framework;
using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Unity-flavoured canvas group: folds alpha, interactability and
    /// raycast-blocking over the UI subtree beneath it (including a group
    /// placed on the owning canvas itself). Unauthorized by default: without
    /// this component every lookup returns the neutral values (alpha 1,
    /// interactable, raycasts allowed), so existing scenes are unchanged.
    /// </summary>
    public class UICanvasGroupComponent : GameComponent
    {
        private float _alpha = 1f;

        /// <summary>Opacity multiplier in [0, 1] applied to the subtree's rendered sprites and labels.</summary>
        public float Alpha
        {
            get => _alpha;
            set => _alpha = Math.Clamp(value, 0f, 1f);
        }

        /// <summary>When false, elements in the subtree are not interactive (no pointer, focus or activation).</summary>
        public bool Interactable { get; set; } = true;

        /// <summary>When false, elements in the subtree are skipped by pointer raycasts (keyboard focus is unaffected).</summary>
        public bool BlocksRaycasts { get; set; } = true;

        /// <summary>When true, groups on ancestor GameObjects are ignored by this group and its descendants.</summary>
        public bool IgnoreParentGroups { get; set; } = false;

        /// <summary>Effective opacity for <paramref name="element"/> across its group chain.</summary>
        public static float GetEffectiveAlpha(UIElementComponent? element)
        {
            Resolve(element, out float alpha, out _, out _);
            return alpha;
        }

        /// <summary>True when every group on the element's chain is interactable.</summary>
        public static bool IsInteractable(UIElementComponent? element)
        {
            Resolve(element, out _, out bool interactable, out _);
            return interactable;
        }

        /// <summary>True when no group on the element's chain blocks raycasts.</summary>
        public static bool AllowsRaycasts(UIElementComponent? element)
        {
            Resolve(element, out _, out _, out bool allowsRaycasts);
            return allowsRaycasts;
        }

        /// <summary>Applies an alpha multiplier to a draw color (all channels, matching SpriteBatch's tint/fade contract).</summary>
        public static Color ApplyAlpha(Color color, float alpha)
        {
            float clamped = Math.Clamp(alpha, 0f, 1f);
            if(clamped >= 1f)
                return color;

            color.R = (byte)Math.Clamp((int)MathF.Round(color.R * clamped), 0, 255);
            color.G = (byte)Math.Clamp((int)MathF.Round(color.G * clamped), 0, 255);
            color.B = (byte)Math.Clamp((int)MathF.Round(color.B * clamped), 0, 255);
            color.A = (byte)Math.Clamp((int)MathF.Round(color.A * clamped), 0, 255);
            return color;
        }

        private static void Resolve(UIElementComponent? element, out float alpha, out bool interactable, out bool allowsRaycasts)
        {
            alpha = 1f;
            interactable = true;
            allowsRaycasts = true;

            if(element?.gameObject == null)
                return;

            var node = element.gameObject;
            while(node != null)
            {
                var group = node.GetComponent<UICanvasGroupComponent>();
                if(group != null && group.isEnabled)
                {
                    alpha *= Math.Clamp(group.Alpha, 0f, 1f);
                    interactable &= group.Interactable;
                    allowsRaycasts &= group.BlocksRaycasts;

                    if(group.IgnoreParentGroups)
                        break;
                }

                if(node.HasComponent<UICanvasComponent>())
                    break;

                node = node.Parent;
            }
        }
    }
}
