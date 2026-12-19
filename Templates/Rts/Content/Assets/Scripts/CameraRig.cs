#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// RTS camera pan/zoom rig: WASD/arrows + edge scroll + gamepad stick pan,
/// mouse wheel / Q-E zoom, clamped to the map bounds. Drives the entity's
/// TransformComponent so the built-in CameraSystem outputs the scene camera.
/// </summary>
public class CameraRig : ScriptComponent
{
    public float PanSpeed = 220f;
    public float EdgeScrollMargin = 8f;
    public float EdgeScrollSpeed = 260f;
    public float ZoomStep = 0.12f;
    public float MinZoom = 1f;
    public float MaxZoom = 3f;
    public bool EdgeScrollEnabled = true;

    public float Zoom => _camera?.Zoom ?? 1f;
    public Vector2 Position => _transform?.WorldPosition ?? Vector2.Zero;
    public int PanFrames { get; private set; }

    private TransformComponent? _transform;
    private GameCameraComponent? _camera;
    private int _lastWheel;
    private int _wheelInitialized;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        RtsRuntime.Ensure(gameObject?.ContextScene);
        _transform = gameObject?.GetComponent<TransformComponent>();
        _camera = gameObject?.GetComponent<GameCameraComponent>();
        if (_camera != null)
        {
            _camera.LimitEnabled = true;
            _camera.LimitLeft = 0;
            _camera.LimitTop = 0;
            _camera.LimitRight = 1024;
            _camera.LimitBottom = 768;
            _camera.LimitSmoothed = true;
            _camera.Zoom = Math.Clamp(_camera.Zoom, MinZoom, MaxZoom);
        }
        ClampCamera();
        _lastWheel = Input.Current?.ScrollWheelValue ?? 0;
        _wheelInitialized = 1;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        if (RtsRuntimeUtil.IsPaused(scene)) return; // shell pause gates camera input
        if (_transform == null || _camera == null) return;

        var map = RtsRuntimeUtil.GetActiveMap(scene);
        var mapW = map != null ? map.Width * map.TileSize : 1024f;
        var mapH = map != null ? map.Height * map.TileSize : 768f;

        var panX = Input.GetAxis("MoveX");
        var panY = Input.GetAxis("MoveY");
        var viewport = RtsRuntimeUtil.GetViewport(scene);
        var input = Input.Current;

        if (EdgeScrollEnabled && input != null && !RtsRuntimeUtil.IsPointerOverHud(scene, input.MousePosition))
        {
            var mouse = input.MousePosition;
            if (mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= viewport.Width && mouse.Y <= viewport.Height)
            {
                if (mouse.X <= EdgeScrollMargin) panX -= 1f;
                else if (mouse.X >= viewport.Width - EdgeScrollMargin) panX += 1f;
                if (mouse.Y <= EdgeScrollMargin) panY -= 1f;
                else if (mouse.Y >= viewport.Height - EdgeScrollMargin) panY += 1f;
            }
        }

        var speed = (MathF.Abs(panX) > 0.01f || MathF.Abs(panY) > 0.01f) && input != null &&
                    (input.MousePosition.X <= EdgeScrollMargin || input.MousePosition.X >= viewport.Width - EdgeScrollMargin ||
                     input.MousePosition.Y <= EdgeScrollMargin || input.MousePosition.Y >= viewport.Height - EdgeScrollMargin)
            ? EdgeScrollSpeed
            : PanSpeed;

        if (MathF.Abs(panX) > 0.001f || MathF.Abs(panY) > 0.001f)
        {
            var delta = new Vector2(panX, panY) * (speed * FrameDt);
            _transform.WorldPosition += delta;
            PanFrames++;
        }

        // Zoom: mouse wheel (raw) plus edge-triggered Q/E actions or gamepad
        // triggers — one ZoomStep per press, not per held frame (doc 35 §6.6).
        if (input != null)
        {
            if (_wheelInitialized == 0)
            {
                _lastWheel = input.ScrollWheelValue;
                _wheelInitialized = 1;
            }
            var wheelDelta = input.ScrollWheelValue - _lastWheel;
            _lastWheel = input.ScrollWheelValue;
            if (wheelDelta != 0)
            {
                var newZoom = Math.Clamp(_camera.Zoom + Math.Sign(wheelDelta) * ZoomStep, MinZoom, MaxZoom);
                _camera.Zoom = newZoom;
            }
        }
        if (Input.WasPressed("ZoomIn")) _camera.Zoom = Math.Clamp(_camera.Zoom + ZoomStep, MinZoom, MaxZoom);
        if (Input.WasPressed("ZoomOut")) _camera.Zoom = Math.Clamp(_camera.Zoom - ZoomStep, MinZoom, MaxZoom);

        ClampCamera(mapW, mapH, viewport);
    }

    private float FrameDt => DeltaTime;

    public void ClampCamera() => ClampCamera(1024f, 768f, RtsRuntimeUtil.GetViewport(gameObject?.ContextScene));

    private void ClampCamera(float mapW, float mapH, Microsoft.Xna.Framework.Graphics.Viewport viewport)
    {
        if (_transform == null || _camera == null) return;
        var zoom = MathF.Max(0.01f, _camera.Zoom);
        var halfW = (viewport.Width * 0.5f) / zoom;
        var halfH = (viewport.Height * 0.5f) / zoom;
        float minX, maxX, minY, maxY;
        if (mapW <= halfW * 2f) { minX = maxX = mapW * 0.5f; }
        else { minX = halfW; maxX = mapW - halfW; }
        if (mapH <= halfH * 2f) { minY = maxY = mapH * 0.5f; }
        else { minY = halfH; maxY = mapH - halfH; }

        var pos = _transform.WorldPosition;
        _transform.WorldPosition = new Vector2(Math.Clamp(pos.X, minX, maxX), Math.Clamp(pos.Y, minY, maxY));
    }

    /// <summary>Used by minimap click-to-pan (world-space target center).</summary>
    public void PanTo(Vector2 world)
    {
        if (_transform == null) return;
        _transform.WorldPosition = world;
        var scene = gameObject?.ContextScene;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        ClampCamera(map != null ? map.Width * map.TileSize : 1024f, map != null ? map.Height * map.TileSize : 768f, RtsRuntimeUtil.GetViewport(scene));
    }
}
