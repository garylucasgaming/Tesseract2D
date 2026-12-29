using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Doc 35 sec. 3.1: the single shared definition of UI element state, used
    /// by the canvas render pass and the UIInputSystem hit-test alike so they
    /// can never diverge. Two facets fold over the same ancestry walk:
    ///
    /// - <see cref="IsVisible"/>: the element and every UI ancestor up to its
    ///   owning canvas are active. Render draws exactly these elements, so an
    ///   invisible parent hides its children. Disabled elements still render
    ///   (that is what makes a disabled button's dimmed presentation real, and
    ///   it preserves the templates' "presentation-only element, isEnabled =
    ///   false, never steals pointer input" idiom for labels and card art).
    /// - <see cref="IsInteractive"/>: visible AND enabled, own state and every
    ///   UI ancestor's. The hit-test asks this, so a hidden or disabled
    ///   element (or one under a hidden/disabled ancestor) takes no input.
    /// </summary>
    public static class UIElementVisibility
    {
        /// <summary>
        /// True when <paramref name="element"/> is active and every
        /// <see cref="UIElementComponent"/> between it and its owning
        /// <see cref="UICanvasComponent"/> is active too. The canvas's own
        /// state is gated by the caller (UIRenderSystem / UIInputSystem check
        /// canvas.IsActive before walking children), so a walk that starts at
        /// the canvas does not peek at unrelated ancestors above it.
        /// </summary>
        public static bool IsVisible(UIElementComponent? element)
        {
            if(element == null || element.gameObject == null)
                return false;

            if(!element.IsActive)
                return false;

            if(element is UICanvasComponent)
                return true;

            // A closed window hides itself and its whole subtree.
            if(!IsWindowChainOpen(element))
                return false;

            var node = element.gameObject.Parent;
            while(node != null)
            {
                // Reached the owning canvas: the subtree gate above it.
                if(node.HasComponent<UICanvasComponent>())
                    return true;

                var ancestor = node.GetComponent<UIElementComponent>();
                if(ancestor != null && !ancestor.IsActive)
                    return false;

                node = node.Parent;
            }

            return true;
        }

        /// <summary>
        /// <see cref="IsVisible"/> plus the enabled fold: the element and its
        /// UI ancestry must also be enabled. This is the hit-test predicate.
        /// </summary>
        public static bool IsInteractive(UIElementComponent? element)
        {
            if(!IsVisible(element))
                return false;

            if(!element!.isEnabled)
                return false;

            // An authored canvas group with Interactable = false disables
            // interaction for its subtree, matching the element/ancestor
            // isEnabled fold above.
            if(!UICanvasGroupComponent.IsInteractable(element))
                return false;

            var node = element.gameObject!.Parent;
            while(node != null)
            {
                if(node.HasComponent<UICanvasComponent>())
                    return true;

                var ancestor = node.GetComponent<UIElementComponent>();
                if(ancestor != null && !ancestor.isEnabled)
                    return false;

                node = node.Parent;
            }

            return true;
        }

        /// <summary>
        /// True when no <see cref="UIWindowComponent"/> on the element's own
        /// GameObject or UI ancestor chain is closed.
        /// </summary>
        private static bool IsWindowChainOpen(UIElementComponent element)
        {
            var node = element.gameObject;
            while(node != null)
            {
                var window = node.GetComponent<UIWindowComponent>();
                if(window != null && !window.IsOpen)
                    return false;

                if(node.HasComponent<UICanvasComponent>())
                    break;

                node = node.Parent;
            }

            return true;
        }
    }
}
