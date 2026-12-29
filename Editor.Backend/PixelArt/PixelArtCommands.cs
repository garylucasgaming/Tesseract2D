using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using T2D.PixelGrid;

namespace Editor.Backend.PixelArt;

/// <summary>
/// Registers the pixel-art editor's <c>pixelgrid.v1</c> commands. Everything
/// works on asset files, never the live scene, so all commands are
/// <see cref="CommandMetadata.MutatesScene">MutatesScene: false</see>; the
/// file-writing commands (<c>pixelart.create</c>, <c>pixelart.save</c>,
/// <c>pixelart.exportPng</c>, the Phase 5 agent patches
/// <c>pixelart.patchCell/patchTile/patchAnimation/patchPalette</c>,
/// <c>pixelart.renderPreview</c>, and <c>pixelart.savePalette</c>) emit
/// <see cref="EditorEventTypes.ProjectFilesChanged"/>.
/// </summary>
public static class PixelArtCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, PixelArtToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "pixelart.list",
                "List Pixel Art Documents",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.List()));

        catalog.Register(
            CreateMetadata(
                "pixelart.get",
                "Get Pixel Art Document",
                new[] { "relativePath" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Get(request.RelativePath!));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.create",
                "Create Pixel Art Document",
                new[] { "name", "cellWidth", "cellHeight", "cols", "rows" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtCreateRequest>(input);
                return Serialize(service.Create(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.save",
                "Save Pixel Art Document",
                new[] { "relativePath", "document" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<SaveRequest>(input);
                return Serialize(service.Save(request.RelativePath!, request.Document!));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.validate",
                "Validate Pixel Art Document",
                new[] { "document" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<ValidateRequest>(input);
                return Serialize(service.Validate(request.Document!));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.exportPng",
                "Export Pixel Art PNG",
                new[] { "sourceRelativePath", "kind", "targetRelativePath" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtExportRequest>(input);
                return Serialize(service.ExportPng(request));
            });

        // Phase 5 — agent-friendly helpers: structural summary, targeted
        // patches, preview rendering, and on-disk validation. All operate on
        // saved asset files only and never touch the live scene.
        catalog.Register(
            CreateMetadata(
                "pixelart.info",
                "Summarize Pixel Art Document",
                new[] { "relativePath" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Info(request.RelativePath!));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.patchCell",
                "Patch Pixel Art Cell",
                new[] { "relativePath", "cellId", "rows" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtCellPatchRequest>(input);
                return Serialize(service.PatchCell(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.patchTile",
                "Patch Pixel Art Tile",
                new[] { "relativePath", "tileId", "rows" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtTilePatchRequest>(input);
                return Serialize(service.PatchTile(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.patchAnimation",
                "Patch Pixel Art Animation",
                new[] { "relativePath", "name" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtAnimationPatchRequest>(input);
                return Serialize(service.PatchAnimation(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.patchPalette",
                "Patch Pixel Art Palette",
                new[] { "relativePath" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtPalettePatchRequest>(input);
                return Serialize(service.PatchPalette(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.renderPreview",
                "Render Pixel Art Preview",
                new[] { "relativePath" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtPreviewRequest>(input);
                return Serialize(service.RenderPreview(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.validateFile",
                "Validate Pixel Art File",
                new[] { "relativePath" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.ValidateFile(request.RelativePath!));
            });

        // Lospec-style palette import/export (all text parsing backend-side;
        // the webview is CSP-blocked from outbound HTTP).
        catalog.Register(
            CreateMetadata(
                "pixelart.listPalettes",
                "List Pixel Art Palettes",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.ListPalettes()));

        catalog.Register(
            CreateMetadata(
                "pixelart.importPalette",
                "Import Pixel Art Palette",
                new[] { "source" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtPaletteImportRequest>(input);
                return Serialize(service.ImportPalette(request));
            });

        catalog.Register(
            CreateMetadata(
                "pixelart.savePalette",
                "Save Pixel Art Palette",
                new[] { "name", "colors" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<PixelArtToolService.PixelArtPaletteSaveRequest>(input);
                return Serialize(service.SavePalette(request));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        bool writesFiles = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: writesFiles ? new[] { "files:write" } : new[] { "files:read" },
            Undoable: false,
            MutatesScene: false,
            MutatesFiles: writesFiles);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class GetRequest
    {
        public string? RelativePath { get; set; }
    }

    private sealed class SaveRequest
    {
        public string? RelativePath { get; set; }
        public PixelGridDocument? Document { get; set; }
    }

    private sealed class ValidateRequest
    {
        public PixelGridDocument? Document { get; set; }
    }
}
