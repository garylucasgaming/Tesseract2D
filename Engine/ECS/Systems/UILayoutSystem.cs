using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Systems
{
    public class UILayoutSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }

        public UILayoutSystem()
        {
            RequiredComponents = Query.Has<LayoutComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            foreach(var go in gameObjects)
            {
                var transform = go.GetComponent<TransformComponent>();

                switch(go.GetComponent<LayoutComponent>().Layout)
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



        public void ApplyStackLayout(GameObject go)
        {
            var layoutComp = go.GetComponent<LayoutComponent>();
            if(layoutComp == null)
                return;

            float currentOffset = layoutComp.Padding;
            bool isVertical = layoutComp.Direction == LayoutDirection.Vertical;

            foreach(var child in go.Children)
            {
                var childTransform = child.GetComponent<TransformComponent>();
                if(childTransform == null)
                    continue;

                if(isVertical)
                {
                    childTransform.LocalPosition = new Vector2(layoutComp.Padding, currentOffset);
                    currentOffset += (childTransform.SizeY * childTransform.ScaleY) + layoutComp.Padding;
                }
                else
                {
                    childTransform.LocalPosition = new Vector2(currentOffset, layoutComp.Padding);
                    currentOffset += (childTransform.SizeX * childTransform.ScaleX) + layoutComp.Padding;
                }
            }
        }

        public void ApplyFlowLayout(GameObject go)
        {
            // doc 35 sec. 3.2: Flow places children along the layout direction
            // (same LocalPosition convention as Stack: top-left, Padding as
            // the gap), wrapping to a new line when the line would pass
            // WrapWidth (Horizontal) / WrapHeight (Vertical). 0 = no wrap.
            var layoutComp = go.GetComponent<LayoutComponent>();
            if(layoutComp == null)
                return;

            bool isHorizontal = layoutComp.Direction == LayoutDirection.Horizontal;
            float gap = layoutComp.Padding;
            float wrapLimit = isHorizontal ? layoutComp.WrapWidth : layoutComp.WrapHeight;

            float mainCursor = gap;   // position along the layout direction
            float lineStart = gap;    // cross-axis start of the current line
            float lineCrossSize = 0f; // largest child on the current line (cross axis)
            bool lineHasContent = false;

            foreach(var child in go.Children)
            {
                var childTransform = child.GetComponent<TransformComponent>();
                if(childTransform == null)
                    continue;

                float mainSize = isHorizontal
                    ? childTransform.SizeX * childTransform.ScaleX
                    : childTransform.SizeY * childTransform.ScaleY;
                float crossSize = isHorizontal
                    ? childTransform.SizeY * childTransform.ScaleY
                    : childTransform.SizeX * childTransform.ScaleX;

                // Wrap once a line already holds content and adding this
                // child would pass the wrap limit (content length so far is
                // mainCursor - gap; the trailing gap is not counted).
                if(wrapLimit > 0f && lineHasContent && (mainCursor - gap) + mainSize > wrapLimit)
                {
                    mainCursor = gap;
                    lineStart += lineCrossSize + gap;
                    lineCrossSize = 0f;
                    lineHasContent = false;
                }

                childTransform.LocalPosition = isHorizontal
                    ? new Vector2(mainCursor, lineStart)
                    : new Vector2(lineStart, mainCursor);

                mainCursor += mainSize + gap;
                lineCrossSize = MathF.Max(lineCrossSize, crossSize);
                lineHasContent = true;
            }
        }


        public void ApplyGridLayout(GameObject go)
        {
            // doc 35 sec. 3.2: Grid places children row-major at
            // Columns-per-row positions. CellWidth/CellHeight 0 = auto-sized
            // from the largest child (measured in a first pass), Padding is
            // both the outer margin and the cell gap.
            var layoutComp = go.GetComponent<LayoutComponent>();
            if(layoutComp == null)
                return;

            int columns = Math.Max(1, layoutComp.Columns);
            float gap = layoutComp.Padding;
            float cellW = layoutComp.CellWidth;
            float cellH = layoutComp.CellHeight;

            bool autoWidth = cellW <= 0f;
            bool autoHeight = cellH <= 0f;
            if(autoWidth || autoHeight)
            {
                foreach(var child in go.Children)
                {
                    var childTransform = child.GetComponent<TransformComponent>();
                    if(childTransform == null)
                        continue;

                    if(autoWidth)
                        cellW = MathF.Max(cellW, childTransform.SizeX * childTransform.ScaleX);
                    if(autoHeight)
                        cellH = MathF.Max(cellH, childTransform.SizeY * childTransform.ScaleY);
                }
            }

            int index = 0;
            foreach(var child in go.Children)
            {
                var childTransform = child.GetComponent<TransformComponent>();
                if(childTransform == null)
                    continue;

                int column = index % columns;
                int row = index / columns;

                childTransform.LocalPosition = new Vector2(
                    gap + column * (cellW + gap),
                    gap + row * (cellH + gap));

                index++;
            }
        }

    }
}
