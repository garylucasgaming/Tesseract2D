using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Transactions;

namespace Engine.Core.ECS.Components.UI
{

    public enum LayoutType
    {
        Stack, Grid, Flow 
    }

    public enum LayoutDirection
    {
        Horizontal, Vertical
    }
    public class LayoutComponent : PanelComponent
    {


        private LayoutType _layoutType = LayoutType.Stack;
        private LayoutDirection _direction = LayoutDirection.Vertical;
        private int _padding = 0;
        private int _minWidth = 0;
        private int _minHeight = 0;
        private int _preferredHeight = 0;
        private int _preferredWidth = 0;

        // doc 35 sec. 3.2: Flow/Grid layout configuration. 0 values are inert
        // (no wrapping / auto-sized cells) so existing Stack layouts are
        // untouched and Grid/Flow start from a predictable default.
        private float _wrapWidth = 0f;
        private float _wrapHeight = 0f;
        private int _columns = 1;
        private float _cellWidth = 0f;
        private float _cellHeight = 0f;

        /// <summary>Flow (Horizontal): wrap onto a new row when the row would pass this width. 0 = no wrap.</summary>
        public float WrapWidth
        {
            get => _wrapWidth;
            set => _wrapWidth = value;
        }

        /// <summary>Flow (Vertical): wrap onto a new column when the column would pass this height. 0 = no wrap.</summary>
        public float WrapHeight
        {
            get => _wrapHeight;
            set => _wrapHeight = value;
        }

        /// <summary>Grid: number of columns. Children fill row-major (col = index % Columns). Minimum 1.</summary>
        public int Columns
        {
            get => _columns;
            set => _columns = value;
        }

        /// <summary>Grid: fixed cell width. 0 = auto (widest child).</summary>
        public float CellWidth
        {
            get => _cellWidth;
            set => _cellWidth = value;
        }

        /// <summary>Grid: fixed cell height. 0 = auto (tallest child).</summary>
        public float CellHeight
        {
            get => _cellHeight;
            set => _cellHeight = value;
        }

        public LayoutType Layout
        {
            get => _layoutType;
            set => _layoutType = value;
        }

        public LayoutDirection Direction
        {
            get => _direction;
            set => _direction = value;
        }
        public int Padding
        {
            get => _padding;
            set => _padding = value;
        }
        public int MinWidth
        {
            get => _minWidth;
            set => _minWidth = value;
        }
        public int MinHeight
        {
            get => _minHeight;
            set => _minHeight = value;
        }
        public int PreferredHeight
        {
            get => _preferredHeight;
            set => _preferredHeight = value;
        }
        public int PreferredWidth
        {
            get => _preferredWidth;
            set => _preferredWidth = value;
        }


        public override void OnEnabled()
        {
            base.OnEnabled();
            // Additional initialization if needed
        }
    }
}
