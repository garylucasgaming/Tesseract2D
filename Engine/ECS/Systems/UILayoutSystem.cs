using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    public class UILayoutSystem : GameSystem
    {
        /// <summary>Layout-time view of one child element.</summary>
        private sealed class ChildItem
        {
            public GameObject Go = null!;
            public TransformComponent Transform = null!;
            public LayoutElementComponent? Element;
            public bool WidthAuthored;
            public bool HeightAuthored;
            public float MinWidth;
            public float MinHeight;
            public float Width;
            public float Height;
            public float FlexibleWidth;
            public float FlexibleHeight;
        }

        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }

        public UILayoutSystem()
        {
            // ContentSizeFitter can live on an element without a LayoutComponent,
            // so the system processes either component.
            RequiredComponents = Query.Has<LayoutComponent>().Or<ContentSizeFitterComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            foreach(var go in gameObjects)
            {
                if(go == null)
                    continue;

                // Fitters run before the layout group on the same object so a
                // group that consumes this element's fitted size sees the new
                // size in the same update.
                if(go.GetComponent<ContentSizeFitterComponent>() != null)
                    ApplyContentSizeFitter(go);

                var layoutComp = go.GetComponent<LayoutComponent>();
                if(layoutComp == null)
                    continue;

                switch(layoutComp.Layout)
                {
                    case LayoutType.Stack:
                        ApplyStackLayout(go);
                        break;
                    case LayoutType.Flow:
                        ApplyFlowLayout(go);
                        break;
                    case LayoutType.Grid:
                        ApplyGridLayout(go);
                        break;
                }
            }
        }

        // ====================================================
        // LayoutElement helpers
        // ====================================================

        private static bool IsAxisAuthored(LayoutElementComponent? element, bool horizontal)
        {
            if(element == null)
                return false;

            return horizontal
                ? (element.MinWidth >= 0f || element.PreferredWidth >= 0f || element.FlexibleWidth > 0f)
                : (element.MinHeight >= 0f || element.PreferredHeight >= 0f || element.FlexibleHeight > 0f);
        }

        private static float ResolveBaseAxisSize(TransformComponent transform, LayoutElementComponent? element, bool horizontal)
        {
            float current = horizontal
                ? transform.SizeX * transform.ScaleX
                : transform.SizeY * transform.ScaleY;

            if(element == null)
                return current;

            float preferred = horizontal ? element.PreferredWidth : element.PreferredHeight;
            float min = horizontal ? element.MinWidth : element.MinHeight;

            float size = preferred >= 0f ? preferred : current;
            if(min >= 0f)
                size = MathF.Max(size, min);
            return MathF.Max(0f, size);
        }

        private static void SetEffectiveSize(TransformComponent transform, bool horizontal, float effectiveSize)
        {
            float scale = horizontal ? transform.ScaleX : transform.ScaleY;
            if(MathF.Abs(scale) < 0.0001f)
                return;

            float local = MathF.Max(0f, effectiveSize / MathF.Abs(scale));
            if(horizontal)
                transform.SizeX = local;
            else
                transform.SizeY = local;
        }

        private static List<ChildItem> CollectChildren(GameObject panel)
        {
            var items = new List<ChildItem>();
            foreach(var child in panel.Children)
            {
                if(child == null)
                    continue;

                var transform = child.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                var element = child.GetComponent<LayoutElementComponent>();
                if(element != null && element.IgnoreLayout)
                    continue;

                var item = new ChildItem
                {
                    Go = child,
                    Transform = transform,
                    Element = element,
                    WidthAuthored = IsAxisAuthored(element, true),
                    HeightAuthored = IsAxisAuthored(element, false),
                    MinWidth = element != null && element.MinWidth >= 0f ? element.MinWidth : 0f,
                    MinHeight = element != null && element.MinHeight >= 0f ? element.MinHeight : 0f,
                    FlexibleWidth = element != null ? MathF.Max(0f, element.FlexibleWidth) : 0f,
                    FlexibleHeight = element != null ? MathF.Max(0f, element.FlexibleHeight) : 0f
                };
                item.Width = ResolveBaseAxisSize(transform, element, true);
                item.Height = ResolveBaseAxisSize(transform, element, false);
                items.Add(item);
            }
            return items;
        }

        // Convenience aliases matching the private field naming above.
        private static float FlexWidthOf(ChildItem item) => item.FlexibleWidth;
        private static float FlexHeightOf(ChildItem item) => item.FlexibleHeight;

        private static void ApplyItemSizes(ChildItem item)
        {
            if(item.WidthAuthored)
                SetEffectiveSize(item.Transform, true, item.Width);
            if(item.HeightAuthored)
                SetEffectiveSize(item.Transform, false, item.Height);
        }

        private static Vector2 GetPanelEffectiveSize(GameObject panel, LayoutComponent layout)
        {
            var transform = panel.GetComponent<TransformComponent>();
            float width = transform != null ? transform.SizeX * transform.ScaleX : 0f;
            float height = transform != null ? transform.SizeY * transform.ScaleY : 0f;

            if(layout.PreferredWidth > 0f)
                width = layout.PreferredWidth;
            if(layout.PreferredHeight > 0f)
                height = layout.PreferredHeight;

            if(layout.MinWidth > 0f)
                width = MathF.Max(width, layout.MinWidth);
            if(layout.MinHeight > 0f)
                height = MathF.Max(height, layout.MinHeight);

            return new Vector2(MathF.Max(0f, width), MathF.Max(0f, height));
        }

        private static void DistributeFlexible(List<ChildItem> items, bool horizontal, float availableMain, float totalGaps)
        {
            if(items.Count == 0)
                return;

            float totalBase = 0f;
            float totalFlex = 0f;
            foreach(var item in items)
            {
                totalBase += horizontal ? item.Width : item.Height;
                totalFlex += horizontal ? FlexWidthOf(item) : FlexHeightOf(item);
            }

            if(totalFlex <= 0f || availableMain <= 0f)
                return;

            float leftover = availableMain - (totalBase + totalGaps);
            if(leftover <= 0f)
                return;

            foreach(var item in items)
            {
                float flex = horizontal ? FlexWidthOf(item) : FlexHeightOf(item);
                if(flex <= 0f)
                    continue;

                float share = leftover * (flex / totalFlex);
                if(horizontal)
                {
                    item.Width += share;
                    item.WidthAuthored = true;
                }
                else
                {
                    item.Height += share;
                    item.HeightAuthored = true;
                }
            }
        }

        // ====================================================
        // Stack
        // ====================================================

        public void ApplyStackLayout(GameObject go)
        {
            var layoutComp = go.GetComponent<LayoutComponent>();
            if(layoutComp == null)
                return;

            var items = CollectChildren(go);
            float gap = layoutComp.Padding;
            bool isVertical = layoutComp.Direction == LayoutDirection.Vertical;

            var panelSize = GetPanelEffectiveSize(go, layoutComp);

            // Flexible children share the panel's leftover main-axis space.
            // Padding matches the legacy Stack pass: one outer inset before the
            // first child, one gap after every child (including the last).
            float panelMain = isVertical ? panelSize.Y : panelSize.X;
            float totalGaps = gap * (items.Count + 1);
            float availableMain = MathF.Max(0f, panelMain - totalGaps);

            if(isVertical)
                DistributeFlexible(items, false, availableMain, 0f);
            else
                DistributeFlexible(items, true, availableMain, 0f);

            foreach(var item in items)
                ApplyItemSizes(item);

            float currentOffset = gap;
            foreach(var item in items)
            {
                if(isVertical)
                {
                    item.Transform.LocalPosition = new Vector2(gap, currentOffset);
                    currentOffset += item.Height + gap;
                }
                else
                {
                    item.Transform.LocalPosition = new Vector2(currentOffset, gap);
                    currentOffset += item.Width + gap;
                }
            }
        }

        // ====================================================
        // Flow
        // ====================================================

        public void ApplyFlowLayout(GameObject go)
        {
            // doc 35 sec. 3.2: Flow places children along the layout direction
            // (same LocalPosition convention as Stack: top-left, Padding as
            // the gap), wrapping to a new line when the line would pass
            // WrapWidth (Horizontal) / WrapHeight (Vertical). 0 = no wrap.
            var layoutComp = go.GetComponent<LayoutComponent>();
            if(layoutComp == null)
                return;

            var items = CollectChildren(go);
            bool isHorizontal = layoutComp.Direction == LayoutDirection.Horizontal;
            float gap = layoutComp.Padding;
            float wrapLimit = isHorizontal ? layoutComp.WrapWidth : layoutComp.WrapHeight;
            var panelSize = GetPanelEffectiveSize(go, layoutComp);

            // Group children into lines using their base (preferred/min or
            // current) sizes.
            var lines = new List<List<ChildItem>>();
            var currentLine = new List<ChildItem>();
            float lineContent = 0f;
            foreach(var item in items)
            {
                float mainSize = isHorizontal ? item.Width : item.Height;
                if(wrapLimit > 0f && currentLine.Count > 0 && lineContent + gap + mainSize > wrapLimit)
                {
                    lines.Add(currentLine);
                    currentLine = new List<ChildItem>();
                    lineContent = 0f;
                }

                if(currentLine.Count > 0)
                    lineContent += gap;
                lineContent += mainSize;
                currentLine.Add(item);
            }
            if(currentLine.Count > 0)
                lines.Add(currentLine);

            // Flexible children share each line's leftover main-axis space.
            float availableMain = wrapLimit > 0f
                ? wrapLimit
                : MathF.Max(0f, (isHorizontal ? panelSize.X : panelSize.Y) - gap * 2f);

            foreach(var line in lines)
            {
                float lineGaps = line.Count > 1 ? gap * (line.Count - 1) : 0f;
                DistributeFlexible(line, isHorizontal, availableMain, lineGaps);
            }

            foreach(var item in items)
                ApplyItemSizes(item);

            float mainCursor = gap;
            float lineStart = gap;
            foreach(var line in lines)
            {
                float lineCrossSize = 0f;
                foreach(var item in line)
                {
                    float mainSize = isHorizontal ? item.Width : item.Height;
                    float crossSize = isHorizontal ? item.Height : item.Width;

                    item.Transform.LocalPosition = isHorizontal
                        ? new Vector2(mainCursor, lineStart)
                        : new Vector2(lineStart, mainCursor);

                    mainCursor += mainSize + gap;
                    lineCrossSize = MathF.Max(lineCrossSize, crossSize);
                }

                mainCursor = gap;
                lineStart += lineCrossSize + gap;
            }
        }

        // ====================================================
        // Grid
        // ====================================================

        public void ApplyGridLayout(GameObject go)
        {
            // doc 35 sec. 3.2: Grid places children row-major at
            // Columns-per-row positions. CellWidth/CellHeight 0 = auto-sized
            // from the largest child (measured in a first pass), Padding is
            // both the outer margin and the cell gap.
            var layoutComp = go.GetComponent<LayoutComponent>();
            if(layoutComp == null)
                return;

            var items = CollectChildren(go);
            int columns = Math.Max(1, layoutComp.Columns);
            float gap = layoutComp.Padding;
            float cellW = layoutComp.CellWidth;
            float cellH = layoutComp.CellHeight;

            bool autoWidth = cellW <= 0f;
            bool autoHeight = cellH <= 0f;
            if(autoWidth || autoHeight)
            {
                foreach(var item in items)
                {
                    if(autoWidth)
                        cellW = MathF.Max(cellW, item.Width);
                    if(autoHeight)
                        cellH = MathF.Max(cellH, item.Height);
                }
            }

            // Honor child LayoutElement values: preferred/min were already
            // applied to the item sizes; flexible fills the grid cell on that
            // axis.
            foreach(var item in items)
            {
                if(item.Element == null)
                    continue;

                if(item.Element.FlexibleWidth > 0f)
                {
                    item.Width = MathF.Max(cellW, item.MinWidth);
                    item.WidthAuthored = true;
                }
                if(item.Element.FlexibleHeight > 0f)
                {
                    item.Height = MathF.Max(cellH, item.MinHeight);
                    item.HeightAuthored = true;
                }
                ApplyItemSizes(item);
            }

            int index = 0;
            foreach(var item in items)
            {
                int column = index % columns;
                int row = index / columns;

                item.Transform.LocalPosition = new Vector2(
                    gap + column * (cellW + gap),
                    gap + row * (cellH + gap));

                index++;
            }
        }

        // ====================================================
        // ContentSizeFitter
        // ====================================================

        private static UICanvasComponent? FindOwningCanvas(LabelComponent label)
        {
            var ancestor = label.gameObject?.Parent;
            while(ancestor != null)
            {
                var canvas = ancestor.GetComponent<UICanvasComponent>();
                if(canvas != null)
                    return canvas;
                ancestor = ancestor.Parent;
            }
            return null;
        }

        /// <summary>
        /// Measures a label's text in authored local units using its loaded
        /// SpriteFont. Returns false when no font is loaded (or the label is
        /// null) so callers can fall back to LayoutElement/Transform sizes.
        /// </summary>
        public static bool TryMeasureLabelPreferredSize(LabelComponent? label, TransformComponent? transform, out Vector2 preferredLocalSize)
        {
            preferredLocalSize = Vector2.Zero;
            if(label == null)
                return false;

            var font = label.Font;
            if(font == null)
                return false;

            string text = label.Text ?? string.Empty;
            if(string.IsNullOrEmpty(text))
                return true;

            var canvas = FindOwningCanvas(label);
            float textScale = UICanvasLayoutMath.ComputeTextScale(
                label.TextSize,
                canvas != null ? canvas.TextScaleBase : 48f,
                canvas != null && canvas.TextScaleRelativeToFont,
                font.LineSpacing);

            string sanitized = UILabelTextLayout.Sanitize(font, text, out _);

            if(label.WrapText)
            {
                float localWrapWidth = label.MaxWidth > 0f
                    ? label.MaxWidth
                    : (transform != null ? transform.SizeX : 0f);
                float maxWidthFontUnits = textScale > 0f ? localWrapWidth / textScale : 0f;
                if(maxWidthFontUnits > 0f)
                {
                    var lines = UILabelTextLayout.Wrap(font, sanitized, maxWidthFontUnits);
                    float maxLineWidth = 0f;
                    foreach(var line in lines)
                        maxLineWidth = MathF.Max(maxLineWidth, font.MeasureString(line).X);

                    float widthLocal = MathF.Min(maxLineWidth, maxWidthFontUnits) * textScale;
                    float heightLocal = lines.Length * MathF.Max(1f, font.LineSpacing) * textScale;
                    preferredLocalSize = new Vector2(widthLocal, heightLocal);
                    return true;
                }
            }

            Vector2 measured = font.MeasureString(sanitized);
            preferredLocalSize = measured * textScale;
            return true;
        }

        private static bool TryResolveFittedAxis(ContentSizeFitterMode mode, float preferred, float min, out float fitted)
        {
            fitted = 0f;
            switch(mode)
            {
                case ContentSizeFitterMode.MinSize:
                    if(min >= 0f)
                    {
                        fitted = MathF.Max(0f, min);
                        return true;
                    }
                    if(preferred >= 0f)
                    {
                        fitted = MathF.Max(0f, preferred);
                        return true;
                    }
                    return false;

                case ContentSizeFitterMode.PreferredSize:
                    if(preferred >= 0f)
                    {
                        fitted = preferred;
                        if(min >= 0f)
                            fitted = MathF.Max(fitted, min);
                        fitted = MathF.Max(0f, fitted);
                        return true;
                    }
                    if(min >= 0f)
                    {
                        fitted = MathF.Max(0f, min);
                        return true;
                    }
                    return false;

                default:
                    return false;
            }
        }

        public void ApplyContentSizeFitter(GameObject go)
        {
            var fitter = go.GetComponent<ContentSizeFitterComponent>();
            if(fitter == null)
                return;

            var transform = go.GetComponent<TransformComponent>();
            if(transform == null)
                return;

            if(fitter.HorizontalFit == ContentSizeFitterMode.Unconstrained &&
               fitter.VerticalFit == ContentSizeFitterMode.Unconstrained)
                return;

            var element = go.GetComponent<LayoutElementComponent>();
            var label = go.GetComponent<LabelComponent>();

            float preferredWidth = element != null ? element.PreferredWidth : LayoutElementComponent.Unset;
            float preferredHeight = element != null ? element.PreferredHeight : LayoutElementComponent.Unset;
            float minWidth = element != null ? element.MinWidth : LayoutElementComponent.Unset;
            float minHeight = element != null ? element.MinHeight : LayoutElementComponent.Unset;

            if(label != null && TryMeasureLabelPreferredSize(label, transform, out var labelPreferredLocal))
            {
                // Convert measured local units to effective layout units
                // (Transform.Size * Scale) so they share LayoutElement's units.
                if(preferredWidth < 0f)
                    preferredWidth = labelPreferredLocal.X * transform.ScaleX;
                if(preferredHeight < 0f)
                    preferredHeight = labelPreferredLocal.Y * transform.ScaleY;
            }

            if(fitter.HorizontalFit != ContentSizeFitterMode.Unconstrained)
            {
                float current = transform.SizeX * transform.ScaleX;
                if(TryResolveFittedAxis(fitter.HorizontalFit, preferredWidth, minWidth, out float fitted) &&
                   fitted != current)
                    SetEffectiveSize(transform, true, fitted);
            }

            if(fitter.VerticalFit != ContentSizeFitterMode.Unconstrained)
            {
                float current = transform.SizeY * transform.ScaleY;
                if(TryResolveFittedAxis(fitter.VerticalFit, preferredHeight, minHeight, out float fitted) &&
                   fitted != current)
                    SetEffectiveSize(transform, false, fitted);
            }
        }
    }
}
