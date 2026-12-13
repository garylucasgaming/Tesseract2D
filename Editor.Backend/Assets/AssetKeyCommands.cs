using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Assets;

/// <summary>
/// Lists discoverable content asset keys for Inspector asset pickers. Keys are
/// extensionless names relative to the project's typed assets folder
/// (<c>Assets/Audio</c>, <c>Assets/Textures</c>) — exactly the form
/// <c>AssetManager.GetContentRelativePath</c> and the compiled <c>.xnb</c>
/// asset names expect, not the raw source file names.
/// </summary>
public static class AssetKeyCommands
{
    private static readonly Dictionary<string, (string Subfolder, string[] Extensions)> AssetTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["texture"] = ("Textures", new[] { ".png", ".jpg", ".jpeg", ".tga", ".bmp" }),
            ["audio"] = ("Audio", new[] { ".wav", ".mp3", ".ogg", ".wma" }),
            ["curve"] = ("Curves", new[] { ".curve" }),
            ["timeline"] = ("Timelines", new[] { ".timeline" }),
            ["graph"] = ("Graphs", new[] { ".graph" }),
            ["noise"] = ("Noises", new[] { ".noise" }),
            ["effect"] = ("Effects", new[] { ".fx" }),
            ["animtree"] = ("AnimTrees", new[] { ".animtree" }),
        };

    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            new CommandMetadata(
                Id: "assets.keys",
                Title: "List Asset Keys",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "assetType" } }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = input.Deserialize<KeysRequest>(InputOptions)
                    ?? throw new InvalidOperationException("Command input was empty.");
                return JsonSerializer.SerializeToElement(
                    ListKeys(session, request.AssetType), OutputOptions);
            });
    }

    /// <summary>Scans the typed assets folder recursively for supported source files.</summary>
    private static AssetKeysDto ListKeys(EditorSceneSession session, string? assetType)
    {
        if (string.IsNullOrWhiteSpace(assetType) ||
            !AssetTypes.TryGetValue(assetType.Trim(), out var descriptor))
        {
            throw new ArgumentException(
                $"'{assetType}' is not a supported asset type; use one of: {string.Join(", ", AssetTypes.Keys)}.",
                nameof(assetType));
        }

        var rootPath = session.RequireProjectRootPath();
        var assetsRootPath = session.RequireAssetsRootPath();
        var typeRootPath = Path.Combine(assetsRootPath, descriptor.Subfolder);
        var keys = new List<string>();

        if (Directory.Exists(typeRootPath) && new DirectoryInfo(typeRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.GetFiles(typeRootPath, "*.*", SearchOption.AllDirectories))
            {
                var extension = Path.GetExtension(fullPath).ToLowerInvariant();
                if (!descriptor.Extensions.Contains(extension))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(typeRootPath, fullPath);
                var cleanKey = StripExtension(relative).Replace('\\', '/');
                if (cleanKey.Length > 0)
                {
                    keys.Add(cleanKey);
                }
            }
        }

        keys.Sort(StringComparer.OrdinalIgnoreCase);
        return new AssetKeysDto(rootPath, assetType!.Trim().ToLowerInvariant(), keys);
    }

    /// <summary>Recursive extension strip mirroring AssetManager.StripExtension.</summary>
    private static string StripExtension(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var index = path.LastIndexOf('.');
        return index < 0 ? path : StripExtension(path[..index]);
    }

    private sealed class KeysRequest
    {
        public string? AssetType { get; set; }
    }
}

/// <summary>Result of <c>assets.keys</c>.</summary>
public sealed record AssetKeysDto(string RootPath, string AssetType, IReadOnlyList<string> Keys);
