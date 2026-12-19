#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

/// <summary>
/// Template-local fog-of-war mask feed (doc 27 §4). Every frame it rasterises
/// per-cell visibility (R = smooth current vision, G = explored) into a small
/// CPU texture around the living player squad and writes that texture straight
/// to the <c>FogMask</c> sampler on the <c>fog_of_war</c> effect. The overlay
/// sprite itself only covers the map bounds, so the shader never needs a
/// static Texture asset parameter (ShaderParameterBinder leaves uniforms it
/// has no stored value for untouched).
/// </summary>
public class FogOfWarSystem : GameSystem, IDisposable
{
    public int MaskResolution = 160;

    public override IComponentQuery RequiredComponents { get; set; }

    public int ExploredCellCount { get; private set; }
    public bool HasOverlay => _shader != null;
    public string OverlayEffectPath => _shader?.EffectPath ?? string.Empty;
    public Texture2D? MaskTexture => _maskTexture;

    private GameObject? _overlay;
    private TransformComponent? _overlayTransform;
    private ShaderComponent? _shader;
    private Map? _map;
    private bool[,]? _explored;
    private int _generation = -1;
    private Color[] _pixels = Array.Empty<Color>();
    private Texture2D? _maskTexture;

    // Doc 35 §6.7: the CPU mask is recomputed every frame (cheap), but the
    // texture upload only happens when the mask contents actually changed.
    // A rolling FNV-1a checksum over the pixel buffer detects that cheaply
    // and deterministically.
    private uint _lastMaskChecksum;
    private bool _hasLastMaskChecksum;
    private uint _computedMaskChecksum;
    private bool _maskChecksumValid;
    private uint _uploadedChecksum;
    private bool _hasUploadedChecksum;

    /// <summary>How many times the mask contents actually changed since
    /// startup (rolling FNV-1a checksum over the recomputed pixel buffer).
    /// Stays flat while nothing moves; grows when units move or new ground is
    /// explored. Tests assert the flat/increase behaviour without needing a
    /// live GPU effect.</summary>
    public int MaskChangeCount { get; private set; }

    /// <summary>How many times the mask texture has been (re)uploaded to the
    /// GPU. Only meaningful when an effect is bound (real hosts).</summary>
    public int MaskPushCount { get; private set; }

    public FogOfWarSystem()
    {
        RequiredComponents = Query.Has<TransformComponent>();
        UsedInEditor = false;
        UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
    }

    public bool IsExplored(int x, int y)
        => _explored != null && x >= 0 && y >= 0 && x < _explored.GetLength(0) && y < _explored.GetLength(1) && _explored[x, y];

    public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
    {
        if (ContextScene?.Context.PlayState != true)
            return;

        if (_overlay == null || _shader == null || _overlayTransform == null || _map == null)
            ResolveOverlay();
        if (_shader == null || _overlayTransform == null || _map == null)
            return;

        var turn = ContextScene?.Systems.GetSystem<TurnSystem>();
        if (turn == null || !turn.IsInitialized)
            return;

        if (_generation != turn.EncounterGeneration || _explored == null)
        {
            _explored = new bool[_map.Width, _map.Height];
            _generation = turn.EncounterGeneration;
            ExploredCellCount = 0;
        }

        ComputeMask(turn);
        PushMaskToShader();
    }    private void ResolveOverlay()
    {
        _map = TurnSystem.GetActiveMap(ContextScene);
        if (_map == null || ContextScene == null)
            return;

        GameObject? found = null;
        ShaderComponent? shader = null;

        var byName = IsoTacticsRuntime.FindEntity(ContextScene, "FogOverlay");
        if (byName != null)
        {
            var candidate = byName.GetComponent<ShaderComponent>();
            if (candidate != null)
            {
                found = byName;
                shader = candidate;
            }
        }

        if (found == null)
        {
            foreach (var entity in ContextScene.Entities.GetSerializableEntities())
            {
                var candidate = entity?.GetComponent<ShaderComponent>();
                if (candidate != null && string.Equals(candidate.EffectPath, "fog_of_war", StringComparison.OrdinalIgnoreCase))
                {
                    found = entity;
                    shader = candidate;
                    break;
                }
            }
        }

        if (found == null || shader == null)
            return;

        _overlay = found;
        _shader = shader;
        _overlayTransform = found.GetComponent<TransformComponent>();
    }

    private void ComputeMask(TurnSystem turn)
    {
        var resolution = Math.Clamp(MaskResolution, 8, 256);
        if (_pixels.Length != resolution * resolution)
        {
            _pixels = new Color[resolution * resolution];
            _maskChecksumValid = false;
            _hasLastMaskChecksum = false;
        }
        if (_map == null || _explored == null || _overlayTransform == null)
        {
            _maskChecksumValid = false;
            return;
        }
        _maskChecksumValid = true;
        var checksum = 2166136261u;

        var sizeX = Math.Max(1f, _overlayTransform.SizeX * Math.Abs(_overlayTransform.ScaleX));
        var sizeY = Math.Max(1f, _overlayTransform.SizeY * Math.Abs(_overlayTransform.ScaleY));
        var left = _overlayTransform.X - _overlayTransform.SizeX * Math.Abs(_overlayTransform.ScaleX) * 0.5f;
        var top = _overlayTransform.Y - _overlayTransform.SizeY * Math.Abs(_overlayTransform.ScaleY) * 0.5f;

        var players = new System.Collections.Generic.List<TacticalUnit>();
        foreach (var unit in turn.Units)
            if (unit.IsAlive && unit.IsPlayer)
                players.Add(unit);

        var tile = Math.Max(1, _map.TileSize);
        var originX = _map.Origin.X;
        var originY = _map.Origin.Y;
        var width = _map.Width;
        var height = _map.Height;

        // Smooth "explored" lookup: sample the persistent cell grid bilinearly
        // in continuous logical space so revealed ground never shows a hard
        // staircase of diamond cells at its edge.
        float SampleExplored(float gx, float gy)
        {
            var ix = (int)MathF.Floor(gx);
            var iy = (int)MathF.Floor(gy);
            var tx = gx - ix;
            var ty = gy - iy;
            float E(int cx, int cy) => cx >= 0 && cy >= 0 && cx < width && cy < height && _explored[cx, cy] ? 1f : 0f;
            var topRow = E(ix, iy) + (E(ix + 1, iy) - E(ix, iy)) * tx;
            var bottomRow = E(ix, iy + 1) + (E(ix + 1, iy + 1) - E(ix, iy + 1)) * tx;
            return topRow + (bottomRow - topRow) * ty;
        }

        for (var py = 0; py < resolution; py++)
        {
            var worldY = top + (py + 0.5f) / resolution * sizeY;
            for (var px = 0; px < resolution; px++)
            {
                var worldX = left + (px + 0.5f) / resolution * sizeX;
                var idx = py * resolution + px;

                // Continuous logical coordinates (cell centres land on integers).
                var a = (worldX - originX - tile * 0.5f) / tile;
                var b = (worldY - originY - tile * 0.5f) / tile;
                var gx = a + b;
                var gy = b - a;

                var visibility = 0f;
                foreach (var unit in players)
                {
                    var dx = gx - unit.X;
                    var dy = gy - unit.Y;
                    var dist = MathF.Sqrt(dx * dx + dy * dy);
                    var radius = Math.Max(1, unit.Stats.VisionRange);
                    var raw = Math.Clamp((radius + 0.55f - dist) / 1.15f, 0f, 1f);
                    var smooth = raw * raw * (3f - 2f * raw);
                    if (smooth > visibility)
                        visibility = smooth;
                }

                var cellX = (int)MathF.Round(gx);
                var cellY = (int)MathF.Round(gy);
                var inCell = cellX >= 0 && cellY >= 0 && cellX < width && cellY < height;
                if (inCell && visibility > 0.08f && !_explored[cellX, cellY])
                {
                    _explored[cellX, cellY] = true;
                    ExploredCellCount++;
                }

                var r = (byte)Math.Clamp((int)MathF.Round(visibility * 255f), 0, 255);
                var g = (byte)Math.Clamp((int)MathF.Round(SampleExplored(gx, gy) * 255f), 0, 255);
                if (!inCell && visibility <= 0.001f)
                {
                    r = 0;
                    g = 0;
                }
                _pixels[idx] = new Color(r, g, (byte)0, (byte)255);
                checksum = (checksum ^ ((uint)(r | (g << 8)) | (uint)(idx << 16))) * 16777619u;
            }
        }

        _computedMaskChecksum = checksum;
    }

    private void PushMaskToShader()
    {
        var effect = _shader?.Effect;
        var device = effect?.GraphicsDevice;

        if (_maskChecksumValid)
        {
            // Doc 35 §6.7: change detection is independent of the GPU path so
            // tests and headless frames observe the same rebuild behaviour.
            if (!_hasLastMaskChecksum || _computedMaskChecksum != _lastMaskChecksum)
                MaskChangeCount++;
            _lastMaskChecksum = _computedMaskChecksum;
            _hasLastMaskChecksum = true;
        }

        if (effect == null || device == null)
            return;

        var resolution = (int)MathF.Sqrt(_pixels.Length);
        if (resolution <= 0)
            return;

        // Only re-upload when the recomputed mask is not byte-identical to
        // the last uploaded one. The shader parameter is still assigned every
        // frame so a recreated effect always binds the current texture.
        var needsUpload = !_hasUploadedChecksum || _uploadedChecksum != _computedMaskChecksum ||
                          _maskTexture == null || _maskTexture.GraphicsDevice != device ||
                          _maskTexture.Width != resolution || _maskTexture.Height != resolution;
        if (needsUpload)
        {
            if (_maskTexture == null || _maskTexture.GraphicsDevice != device ||
                _maskTexture.Width != resolution || _maskTexture.Height != resolution)
            {
                _maskTexture?.Dispose();
                _maskTexture = new Texture2D(device, resolution, resolution, false, SurfaceFormat.Color);
            }
            _maskTexture.SetData(_pixels);
            _uploadedChecksum = _computedMaskChecksum;
            _hasUploadedChecksum = true;
            MaskPushCount++;
        }

        var parameter = effect.Parameters["FogMask"];
        parameter?.SetValue(_maskTexture);
    }

    /// <summary>
    /// Deterministic disposal: <c>SystemsManager.ShutdownAll</c> calls this on
    /// scene deactivate/unload and host shutdown, releasing the GPU mask
    /// texture without waiting for a finalizer. Idempotent.
    /// </summary>
    public void Dispose()
    {
        _maskTexture?.Dispose();
        _maskTexture = null;
        _hasUploadedChecksum = false;
        _hasLastMaskChecksum = false;
        _maskChecksumValid = false;
    }
}
