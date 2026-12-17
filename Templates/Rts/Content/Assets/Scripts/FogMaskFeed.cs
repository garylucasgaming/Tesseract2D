#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

/// <summary>
/// Template-local fog-of-war feed (doc 32 Section 4): rasterises per-cell visibility
/// of living Blue units/buildings into a small CPU mask (R = live visibility,
/// G = explored) every <see cref="UpdateInterval"/> seconds and pushes that
/// texture straight onto the <c>FogMask</c> sampler of the <c>fog_of_war</c>
/// effect. The overlay sprite itself only covers the map bounds, so the shader
/// never needs a static Texture parameter.
/// </summary>
public class FogMaskFeed : ScriptComponent
{
    public float UpdateInterval = 0.25f;
    public float OverlayStrength = 0.92f;

    public int MaskWidth { get; private set; }
    public int MaskHeight { get; private set; }
    public int UpdateCount { get; private set; }
    public int ExploredCellCount { get; private set; }
    public bool HasMaskTexture => _maskTexture != null;
    public string OverlayEffectPath => _shader?.EffectPath ?? string.Empty;

    private Map? _map;
    private ShaderComponent? _shader;
    private bool[,]? _explored;
    private Color[] _pixels = Array.Empty<Color>();
    private Texture2D? _maskTexture;
    private float _timer;
    private bool _forceUpdate = true;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        var scene = gameObject?.ContextScene;
        RtsRuntime.EnsureScene(scene);
        _map = RtsRuntimeUtil.GetActiveMap(scene);
        _shader = gameObject?.GetComponent<ShaderComponent>();
        if (_shader != null)
            _shader.Strength = OverlayStrength;
        if (_map != null)
        {
            MaskWidth = _map.Width;
            MaskHeight = _map.Height;
            _explored = new bool[MaskWidth, MaskHeight];
            _pixels = new Color[MaskWidth * MaskHeight];
        }
        RecomputeMask(scene);
        PushMaskToShader();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        if (_map == null)
        {
            _map = RtsRuntimeUtil.GetActiveMap(scene);
            if (_map != null)
            {
                MaskWidth = _map.Width;
                MaskHeight = _map.Height;
                _explored = new bool[MaskWidth, MaskHeight];
                _pixels = new Color[MaskWidth * MaskHeight];
                _forceUpdate = true;
            }
        }
        if (_map == null) return;

        _timer -= FrameDt;
        if (_timer > 0f && !_forceUpdate) return;
        _timer = Math.Max(0.05f, UpdateInterval);
        _forceUpdate = false;
        RecomputeMask(scene);
        PushMaskToShader();
    }

    private const float FrameDt = 1f / 60f;

    public Color MaskColorAt(int x, int y)
    {
        if (_pixels.Length == 0 || x < 0 || y < 0 || x >= MaskWidth || y >= MaskHeight)
            return new Color(0, 0, 0, 255);
        return _pixels[y * MaskWidth + x];
    }

    public bool IsExplored(int x, int y)
        => _explored != null && x >= 0 && y >= 0 && x < MaskWidth && y < MaskHeight && _explored[x, y];

    public bool IsVisible(int x, int y)
        => MaskColorAt(x, y).R > 64;

    private void RecomputeMask(GameScene? scene)
    {
        if (_map == null || _explored == null || _pixels.Length == 0) return;

        var sources = new System.Collections.Generic.List<(Vector2 Pos, float Radius)>();
        if (scene?.Entities != null)
        {
            foreach (var entity in scene.Entities.GetSerializableEntities())
            {
                if (entity == null || !entity.isActive || entity._isDestroyed) continue;
                var transform = entity.GetComponent<TransformComponent>();
                if (transform == null) continue;

                var unit = entity.GetComponent<UnitController>();
                if (unit != null)
                {
                    if (unit.IsPlayer && !unit.IsDead)
                        sources.Add((transform.WorldPosition, MathF.Max(2f, unit.Row?.VisionRange ?? 5f)));
                    continue;
                }
                var producer = entity.GetComponent<Producer>();
                if (producer != null && producer.IsPlayer && !producer.IsDestroyed)
                    sources.Add((transform.WorldPosition, MathF.Max(3f, producer.Row?.VisionRange ?? 7f)));
            }
        }

        var tile = MathF.Max(1f, _map.TileSize);
        for (var y = 0; y < MaskHeight; y++)
        {
            for (var x = 0; x < MaskWidth; x++)
            {
                var center = RtsRuntimeUtil.CellCenter(_map, x, y);
                var visibility = 0f;
                foreach (var (pos, radius) in sources)
                {
                    var dist = Vector2.Distance(center, pos) / tile;
                    var raw = Math.Clamp((radius + 0.5f - dist) / 1.1f, 0f, 1f);
                    var smooth = raw * raw * (3f - 2f * raw);
                    if (smooth > visibility) visibility = smooth;
                }

                if (visibility > 0.08f && !_explored[x, y])
                {
                    _explored[x, y] = true;
                    ExploredCellCount++;
                }

                var r = (byte)Math.Clamp((int)MathF.Round(visibility * 255f), 0, 255);
                var g = (byte)(_explored[x, y] ? 255 : 0);
                _pixels[y * MaskWidth + x] = new Color(r, g, (byte)0, (byte)255);
            }
        }
        UpdateCount++;
    }

    private void PushMaskToShader()
    {
        var effect = _shader?.Effect;
        var device = effect?.GraphicsDevice;
        if (effect == null || device == null || MaskWidth <= 0 || MaskHeight <= 0)
            return;

        if (_maskTexture == null || _maskTexture.GraphicsDevice != device ||
            _maskTexture.Width != MaskWidth || _maskTexture.Height != MaskHeight)
        {
            _maskTexture?.Dispose();
            _maskTexture = new Texture2D(device, MaskWidth, MaskHeight, false, SurfaceFormat.Color);
        }
        _maskTexture.SetData(_pixels);
        effect.Parameters["FogMask"]?.SetValue(_maskTexture);
    }
}
