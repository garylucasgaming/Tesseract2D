using System.Text.Json;
using Editor.Backend.Commands;

namespace Engine.Frontend.Host;

/// <summary>Result of <c>viewport.screenshot</c>: the scratch PNG file path, its byte length, and the captured dimensions. No image data rides the command response (the AI bridge enforces a 2 MB line cap).</summary>
public sealed record ViewportScreenshotResultDto(
    bool Ok,
    string? Path,
    int ByteLength,
    int Width,
    int Height,
    string? Issue);

/// <summary>
/// Registers the AI bridge's scene-view screenshot command. The capture reuses
/// the shared RenderTarget→PNG render path (<see cref="ShaderPreviewService"/>):
/// the command thread enqueues a screenshot job, the viewport thread drains it
/// in <c>FrontendGame.Draw</c> right after the scene render, reading the
/// backbuffer (GetBackBufferData → GL.ReadPixels) and encoding it with
/// <see cref="Microsoft.Xna.Framework.Graphics.Texture2D.SaveAsPng"/>.
///
/// Honest limitation: this captures the whole presented scene view (including
/// editor overlays), not an isolated projection of the active scene, and it is
/// unavailable while the viewport is not pumping (timeout issue). Read-only:
/// like the other preview commands it carries no editor-mode guard and never
/// mutates the scene.
/// </summary>
public static class ViewportScreenshotCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, ShaderPreviewService preview)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(preview);

        catalog.Register(
            new CommandMetadata(
                Id: "viewport.screenshot",
                Title: "Screenshot Scene View",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "viewport:read" },
                Undoable: false,
                MutatesScene: false,
                RunsOnWorker: true),
            (_, _) =>
            {
                var capture = preview.CaptureSceneView();
                if (capture.Issue is not null || capture.PngBytes.Length == 0)
                {
                    return JsonSerializer.SerializeToElement(
                        new ViewportScreenshotResultDto(false, null, 0, capture.Width, capture.Height, capture.Issue ?? "capture-failed"),
                        OutputOptions);
                }

                // Scratch output outside the project: screenshots are throwaway
                // artifacts for AI agents to inspect, not project assets.
                var directory = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(),
                    "Tesseract2D",
                    "screenshots");
                Directory.CreateDirectory(directory);
                var filePath = System.IO.Path.Combine(
                    directory,
                    $"viewport-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.png");
                File.WriteAllBytes(filePath, capture.PngBytes);

                return JsonSerializer.SerializeToElement(
                    new ViewportScreenshotResultDto(true, filePath, capture.PngBytes.Length, capture.Width, capture.Height, null),
                    OutputOptions);
            });
    }
}
