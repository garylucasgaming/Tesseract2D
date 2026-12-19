#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Minimap on a World-space canvas: CPU-generated terrain thumbnail (also
/// drawn from the authored minimap_bg texture), unit/building dots, camera
/// view rectangle, and click-to-pan. The canvas children are repositioned
/// relative to the active camera each frame so the map stays screen-fixed.
/// </summary>
public class MinimapController : ScriptComponent
{
    public int ThumbnailWidth { get; private set; }
    public int ThumbnailHeight { get; private set; }
    public int MinimapScreenX = 1064;
    public int MinimapScreenY = 72;
    public int MinimapPixelWidth = 192;
    public int MinimapPixelHeight = 144;
    public int DotPoolSize = 24;
    /// <summary>Minimum seconds between stale-terrain thumbnail rebuilds.</summary>
    public float ThumbnailRebuildInterval = 0.25f;

    public Rectangle ScreenRect => new(MinimapScreenX, MinimapScreenY, MinimapPixelWidth, MinimapPixelHeight);
    public Vector2? LastPanTarget { get; private set; }
    public int VisibleDotCount { get; private set; }
    /// <summary>Markers that had no pooled dot left this frame (pool is finite; structures/resources are drawn first).</summary>
    public int DroppedMarkerCount { get; private set; }
    public int ThumbnailRebuildCount { get; private set; }
    public string ThumbnailSheet => _thumbnailSheet;

    private Color[] _thumbnail = Array.Empty<Color>();
    private Map? _map;
    private int _thumbnailVersion;
    private float _thumbnailCheckTimer;
    private GameObject? _bg;
    private TransformComponent? _bgTransform;
    private TransformComponent? _frameTransform;
    private readonly System.Collections.Generic.List<TransformComponent> _dots = new();
    private readonly System.Collections.Generic.List<SpriteComponent> _dotSprites = new();
    private GameObject? _cameraEntity;
    private GameCameraComponent? _cameraComponent;
    private TransformComponent? _cameraTransform;
    private string _thumbnailSheet = "minimap_bg";

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        var scene = gameObject?.ContextScene;
        RtsRuntime.Ensure(scene);
        _map = RtsRuntimeUtil.GetActiveMap(scene);
        BuildThumbnail(_map);
        _bg = RtsRuntimeUtil.FindEntity(scene, "MinimapBg");
        _bgTransform = _bg?.GetComponent<TransformComponent>();
        _frameTransform = RtsRuntimeUtil.FindEntity(scene, "MinimapCameraRect")?.GetComponent<TransformComponent>();
        _dots.Clear();
        _dotSprites.Clear();
        for (var i = 0; i < DotPoolSize; i++)
        {
            var dot = RtsRuntimeUtil.FindEntity(scene, $"MinimapDot{i}");
            if (dot?.GetComponent<TransformComponent>() is { } dt)
            {
                _dots.Add(dt);
                _dotSprites.Add(dot.GetComponent<SpriteComponent>()!);
            }
        }
        ResolveCamera(scene);
    }

    private void ResolveCamera(GameScene? scene)
    {
        if (scene?.Entities == null) return;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var cam = entity?.GetComponent<GameCameraComponent>();
            if (cam != null)
            {
                _cameraEntity = entity;
                _cameraComponent = cam;
                _cameraTransform = entity!.GetComponent<TransformComponent>();
                break;
            }
        }
    }

    private void BuildThumbnail(Map? map)
    {
        if (map == null)
        {
            ThumbnailWidth = ThumbnailHeight = 0;
            return;
        }
        ThumbnailWidth = map.Width;
        ThumbnailHeight = map.Height;
        _thumbnail = new Color[ThumbnailWidth * ThumbnailHeight];
        for (var y = 0; y < ThumbnailHeight; y++)
        {
            for (var x = 0; x < ThumbnailWidth; x++)
            {
                var grid = map.GetGridValue(x, y);
                var data = map.TileDataGrid != null && x < map.TileDataGrid.GetLength(0) && y < map.TileDataGrid.GetLength(1)
                    ? map.TileDataGrid[x, y] as TileDataComponent
                    : null;
                _thumbnail[y * ThumbnailWidth + x] = TileColor(grid, data);
            }
        }
        // Track the map stamp the thumbnail was built from so footprint
        // writes (building registration, depletion restore) refresh it.
        _thumbnailVersion = map.Version;
        ThumbnailRebuildCount++;
    }

    /// <summary>
    /// Terrain colors go stale the moment a footprint changes cells (building
    /// registered/destroyed, crystal depleted). The engine bumps
    /// <see cref="Map.Version"/> on every real cell write; when the stamp
    /// drifts from the thumbnail's stamp, rebuild (throttled — several
    /// mutations can land within a few frames).
    /// </summary>
    private void RefreshThumbnailIfStale(GameScene? scene, float deltaTime)
    {
        var map = _map ?? RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null) return;
        if (map.Version == _thumbnailVersion) return;

        _thumbnailCheckTimer += deltaTime;
        if (_thumbnailCheckTimer < ThumbnailRebuildInterval) return;
        _thumbnailCheckTimer = 0f;
        _map = map;
        BuildThumbnail(map);
    }

    private static Color TileColor(int gridValue, TileDataComponent? data)
    {
        if (data?.Tags != null && data.Tags.Contains("water")) return new Color(38, 84, 140);
        if (data?.Tags != null && data.Tags.Contains("ford")) return new Color(156, 126, 82);
        if (data?.Tags != null && data.Tags.Contains("rock")) return new Color(104, 108, 112);
        if (data?.Tags != null && data.Tags.Contains("building")) return new Color(120, 128, 140);
        if (data?.hasCollider == true && gridValue == RtsRuntime.CrystalTile) return new Color(120, 220, 240);
        return gridValue switch
        {
            RtsRuntime.WaterTile => new Color(38, 84, 140),
            RtsRuntime.FordTile => new Color(156, 126, 82),
            RtsRuntime.RockTile => new Color(104, 108, 112),
            RtsRuntime.CrystalTile => new Color(120, 220, 240),
            RtsRuntime.StructureTile => new Color(120, 128, 140),
            RtsRuntime.DirtTile or RtsRuntime.DirtAltTile => new Color(122, 96, 66),
            RtsRuntime.SandTile => new Color(170, 150, 100),
            RtsRuntime.RuinTile => new Color(98, 118, 78),
            _ => new Color(74, 126, 68),
        };
    }

    public Color ThumbnailColorAt(int x, int y)
    {
        if (x < 0 || y < 0 || x >= ThumbnailWidth || y >= ThumbnailHeight || _thumbnail.Length == 0)
            return new Color(0, 0, 0, 0);
        return _thumbnail[y * ThumbnailWidth + x];
    }

    public bool ContainsScreenPoint(Vector2 screenPos)
    {
        var rect = ScreenRect;
        return screenPos.X >= rect.X && screenPos.X <= rect.Right && screenPos.Y >= rect.Y && screenPos.Y <= rect.Bottom;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        if (_map == null)
        {
            _map = RtsRuntimeUtil.GetActiveMap(scene);
            BuildThumbnail(_map);
        }
        if (_map == null) return;
        if (_cameraComponent == null) ResolveCamera(scene);
        if (_cameraTransform == null) return;

        RefreshThumbnailIfStale(scene, FrameDt);
        UpdateWorldLayout(scene);
        HandleClickToPan(scene);
    }

    private float FrameDt => DeltaTime;

    private void UpdateWorldLayout(GameScene scene)
    {
        var camera = scene.ActiveCamera;
        if (camera == null) return;
        var viewport = RtsRuntimeUtil.GetViewport(scene);
        var zoom = MathF.Max(0.01f, camera.Zoom);
        var unit = 1f / zoom;
        var camCenter = _cameraComponent?.Position ?? camera.Position;
        var camTopLeft = camCenter - new Vector2(viewport.Width * 0.5f, viewport.Height * 0.5f) * unit;

        Vector2 ToWorldUi(float screenX, float screenY) => camTopLeft + new Vector2(screenX, screenY) * unit;

        var bgTopLeft = ToWorldUi(MinimapScreenX, MinimapScreenY);
        var bgSize = new Vector2(MinimapPixelWidth, MinimapPixelHeight) * unit;
        if (_bgTransform != null)
        {
            _bgTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
            _bgTransform.WorldPosition = bgTopLeft;
            _bgTransform.SizeX = bgSize.X;
            _bgTransform.SizeY = bgSize.Y;
            _bgTransform.ScaleX = 1f;
            _bgTransform.ScaleY = 1f;
        }

        // Camera view rect on the minimap.
        if (_frameTransform != null)
        {
            var mapW = _map!.Width * _map.TileSize;
            var mapH = _map.Height * _map.TileSize;
            var viewW = viewport.Width * unit;
            var viewH = viewport.Height * unit;
            var viewLeft = camCenter.X - viewW * 0.5f;
            var viewTop = camCenter.Y - viewH * 0.5f;
            var fx = Math.Clamp(viewLeft / mapW, 0f, 1f);
            var fy = Math.Clamp(viewTop / mapH, 0f, 1f);
            var fw = Math.Clamp(viewW / mapW, 0f, 1f);
            var fh = Math.Clamp(viewH / mapH, 0f, 1f);
            _frameTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
            _frameTransform.WorldPosition = bgTopLeft + new Vector2(fx * bgSize.X, fy * bgSize.Y);
            _frameTransform.SizeX = MathF.Max(2f * unit, fw * bgSize.X);
            _frameTransform.SizeY = MathF.Max(2f * unit, fh * bgSize.Y);
            _frameTransform.ScaleX = 1f;
            _frameTransform.ScaleY = 1f;
        }

        // Unit/building dots. The dot pool is finite, so markers are drawn in
        // priority order — buildings and resource nodes first, then units —
        // instead of stopping at the first pooled-out entity (which silently
        // starved structures depending on scan order).
        var mapTile = MathF.Max(1f, _map!.TileSize);
        var mapWidth = _map.Width * mapTile;
        var mapHeight = _map.Height * mapTile;
        var dotIndex = 0;
        DroppedMarkerCount = 0;
        if (scene.Entities != null)
        {
            var entities = scene.Entities.GetSerializableEntities();
            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var entity in entities)
                {
                    if (dotIndex >= _dots.Count) break;
                    if (entity == null || !entity.isActive || entity._isDestroyed) continue;
                    var transform = entity.GetComponent<TransformComponent>();
                    if (transform == null) continue;

                    Color tint;
                    float sizeWorld;
                    bool isPriorityMarker;
                    var unitComp = entity.GetComponent<UnitController>();
                    if (unitComp != null && !unitComp.IsDead)
                    {
                        isPriorityMarker = false;
                        tint = unitComp.IsPlayer ? new Color(96, 170, 255) : new Color(255, 104, 96);
                        sizeWorld = 4f * unit;
                    }
                    else if (entity.GetComponent<Producer>() is { IsDestroyed: false } producer && !producer.UnderConstruction)
                    {
                        isPriorityMarker = true;
                        tint = producer.IsPlayer ? new Color(250, 204, 108) : new Color(255, 118, 96);
                        sizeWorld = 6f * unit;
                    }
                    else if (entity.GetComponent<CrystalNode>() is { IsDepleted: false })
                    {
                        isPriorityMarker = true;
                        tint = new Color(120, 230, 235);
                        sizeWorld = 3f * unit;
                    }
                    else
                    {
                        continue;
                    }

                    if (isPriorityMarker != (pass == 0)) continue;
                    if (dotIndex >= _dots.Count)
                    {
                        DroppedMarkerCount++;
                        continue;
                    }

                    var fx = Math.Clamp(transform.WorldPosition.X / mapWidth, 0f, 1f);
                    var fy = Math.Clamp(transform.WorldPosition.Y / mapHeight, 0f, 1f);
                    var dotTransform = _dots[dotIndex];
                    dotTransform.Origin = TransformComponent.TransformOrigin.Center;
                    dotTransform.WorldPosition = bgTopLeft + new Vector2(fx * bgSize.X, fy * bgSize.Y);
                    dotTransform.SizeX = sizeWorld;
                    dotTransform.SizeY = sizeWorld;
                    dotTransform.ScaleX = 1f;
                    dotTransform.ScaleY = 1f;
                    _dotSprites[dotIndex].Colour = new Vector3(tint.R, tint.G, tint.B);
                    dotIndex++;
                }
            }
        }
        for (var i = dotIndex; i < _dots.Count; i++)
        {
            _dots[i].ScaleX = 0f;
            _dots[i].ScaleY = 0f;
        }
        VisibleDotCount = dotIndex;
    }

    private void HandleClickToPan(GameScene scene)
    {
        var input = Input.Current;
        if (input == null) return;
        if (!RtsRuntimeUtil.SelectPressedEdge()) return;
        var mouse = input.MousePosition;
        if (!ContainsScreenPoint(mouse)) return;
        if (RtsRuntime.Ensure(scene)!.Phase != RtsPhase.Playing) return;
        var placer = RtsRuntimeUtil.FindComponent<RtsBuildPlacer>(scene);
        if (placer != null && placer.IsPlacing) return;

        var localX = Math.Clamp((mouse.X - ScreenRect.X) / MinimapPixelWidth, 0f, 1f);
        var localY = Math.Clamp((mouse.Y - ScreenRect.Y) / MinimapPixelHeight, 0f, 1f);
        var target = new Vector2(localX * _map!.Width * _map.TileSize, localY * _map.Height * _map.TileSize);
        LastPanTarget = target;

        var rig = _cameraEntity?.GetComponent<CameraRig>();
        if (rig != null)
        {
            rig.PanTo(target);
        }
        else if (_cameraTransform != null)
        {
            _cameraTransform.WorldPosition = target;
        }
        RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
    }
}
