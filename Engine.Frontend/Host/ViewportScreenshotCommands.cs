using System.Text.Json;
using System.Text.Json.Serialization;
using Editor.Backend.Commands;

namespace Engine.Frontend.Host;

/// <summary>
/// Result of <c>viewport.screenshot</c>: the scratch PNG file path, its byte
/// length, and the ACTUAL saved dimensions (they differ from the full-res
/// capture when the caller passed a <c>scale</c>). No full image data rides the
/// command response (the AI bridge enforces a 2 MB line cap) — the one exception
/// is <see cref="ThumbnailBase64"/>: a small PNG thumbnail (≤256px long side)
/// that is present only when the caller asked for <c>includeThumbnail</c> and
/// the encoded thumbnail fits the ~1 MB thumbnail budget; otherwise the field is
/// omitted and <see cref="Issue"/> says why.
/// </summary>
public sealed record ViewportScreenshotResultDto(
    bool Ok,
    string? Path,
    int ByteLength,
    int Width,
    int Height,
    string? Issue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ThumbnailBase64 = null);

/// <summary>
/// Optional input of <c>viewport.screenshot</c>. All fields are optional;
/// omitted values keep the original behavior (full-res scratch file, no
/// thumbnail in the result, capture of the next drawn frame).
/// </summary>
internal sealed record ViewportScreenshotInput(
    double? Scale,
    bool IncludeThumbnail,
    bool WaitForFirstFrame = false);

/// <summary>
/// Registers the AI bridge's scene-view screenshot command. The capture reuses
/// the shared RenderTarget→PNG render path (<see cref="ShaderPreviewService"/>):
/// the command thread enqueues a screenshot job, the viewport thread drains it
/// in <c>FrontendGame.Draw</c> right after the scene render, reading the
/// backbuffer (GetBackBufferData → GL.ReadPixels) and encoding it with
/// <see cref="Microsoft.Xna.Framework.Graphics.Texture2D.SaveAsPng"/>. Any
/// downscale or thumbnail happens after the capture, on the command thread
/// (see <see cref="ScreenshotScaler"/>) — the render path itself is unchanged.
///
/// Honest limitation: this captures the whole presented scene view (including
/// editor overlays), not an isolated projection of the active scene, and it is
/// unavailable while the viewport is not pumping (timeout issue). Read-only:
/// like the other preview commands it carries no editor-mode guard and never
/// mutates the scene.
/// </summary>
public static class ViewportScreenshotCommands
{
    public const double MinScale = 0.1;
    public const double MaxScale = 1.0;

    /// <summary>Maximum long side of the optional result thumbnail, in pixels.</summary>
    public const int MaxThumbnailSide = 256;

    /// <summary>
    /// Byte budget for the base64 thumbnail inside the command response: keeps
    /// the whole line comfortably under the AI bridge's 2 MB line cap. An
    /// encoded thumbnail above the budget is omitted and reported as an issue.
    /// </summary>
    private const int ThumbnailByteBudget = 1_000_000;

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, ShaderPreviewService preview)
        => Register(catalog, waitForFirstFrame => preview.CaptureSceneView(waitForFirstFrame));

    /// <summary>
    /// Injection overload: same command contract with the capture replaced, so
    /// tests can drive it without a live GL viewport. The argument is the
    /// parsed <c>waitForFirstFrame</c> flag.
    /// </summary>
    public static void Register(CommandCatalog catalog, Func<bool, ViewportScreenshotDto> capture)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(capture);

        catalog.Register(
            new CommandMetadata(
                Id: "viewport.screenshot",
                Title: "Screenshot Scene View",
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        scale = new
                        {
                            type = "number",
                            minimum = MinScale,
                            maximum = MaxScale,
                            description = $"Optional downscale factor ({MinScale}–{MaxScale}, default {MaxScale}): the capture stays full-res, only the saved PNG is resampled.",
                        },
                        includeThumbnail = new
                        {
                            type = "boolean",
                            description = $"When true the result additionally carries a base64 PNG thumbnail (≤{MaxThumbnailSide}px long side, ~1 MB budget). Default: false.",
                        },
                        waitForFirstFrame = new
                        {
                            type = "boolean",
                            description = "When true the capture is held until the first frame drawn while the simulation is playing — call right after simulation.play for a deterministic gameplay frame instead of possibly the last editor frame. Times out with a first-frame-timeout issue when no playing frame is drawn. Editor overlays remain part of the capture. Default: false.",
                        },
                    },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "viewport:read" },
                Undoable: false,
                MutatesScene: false,
                RunsOnWorker: true),
            (input, _) =>
            {
                var (scale, includeThumbnail, waitForFirstFrame, inputIssue) = ParseInput(input);
                if (inputIssue is not null)
                {
                    return Result(new ViewportScreenshotResultDto(false, null, 0, 0, 0, inputIssue));
                }

                var snapshot = capture(waitForFirstFrame);
                if (snapshot.Issue is not null || snapshot.PngBytes.Length == 0)
                {
                    return Result(new ViewportScreenshotResultDto(
                        false, null, 0, snapshot.Width, snapshot.Height, snapshot.Issue ?? "capture-failed"));
                }

                // Capture stays full-res; only the bytes written to the scratch
                // directory are resampled. Result Width/Height/ByteLength must
                // describe the actual saved file, so the scaled values carry on.
                var pngBytes = snapshot.PngBytes;
                var width = snapshot.Width;
                var height = snapshot.Height;
                if (scale < MaxScale)
                {
                    if (!ScreenshotScaler.TryScalePng(pngBytes, scale, out var scaled, out width, out height, out var scaleIssue))
                    {
                        return Result(new ViewportScreenshotResultDto(
                            false, null, 0, snapshot.Width, snapshot.Height, scaleIssue));
                    }

                    pngBytes = scaled;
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
                File.WriteAllBytes(filePath, pngBytes);

                // Thumbnail rides the JSON result only when requested and small
                // enough for the bridge's line cap; it never shrinks below an
                // honest issue note when it does not fit.
                string? thumbnailBase64 = null;
                string? issue = null;
                if (includeThumbnail)
                {
                    if (!ScreenshotScaler.TryThumbnailPng(pngBytes, MaxThumbnailSide, out var thumbnailPng, out var thumbnailIssue))
                    {
                        issue = thumbnailIssue ?? "thumbnail-failed";
                    }
                    else if (thumbnailPng.Length > ThumbnailByteBudget)
                    {
                        issue = "thumbnail exceeds the ~1 MB response budget; omitted (the saved file is unaffected)";
                    }
                    else
                    {
                        thumbnailBase64 = Convert.ToBase64String(thumbnailPng);
                    }
                }

                return Result(new ViewportScreenshotResultDto(
                    true, filePath, pngBytes.Length, width, height, issue, thumbnailBase64));
            });
    }

    /// <summary>
    /// Parses the optional command input. A missing or empty object keeps the
    /// default behavior (scale 1.0, no thumbnail, capture the next drawn
    /// frame); out-of-range or malformed values fail with a structured issue
    /// instead of a partial result.
    /// </summary>
    internal static (double Scale, bool IncludeThumbnail, bool WaitForFirstFrame, string? Issue) ParseInput(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return (MaxScale, false, false, null);
        }

        ViewportScreenshotInput? options;
        try
        {
            options = input.Deserialize<ViewportScreenshotInput>(OutputOptions);
        }
        catch (JsonException)
        {
            return (MaxScale, false, false, "invalid-input");
        }

        if (options is null)
        {
            return (MaxScale, false, false, null);
        }

        if (options.Scale is < MinScale or > MaxScale)
        {
            return (MaxScale, false, false, "scale-out-of-range");
        }

        return (options.Scale ?? MaxScale, options.IncludeThumbnail, options.WaitForFirstFrame, null);
    }

    private static JsonElement Result(ViewportScreenshotResultDto result)
        => JsonSerializer.SerializeToElement(result, OutputOptions);
}
