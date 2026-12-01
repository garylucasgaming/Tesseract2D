using Editor.Backend.Viewport;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Computes WinForms-style gizmo drags and emits final absolute transform values.
/// It does not mutate engine components directly.
/// </summary>
public sealed class ViewportGizmoController
{
    private enum Axis
    {
        None,
        Center,
        TranslateX,
        TranslateY,
        ScaleX,
        ScaleY,
        ScaleCorner,
        SizeWidth,
        SizeHeight,
        SizeCorner,
    }

    private bool _isDragging;
    private bool _previousLeftDown;
    private Axis _activeAxis = Axis.None;
    private string _mode = ViewportToolModes.Translate;
    private string? _entityId;
    private Vector2 _initialEntityPos;
    private Vector2 _initialEntityScale;
    private Vector2 _initialEntitySize;
    private Vector2 _dragStartWorld;

    public bool IsDragging => _isDragging;
    public bool ShouldSuppressEditorInput => _isDragging;

    public void Clear()
    {
        _isDragging = false;
        _previousLeftDown = false;
        _activeAxis = Axis.None;
        _entityId = null;
    }

    public ViewportGizmoEditRequest? Update(ViewportGizmoInputSnapshot input, string entityId)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Camera);
        ArgumentNullException.ThrowIfNull(input.Target);

        var previousLeftDown = _previousLeftDown || input.PreviousLeftDown;
        _previousLeftDown = input.LeftDown;

        if (!input.Enabled || string.IsNullOrWhiteSpace(entityId))
        {
            Clear();
            return null;
        }

        if (!string.Equals(_mode, input.Mode, StringComparison.Ordinal))
        {
            var heldAcrossModeChange = input.LeftDown && previousLeftDown;
            _mode = input.Mode;
            Clear();
            // Do not hit-test until released and pressed again when held across mode change.
            if (heldAcrossModeChange)
                return null;
        }

        if (_isDragging && !string.Equals(_entityId, entityId, StringComparison.Ordinal))
        {
            Clear();
            return null;
        }

        var worldMouse = input.Camera.ScreenToWorld(input.Mouse, input.Viewport);

        if (_isDragging)
        {
            if (!input.LeftDown)
            {
                Clear();
                return null;
            }

            return BuildRequest(input.Target, worldMouse, entityId);
        }

        var risingEdge = input.LeftDown && !previousLeftDown;
        if (!risingEdge)
            return null;

        var axis = HitTest(input, worldMouse);
        if (axis == Axis.None)
            return null;

        _isDragging = true;
        _activeAxis = axis;
        _mode = input.Mode;
        _entityId = entityId;
        _initialEntityPos = new Vector2(input.Target.X, input.Target.Y);
        _initialEntityScale = new Vector2(input.Target.ScaleX, input.Target.ScaleY);
        _initialEntitySize = new Vector2(input.Target.Width, input.Target.Height);
        _dragStartWorld = worldMouse;
        return BuildRequest(input.Target, worldMouse, entityId);
    }

    private ViewportGizmoEditRequest? BuildRequest(ViewportGizmoTarget target, Vector2 worldMouse, string entityId)
    {
        var delta = worldMouse - _dragStartWorld;
        var initial = new ViewportGizmoTarget(_initialEntityPos.X, _initialEntityPos.Y, _initialEntitySize.X, _initialEntitySize.Y, _initialEntityScale.X, _initialEntityScale.Y);
        return BuildRequest(_activeAxis, initial, delta, entityId);
    }

    private static ViewportGizmoEditRequest? BuildRequest(Axis axis, ViewportGizmoTarget initial, Vector2 worldDelta, string entityId)
    {
        switch (axis)
        {
            case Axis.Center:
            case Axis.TranslateX:
            case Axis.TranslateY:
            {
                var x = initial.X;
                var y = initial.Y;
                if (axis is Axis.Center or Axis.TranslateX)
                    x = initial.X + worldDelta.X;
                if (axis is Axis.Center or Axis.TranslateY)
                    y = initial.Y + worldDelta.Y;
                return new ViewportGizmoEditRequest("transform.translate", entityId, x, y);
            }
            case Axis.ScaleX:
            {
                var x = Math.Max(1f, (float)Math.Round(initial.ScaleX + (worldDelta.X / 10f)));
                return new ViewportGizmoEditRequest("transform.scale", entityId, x, initial.ScaleY);
            }
            case Axis.ScaleY:
            {
                var y = Math.Max(1f, (float)Math.Round(initial.ScaleY + (worldDelta.Y / 10f)));
                return new ViewportGizmoEditRequest("transform.scale", entityId, initial.ScaleX, y);
            }
            case Axis.ScaleCorner:
            {
                var scaleDelta = (worldDelta.X + worldDelta.Y) / 20f;
                var x = Math.Max(1f, (float)Math.Round(initial.ScaleX + scaleDelta));
                var y = Math.Max(1f, (float)Math.Round(initial.ScaleY + scaleDelta));
                return new ViewportGizmoEditRequest("transform.scale", entityId, x, y);
            }
            case Axis.SizeWidth:
            {
                var sx = Math.Max(initial.ScaleX, 0.0001f);
                var x = (float)Math.Round(initial.Width + (worldDelta.X / sx));
                return new ViewportGizmoEditRequest("transform.size", entityId, x, initial.Height);
            }
            case Axis.SizeHeight:
            {
                var sy = Math.Max(initial.ScaleY, 0.0001f);
                var y = (float)Math.Round(initial.Height + (worldDelta.Y / sy));
                return new ViewportGizmoEditRequest("transform.size", entityId, initial.Width, y);
            }
            case Axis.SizeCorner:
            {
                var sx = Math.Max(initial.ScaleX, 0.0001f);
                var sy = Math.Max(initial.ScaleY, 0.0001f);
                var x = (float)Math.Round(initial.Width + (worldDelta.X / sx));
                var y = (float)Math.Round(initial.Height + (worldDelta.Y / sy));
                return new ViewportGizmoEditRequest("transform.size", entityId, x, y);
            }
            default:
                return null;
        }
    }

    private static Axis HitTest(ViewportGizmoInputSnapshot input, Vector2 worldMouse)
    {
        var h = ViewportGizmoLayout.GetHandles(input.Target, input.Mode);

        if (string.Equals(input.Mode, ViewportToolModes.Translate, StringComparison.Ordinal))
        {
            if (Vector2.Distance(worldMouse, h.Center) <= ViewportGizmoLayout.ClickTolerance) return Axis.Center;
            if (IsNearLine(worldMouse, h.BaseCorner, h.TranslateXEnd, ViewportGizmoLayout.ClickTolerance)) return Axis.TranslateX;
            if (IsNearLine(worldMouse, h.BaseCorner, h.TranslateYEnd, ViewportGizmoLayout.ClickTolerance)) return Axis.TranslateY;
            return Axis.None;
        }

        if (string.Equals(input.Mode, ViewportToolModes.Scale, StringComparison.Ordinal))
        {
            if (Vector2.Distance(worldMouse, h.ScaleXEnd) <= ViewportGizmoLayout.ClickTolerance) return Axis.ScaleX;
            if (Vector2.Distance(worldMouse, h.ScaleYEnd) <= ViewportGizmoLayout.ClickTolerance) return Axis.ScaleY;
            if (Vector2.Distance(worldMouse, h.ScaleCorner) <= ViewportGizmoLayout.ClickTolerance) return Axis.ScaleCorner;
            return Axis.None;
        }

        if (string.Equals(input.Mode, ViewportToolModes.Size, StringComparison.Ordinal))
        {
            if (Vector2.Distance(worldMouse, h.SizeRightMid) <= ViewportGizmoLayout.ClickTolerance) return Axis.SizeWidth;
            if (Vector2.Distance(worldMouse, h.SizeBottomMid) <= ViewportGizmoLayout.ClickTolerance) return Axis.SizeHeight;
            if (Vector2.Distance(worldMouse, h.SizeCorner) <= ViewportGizmoLayout.ClickTolerance) return Axis.SizeCorner;
            return Axis.None;
        }

        return Axis.None;
    }

    private static bool IsNearLine(Vector2 point, Vector2 start, Vector2 end, float tolerance)
    {
        var line = end - start;
        var lenSq = line.LengthSquared();
        if (lenSq <= 0.0001f)
            return Vector2.Distance(point, start) <= tolerance;
        var t = Math.Clamp(Vector2.Dot(point - start, line) / lenSq, 0f, 1f);
        var projection = start + line * t;
        return Vector2.Distance(point, projection) <= tolerance;
    }
}
