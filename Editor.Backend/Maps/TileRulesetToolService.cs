using Editor.Backend.Scenes;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Serialization;
using System.Text.Json;

namespace Editor.Backend.Maps;

// Phase 4b React-safe ruleset DTOs. A TileRuleset and its families stay in the
// backend; only immutable values cross the command boundary. These live in the
// Maps namespace next to the other tile picker DTOs (the Engine.Core.Serialization
// DTOs of the same feature are the YAML asset shape and never cross to the UI).

/// <summary>One manual override row: exact canonical neighbor mask → sheet tile index.</summary>
public sealed record RulesetOverrideDto(int NeighborMask, int SheetTileIndex);

/// <summary>One random variant row: plain sheet tile index plus relative weight (≥ 1).</summary>
public sealed record RulesetVariantDto(int SheetTileIndex, int Weight);

/// <summary>One tile animation row: sheet tile key, frame sequence (sheet tile indices), fps, loop.</summary>
public sealed record RulesetAnimationDto(int SheetTileIndex, IReadOnlyList<int> Frames, float Fps, bool Loop);

/// <summary>
/// One smart-tiling family as the tool UI sees it. SlotCount is the number of
/// template slots the match mode requires (16 dir4/dual, 47 dir8) so the UI can
/// validate the template region.
/// </summary>
public sealed record RulesetFamilyDto(
    string Name,
    int CustomValue,
    string MatchMode,
    int TemplateX,
    int TemplateY,
    int TemplateColumns,
    int TemplateRows,
    int SlotCount,
    IReadOnlyList<RulesetOverrideDto> Overrides,
    IReadOnlyList<RulesetVariantDto> Variants);

/// <summary>
/// The working ruleset state of the active map: bound asset path
/// (project-relative, null when the working ruleset has no save target yet),
/// whether that file exists on disk, and the family list. Regenerated after
/// every ruleset command.
/// </summary>
public sealed record RulesetStateDto(
    string MapName,
    string? Path,
    bool FileExists,
    string RulesetName,
    IReadOnlyList<RulesetFamilyDto> Families,
    IReadOnlyList<RulesetAnimationDto> Animations);

/// <summary>Add-family request. CustomValue 0 is rejected — grid value 0 means "empty cell".</summary>
public sealed class RulesetFamilyAddRequest
{
    public string? Name { get; set; }
    public int CustomValue { get; set; }
    public string MatchMode { get; set; } = "Dir4";
}

/// <summary>
/// Update-family request. CustomValue identifies the family; every other field
/// is optional (absent/omitted fields keep the current value). NewCustomValue
/// re-keys the family and is rejected when the target value is taken.
/// </summary>
public sealed class RulesetFamilyUpdateRequest
{
    public int CustomValue { get; set; }
    public int? NewCustomValue { get; set; }
    public string? Name { get; set; }
    public string? MatchMode { get; set; }
    public int? TemplateX { get; set; }
    public int? TemplateY { get; set; }
    public int? TemplateColumns { get; set; }
    public int? TemplateRows { get; set; }
}

/// <summary>Set (add-or-replace) one override row.</summary>
public sealed class RulesetOverrideRequest
{
    public int CustomValue { get; set; }
    public int NeighborMask { get; set; }
    public int SheetTileIndex { get; set; }
}

/// <summary>Remove one override row by its exact neighbor mask.</summary>
public sealed class RulesetOverrideRemoveRequest
{
    public int CustomValue { get; set; }
    public int NeighborMask { get; set; }
}

/// <summary>Set (add-or-replace) one variant row; Weight ≤ 0 is rejected (omit for equal weighting).</summary>
public sealed class RulesetVariantRequest
{
    public int CustomValue { get; set; }
    public int SheetTileIndex { get; set; }
    public int? Weight { get; set; }
}

/// <summary>Remove one variant row by its sheet tile index.</summary>
public sealed class RulesetVariantRemoveRequest
{
    public int CustomValue { get; set; }
    public int SheetTileIndex { get; set; }
}

/// <summary>
/// Set (add-or-replace) the animation of one sheet tile index. Frames must be
/// a non-empty sequence of sheet tile indices (each ≥ 0); fps defaults to 8
/// when omitted and must be > 0 and ≤ 60 (mirroring AnimationComponent's
/// range); loop defaults to true.
/// </summary>
public sealed class RulesetAnimationRequest
{
    public int SheetTileIndex { get; set; }
    public int[]? Frames { get; set; }
    public float? Fps { get; set; }
    public bool? Loop { get; set; }
}

/// <summary>
/// Backend state for the Tilemap tool's smart-tiling editor (Phase 4b). The
/// working <see cref="TileRuleset"/> belongs to one map (rebound when the edit
/// target changes): it is loaded from the map's bound
/// <c>Map.TileRulesetPath</c> asset when present, mutated in memory by the
/// family/override/variant commands, and auto-saved to that asset on every
/// mutation so the engine-side renderer (which reads the file through its own
/// timestamp cache) stays live. No Map, Grid, or TileRuleset crosses the
/// command boundary.
/// </summary>
internal sealed class TileRulesetToolService
{
    private readonly EditorSceneSession _session;
    private readonly MapSidecarAutoSave _sidecarSave;
    private TileRuleset? _working;
    private string? _workingPath; // project-relative, '/'-separated; null = no save target yet
    private string? _workingMap;  // map name the working state belongs to

    public TileRulesetToolService(EditorSceneSession session)
    {
        _session = session;
        _sidecarSave = new MapSidecarAutoSave(session);
    }

    /// <summary>Reads the active map's ruleset state, binding the working state on demand.</summary>
    public RulesetStateDto Get()
    {
        var map = RequireActiveMap();
        RebindIfNeeded(map);
        return State(map);
    }

    /// <summary>
    /// Creates a fresh empty ruleset named <paramref name="name"/>, saves it as
    /// a new <c>.tilerules.yaml</c> asset under the project's TileRules folder
    /// (numeric collision suffix) and binds it to the active map.
    /// </summary>
    public RulesetStateDto Create(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("'name' is required.", nameof(name));
        }

        var map = RequireActiveMap();
        RebindIfNeeded(map);

        var cleanName = name.Trim();
        var relative = SuggestNewRulesetPath(cleanName);
        _working = new TileRuleset { RulesetName = cleanName };
        _workingPath = relative;
        _workingMap = map.MapName;
        map.TileRulesetPath = relative;
        SaveToDisk();
        // Save-on-mutation: the map's TileRulesetPath binding lives in its
        // sidecar file, so persist the map alongside the ruleset asset.
        _sidecarSave.Save(map);
        return State(map);
    }

    /// <summary>
    /// Loads an existing <c>.tilerules.yaml</c> asset (project-relative path)
    /// into the working state. Binding is NOT changed: use map.ruleset.set to
    /// point the map at the asset.
    /// </summary>
    public RulesetStateDto Load(string path)
    {
        var map = RequireActiveMap();
        var relative = NormalizeRelative(path);
        var absolute = ResolveAbsolute(relative);
        if (!File.Exists(absolute))
        {
            throw new FileNotFoundException($"Ruleset file not found: '{relative}'.");
        }

        var loaded = TileRulesetSerializer.Load(absolute)
                     ?? throw new InvalidOperationException($"Failed to load ruleset '{relative}' (see log).");
        RebindIfNeeded(map);
        _working = loaded;
        _workingPath = relative;
        _workingMap = map.MapName;
        return State(map);
    }

    /// <summary>
    /// Binds the active map's <c>TileRulesetPath</c> to a project-relative
    /// asset path. An existing file is loaded into the working state; a missing
    /// file starts an empty ruleset that materializes on the first mutation.
    /// </summary>
    public RulesetStateDto Set(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("'path' is required.", nameof(path));
        }

        var map = RequireActiveMap();
        RebindIfNeeded(map);

        var relative = NormalizeRelative(path);
        if (!relative.EndsWith(".tilerules.yaml", StringComparison.OrdinalIgnoreCase))
        {
            relative += ".tilerules.yaml";
        }

        var absolute = ResolveAbsolute(relative);
        TileRuleset? loaded = null;
        if (File.Exists(absolute))
        {
            loaded = TileRulesetSerializer.Load(absolute)
                     ?? throw new InvalidOperationException($"Failed to load ruleset '{relative}' (see log).");
        }

        map.TileRulesetPath = relative;
        _working = loaded ?? new TileRuleset { RulesetName = Path.GetFileNameWithoutExtension(relative.Replace(".tilerules.yaml", string.Empty)) };
        _workingPath = relative;
        _workingMap = map.MapName;
        // Save-on-mutation: the map's TileRulesetPath binding lives in its
        // sidecar file (map.ruleset.set mutates the map, like map.tileset.set).
        _sidecarSave.Save(map);
        return State(map);
    }

    /// <summary>Saves the working ruleset to its bound asset path.</summary>
    public RulesetStateDto Save()
    {
        RequireWorking();
        var map = RequireActiveMap();
        RebindIfNeeded(map);
        RequireWorking();
        SaveToDisk();
        return State(map);
    }

    public RulesetStateDto FamilyAdd(RulesetFamilyAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var customValue = RequireFreeCustomValue(request.CustomValue);
        var matchMode = RequireMatchMode(request.MatchMode);
        return Mutate(() =>
        {
            if (Working.FindFamily(customValue) is not null)
            {
                throw new InvalidOperationException($"Custom value {customValue} is already governed by another family.");
            }

            var family = new TileRulesetFamily
            {
                Name = RequireName(request.Name),
                CustomValue = customValue,
                MatchMode = matchMode,
            };
            ApplyTemplateDefaults(family);
            Working.Families.Add(family);
        });
    }

    public RulesetStateDto FamilyUpdate(RulesetFamilyUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Mutate(() =>
        {
            var family = RequireFamily(request.CustomValue);
            if (request.NewCustomValue is { } rekey && rekey != family.CustomValue)
            {
                if (rekey == 0)
                {
                    throw new ArgumentException("'newCustomValue' cannot be 0 — grid value 0 means an empty cell.", nameof(request));
                }

                if (Working!.FindFamily(rekey) is not null)
                {
                    throw new InvalidOperationException($"Custom value {rekey} is already governed by another family.");
                }

                family.CustomValue = rekey;
            }

            if (request.Name is { } name)
            {
                family.Name = RequireName(name);
            }

            if (request.MatchMode is { } modeName)
            {
                var mode = RequireMatchMode(modeName);
                if (mode != family.MatchMode)
                {
                    family.MatchMode = mode;
                    // Match mode drives the slot count; a region authored for the
                    // previous mode may no longer cover the new layout, so the
                    // region is re-defaulted (the UI shows the refreshed values).
                    ApplyTemplateDefaults(family);
                }
            }

            if (request.TemplateX is { } templateX)
            {
                family.TemplateX = RequireNonNegative(templateX, nameof(request.TemplateX));
            }

            if (request.TemplateY is { } templateY)
            {
                family.TemplateY = RequireNonNegative(templateY, nameof(request.TemplateY));
            }

            if (request.TemplateColumns is { } columns)
            {
                RequirePositive(columns, nameof(request.TemplateColumns));
                if (columns * family.TemplateRows < TileRulesetResolver.ExpectedSlotCount(family.MatchMode))
                {
                    throw new ArgumentException(
                        $"'{nameof(request.TemplateColumns)}'×rows must cover {TileRulesetResolver.ExpectedSlotCount(family.MatchMode)} slots for {family.MatchMode}.",
                        nameof(request));
                }

                family.TemplateColumns = columns;
            }

            if (request.TemplateRows is { } rows)
            {
                RequirePositive(rows, nameof(request.TemplateRows));
                if (family.TemplateColumns * rows < TileRulesetResolver.ExpectedSlotCount(family.MatchMode))
                {
                    throw new ArgumentException(
                        $"'{nameof(request.TemplateRows)}'×columns must cover {TileRulesetResolver.ExpectedSlotCount(family.MatchMode)} slots for {family.MatchMode}.",
                        nameof(request));
                }

                family.TemplateRows = rows;
            }
        });
    }

    public RulesetStateDto FamilyRemove(int customValue)
    {
        return Mutate(() =>
        {
            var family = RequireFamily(customValue);
            Working!.Families.Remove(family);
        });
    }

    public RulesetStateDto OverrideSet(RulesetOverrideRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SheetTileIndex < 0)
        {
            throw new ArgumentException("'sheetTileIndex' must be greater than or equal to zero.", nameof(request));
        }

        return Mutate(() =>
        {
            var family = RequireFamily(request.CustomValue);
            RequireMask(family, request.NeighborMask);
            var existing = family.Overrides.FindIndex(overrideRow => overrideRow.NeighborMask == request.NeighborMask);
            var row = new TileRuleOverride(request.NeighborMask, request.SheetTileIndex);
            if (existing >= 0)
            {
                family.Overrides[existing] = row;
            }
            else
            {
                family.Overrides.Add(row);
            }
        });
    }

    public RulesetStateDto OverrideRemove(RulesetOverrideRemoveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Mutate(() =>
        {
            var family = RequireFamily(request.CustomValue);
            var existing = family.Overrides.FindIndex(overrideRow => overrideRow.NeighborMask == request.NeighborMask);
            if (existing < 0)
            {
                throw new InvalidOperationException(
                    $"Family '{family.Name}' has no override for neighbor mask {request.NeighborMask}.");
            }

            family.Overrides.RemoveAt(existing);
        });
    }

    public RulesetStateDto VariantSet(RulesetVariantRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SheetTileIndex < 0)
        {
            throw new ArgumentException("'sheetTileIndex' must be greater than or equal to zero.", nameof(request));
        }

        if (request.Weight is { } weight && weight <= 0)
        {
            throw new ArgumentException("'weight' must be greater than zero.", nameof(request));
        }

        return Mutate(() =>
        {
            var family = RequireFamily(request.CustomValue);
            var row = new TileVariant(request.SheetTileIndex, request.Weight ?? 1);
            var existing = family.Variants.FindIndex(variant => variant.SheetTileIndex == request.SheetTileIndex);
            if (existing >= 0)
            {
                family.Variants[existing] = row;
            }
            else
            {
                family.Variants.Add(row);
            }
        });
    }

    public RulesetStateDto VariantRemove(RulesetVariantRemoveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Mutate(() =>
        {
            var family = RequireFamily(request.CustomValue);
            var existing = family.Variants.FindIndex(variant => variant.SheetTileIndex == request.SheetTileIndex);
            if (existing < 0)
            {
                throw new InvalidOperationException(
                    $"Family '{family.Name}' has no variant on sheet tile {request.SheetTileIndex}.");
            }

            family.Variants.RemoveAt(existing);
        });
    }

    /// <summary>
    /// Phase 5: set (add-or-replace) the animation of one sheet tile index.
    /// Animations are keyed by sheet tile index — not by family — so any
    /// resolution path (blob slot, override, variant, legacy fallback) that
    /// lands on the tile plays the sequence.
    /// </summary>
    public RulesetStateDto AnimationSet(RulesetAnimationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SheetTileIndex < 0)
        {
            throw new ArgumentException("'sheetTileIndex' must be greater than or equal to zero.", nameof(request));
        }

        if (request.Frames is not { Length: > 0 })
        {
            throw new ArgumentException("'frames' must list at least one sheet tile index.", nameof(request));
        }

        if (request.Frames.Any(frame => frame < 0))
        {
            throw new ArgumentException("'frames' must only contain sheet tile indices greater than or equal to zero.", nameof(request));
        }

        var fps = request.Fps ?? 8f;
        if (fps <= 0 || fps > 60)
        {
            throw new ArgumentException("'fps' must be greater than zero and at most 60.", nameof(request));
        }

        var loop = request.Loop ?? true;
        return Mutate(() =>
        {
            var row = new TileAnimation
            {
                SheetTileIndex = request.SheetTileIndex,
                Frames = request.Frames.ToList(),
                Fps = fps,
                Loop = loop,
            };
            var existing = Working.Animations.FindIndex(animation => animation.SheetTileIndex == request.SheetTileIndex);
            if (existing >= 0)
            {
                Working.Animations[existing] = row;
            }
            else
            {
                Working.Animations.Add(row);
            }
        });
    }

    /// <summary>Remove the animation of one sheet tile index.</summary>
    public RulesetStateDto AnimationRemove(int sheetTileIndex)
    {
        return Mutate(() =>
        {
            var existing = Working!.Animations.FindIndex(animation => animation.SheetTileIndex == sheetTileIndex);
            if (existing < 0)
            {
                throw new InvalidOperationException($"Sheet tile {sheetTileIndex} has no animation to remove.");
            }

            Working.Animations.RemoveAt(existing);
        });
    }

    private RulesetStateDto Mutate(Action action)
    {
        var map = RequireActiveMap();
        RebindIfNeeded(map);
        RequireWorking();
        action();
        SaveToDisk();
        return State(map);
    }

    private void SaveToDisk()
    {
        if (_working is null || _workingPath is null)
        {
            throw new InvalidOperationException(
                "No ruleset is bound to a save path. Load or create one first (map.ruleset.load / map.ruleset.create).");
        }

        TileRulesetSerializer.Save(_working, ResolveAbsolute(_workingPath));
        if (!File.Exists(ResolveAbsolute(_workingPath)))
        {
            throw new InvalidOperationException($"Failed to save ruleset '{_workingPath}' (see log).");
        }
    }

    private TileRuleset Working
    {
        get
        {
            RebindIfNeeded(RequireActiveMap());
            return _working ?? throw new InvalidOperationException(
                "No ruleset is loaded. Load or create one first (map.ruleset.load / map.ruleset.create).");
        }
    }

    private void RequireWorking()
    {
        _ = Working;
    }

    private TileRulesetFamily RequireFamily(int customValue)
        => Working.FindFamily(customValue)
           ?? throw new InvalidOperationException($"No family governs custom value {customValue}.");

    private Map RequireActiveMap() => _session.RequireActiveScene().ActiveMap;

    /// <summary>
    /// Discards the working state when the edit target changed and reloads the
    /// new map's bound asset (empty working ruleset when the file is missing —
    /// the map keeps its binding, the file materializes on the first save).
    /// </summary>
    private void RebindIfNeeded(Map map)
    {
        if (string.Equals(_workingMap, map.MapName, StringComparison.Ordinal))
            return;

        _working = null;
        _workingPath = null;
        _workingMap = map.MapName;
        var bound = map.TileRulesetPath;
        if (string.IsNullOrWhiteSpace(bound))
            return;

        var absolute = ResolveAbsolute(bound);
        if (File.Exists(absolute))
        {
            _working = TileRulesetSerializer.Load(absolute);
        }

        _workingPath = bound;
    }

    private RulesetStateDto State(Map map) => new(
        map.MapName,
        _workingPath,
        _workingPath is { } path && File.Exists(ResolveAbsolute(path)),
        _working?.RulesetName ?? string.Empty,
        (_working?.Families ?? new List<TileRulesetFamily>())
            .Where(family => family is not null)
            .Select(ToFamilyDto)
            .ToArray(),
        (_working?.Animations ?? new List<TileAnimation>())
            .Where(animation => animation is not null)
            .Select(ToAnimationDto)
            .ToArray());

    private static RulesetAnimationDto ToAnimationDto(TileAnimation animation) => new(
        animation.SheetTileIndex,
        animation.Frames.ToArray(),
        animation.Fps,
        animation.Loop);

    private static RulesetFamilyDto ToFamilyDto(TileRulesetFamily family) => new(
        family.Name,
        family.CustomValue,
        family.MatchMode.ToString(),
        family.TemplateX,
        family.TemplateY,
        family.TemplateColumns,
        family.TemplateRows,
        TileRulesetResolver.ExpectedSlotCount(family.MatchMode),
        family.Overrides.Select(overrideRow => new RulesetOverrideDto(overrideRow.NeighborMask, overrideRow.SheetTileIndex)).ToArray(),
        family.Variants.Select(variant => new RulesetVariantDto(variant.SheetTileIndex, variant.Weight)).ToArray());

    /// <summary>Region defaults for a family's match mode (16/47 slots).</summary>
    private static void ApplyTemplateDefaults(TileRulesetFamily family)
    {
        var slots = TileRulesetResolver.ExpectedSlotCount(family.MatchMode);
        // Compact row-major region: dir4/dual 4x4, dir8 8x6.
        family.TemplateColumns = slots == TileRulesetResolver.Dir8SlotCount ? 8 : 4;
        family.TemplateRows = (slots + family.TemplateColumns - 1) / family.TemplateColumns;
    }

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("'name' is required.", nameof(name));
        }

        return name.Trim();
    }

    private static int RequireFreeCustomValue(int customValue)
    {
        if (customValue == 0)
        {
            throw new ArgumentException("'customValue' cannot be 0 — grid value 0 means an empty cell.", nameof(customValue));
        }

        return customValue;
    }

    private static TileMatchMode RequireMatchMode(string? modeName)
    {
        if (string.IsNullOrWhiteSpace(modeName))
        {
            throw new ArgumentException("'matchMode' is required.", nameof(modeName));
        }

        if (Enum.TryParse<TileMatchMode>(modeName, ignoreCase: true, out var mode))
        {
            return mode;
        }

        throw new ArgumentException(
            $"Unknown match mode '{modeName}'. Supported: Dir4, Dir8, Dual.",
            nameof(modeName));
    }

    /// <summary>Override masks must match the family's canonical mask width (4/8/4 bits).</summary>
    private static void RequireMask(TileRulesetFamily family, int neighborMask)
    {
        var max = family.MatchMode == TileMatchMode.Dir8 ? 255 : 15;
        if (neighborMask < 0 || neighborMask > max)
        {
            throw new ArgumentException(
                $"'neighborMask' must be between 0 and {max} for a {family.MatchMode} family.",
                nameof(neighborMask));
        }
    }

    private static int RequireNonNegative(int value, string field)
    {
        if (value < 0)
        {
            throw new ArgumentException($"'{field}' must be greater than or equal to zero.", nameof(value));
        }

        return value;
    }

    private static int RequirePositive(int value, string field)
    {
        if (value <= 0)
        {
            throw new ArgumentException($"'{field}' must be greater than zero.", nameof(value));
        }

        return value;
    }

    /// <summary>Sanitized, collision-free project-relative path under the TileRules asset folder.</summary>
    private string SuggestNewRulesetPath(string name)
    {
        var fileName = SanitizeFileName(name);
        var root = _session.RequireTileRulesRootPath();
        var candidate = Path.Combine(root, $"{fileName}.tilerules.yaml");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(root, $"{fileName} ({index}).tilerules.yaml");
            index++;
        }

        return Path.GetRelativePath(_session.RequireProjectRootPath(), candidate).Replace('\\', '/');
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (clean.Length == 0)
        {
            clean = "Ruleset";
        }

        return clean;
    }

    /// <summary>Normalizes a user path to a '/'-separated project-relative form with the asset extension.</summary>
    private string NormalizeRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A ruleset path is required.", nameof(path));
        }

        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized.TrimStart('/');
    }

    /// <summary>Resolves a project-relative path, rejecting escapes from the project root.</summary>
    private string ResolveAbsolute(string relative)
    {
        var root = Path.GetFullPath(_session.RequireProjectRootPath());
        var fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Ruleset path '{relative}' resolves outside the project root.");
        }

        return fullPath;
    }
}
