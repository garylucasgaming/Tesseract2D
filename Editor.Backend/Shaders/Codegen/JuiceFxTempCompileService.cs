using Microsoft.Xna.Framework.Content.Pipeline;
using MonoGame.Framework.Content.Pipeline.Builder;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Editor.Backend.Shaders.Codegen;

/// <summary>One captured content-pipeline log message. <see cref="NodeId"/> maps a message's source-line reference back to the owning graph node.</summary>
public sealed record JuiceFxCompileDiagnostic(LogLevel Level, string Message, string? NodeId = null);

/// <summary>Result of one temp compile: whether a compiled effect was produced (its raw MGFX bytes, since the temp dir is removed), and the captured pipeline log.</summary>
public sealed record JuiceFxTempCompileResult(
    bool Success,
    byte[]? CompiledEffect,
    IReadOnlyList<JuiceFxCompileDiagnostic> Diagnostics);

/// <summary>
/// Temp one-file effect compile for the JuiceFX save gate. Compiles a single
/// generated <c>.fx</c> in-process through the exact same content pipeline the
/// project build uses (a dedicated <see cref="ContentBuilder"/> subclass over a
/// temp directory — never an <c>mgfxc</c> process spawn), with source and
/// output as siblings under the temp root, <c>TargetPlatform.DesktopGL</c>, and
/// the pipeline logger captured into diagnostics. One compile at a time: the
/// underlying pipeline manager is not safe for concurrent runs.
/// </summary>
public sealed class JuiceFxTempCompileService
{
    private static readonly Regex SourceLineRegex = new(@"\((\d+)[,)]", RegexOptions.Compiled);

    private readonly object _gate = new();

    /// <summary>ContentBuilder subclass that only picks up <c>.fx</c> files — the temp root contains nothing else.</summary>
    private sealed class TempEffectBuilder : ContentBuilder
    {
        public override IContentCollection GetContentCollection()
        {
            var content = new ContentCollection();
            content.Include<WildcardRule>("*.fx");
            return content;
        }
    }

    private sealed class CapturingLogger : ContentBuildLogger
    {
        public List<JuiceFxCompileDiagnostic> Entries { get; } = new();

        public override void Log(LogLevel level, string message) =>
            Entries.Add(new JuiceFxCompileDiagnostic(level, message));
    }

    /// <summary>
    /// Compiles one effect source. <paramref name="effectName"/> becomes the
    /// temp file name (must already be sanitized by the caller). Success means
    /// the pipeline reported no failures and a compiled <c>.mgfx</c> exists.
    /// The temp directory is always removed afterwards; preview flows consume
    /// the project build, never this temp output.
    /// </summary>
    public JuiceFxTempCompileResult Compile(string fxSource, string effectName)
    {
        if (string.IsNullOrWhiteSpace(fxSource))
        {
            throw new ArgumentException("An effect source is required.", nameof(fxSource));
        }

        if (string.IsNullOrWhiteSpace(effectName))
        {
            throw new ArgumentException("An effect name is required.", nameof(effectName));
        }

        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"t2d-juicefx-{Guid.NewGuid():N}");

        lock (_gate)
        {
            try
            {
                var sourceDirectory = Path.Combine(tempRoot, "src");
                var effectsDirectory = Path.Combine(sourceDirectory, "Effects", "JuiceFX");
                var outputDirectory = Path.Combine(tempRoot, "out");
                Directory.CreateDirectory(effectsDirectory);

                var sourceFile = Path.Combine(effectsDirectory, effectName + ".fx");
                File.WriteAllText(sourceFile, fxSource);

                var logger = new CapturingLogger();
                var builder = new TempEffectBuilder { Logger = logger };
                builder.Run(new ContentBuilderParams
                {
                    Mode = ContentBuilderMode.Builder,
                    WorkingDirectory = sourceDirectory,
                    SourceDirectory = sourceDirectory,
                    OutputDirectory = outputDirectory,
                    Platform = TargetPlatform.DesktopGL,
                });

                // The builder writes <OutputDirectory>/Content/<relative>.xnb —
                // the same layout the project build loads through the
                // ContentManager (Content/Bin/Content/...).
                var compiled = Directory
                    .EnumerateFiles(outputDirectory, "*.xnb", SearchOption.AllDirectories)
                    .OrderBy(path => path.Length)
                    .ThenBy(path => path, StringComparer.Ordinal)
                    .FirstOrDefault();

                var success = compiled is not null && builder.FailedToBuild == 0;
                var diagnostics = logger.Entries.ToList();

                // The pipeline writes the compiled effect as an XNB container
                // (XNB header + reader table + the raw MGFX blob inside). The
                // preview constructs Effect(device, bytes) directly, and that
                // constructor requires the raw MGFX payload — the container
                // trips its magic-byte check ("does not appear to be a
                // MonoGame mgfx file"). Strip the container here so every
                // consumer gets loadable bytes.
                byte[]? compiledEffect = null;
                if (success && compiled is not null)
                {
                    if (TryUnwrapXnbToMgfx(File.ReadAllBytes(compiled), out var mgfx, out var unwrapFailure))
                    {
                        compiledEffect = mgfx;
                    }
                    else
                    {
                        success = false;
                        diagnostics.Add(new JuiceFxCompileDiagnostic(
                            LogLevel.Error,
                            $"Could not read the compiled effect: {unwrapFailure}"));
                    }
                }

                return new JuiceFxTempCompileResult(success, compiledEffect, diagnostics);
            }
            finally
            {
                TryDelete(tempRoot);
            }
        }
    }

    /// <summary>
    /// Maps a pipeline message's <c>(line,col)</c> reference back to the graph
    /// node that owns that source line, using the emitter's line→node-id map.
    /// Unresolvable messages carry no node id.
    /// </summary>
    public static IReadOnlyList<JuiceFxCompileDiagnostic> MapDiagnostics(
        IReadOnlyList<JuiceFxCompileDiagnostic> diagnostics,
        IReadOnlyDictionary<int, string> lineNodeMap)
    {
        return diagnostics.Select(entry => entry with { NodeId = MapToNode(entry.Message, lineNodeMap) }).ToList();
    }

    private static string? MapToNode(string message, IReadOnlyDictionary<int, string> lineNodeMap)
    {
        var match = SourceLineRegex.Match(message);
        if (!match.Success)
        {
            return null;
        }

        return int.TryParse(match.Groups[1].Value, out var line) &&
               lineNodeMap.TryGetValue(line, out var nodeId)
            ? nodeId
            : null;
    }

    /// <summary>
    /// Strips the XNB container from the pipeline's compiled-effect output and
    /// returns the raw MGFX payload the runtime <c>Effect</c> constructor
    /// expects. Layout (uncompressed): 3-byte "XNB" magic, platform + version +
    /// flags bytes, int32 total size, a 7-bit-encoded reader table (name string
    /// + version int32 each), a 7-bit-encoded shared-resource count, then the
    /// primary object — the MGFX blob as a 7-bit-encoded length + bytes.
    /// </summary>
    internal static bool TryUnwrapXnbToMgfx(byte[] xnb, out byte[] mgfx, out string failure)
    {
        mgfx = Array.Empty<byte>();
        failure = string.Empty;

        if (xnb.Length < 11 ||
            xnb[0] != (byte)'X' || xnb[1] != (byte)'N' || xnb[2] != (byte)'B')
        {
            failure = "not an XNB container.";
            return false;
        }

        // Flags bit 0x80 = LZX and 0x40 = LZ4 compressed data. The temp build
        // runs with CompressContent off, so compression here is unexpected.
        if ((xnb[5] & 0x80) != 0 || (xnb[5] & 0x40) != 0)
        {
            failure = "the compiled effect is inside a compressed XNB (CompressContent should be off).";
            return false;
        }

        try
        {
            using var stream = new MemoryStream(xnb);
            using var reader = new BinaryReader(stream);
            reader.ReadBytes(6); // magic + platform + version + flags
            reader.ReadInt32();  // total file size

            var readerCount = reader.Read7BitEncodedInt();
            for (var index = 0; index < readerCount; index++)
            {
                reader.ReadBytes(reader.Read7BitEncodedInt()); // reader type name
                reader.ReadInt32();                            // reader version
            }

            reader.Read7BitEncodedInt(); // shared resource count

            var payload = reader.ReadBytes(reader.Read7BitEncodedInt());
            if (payload.Length >= 4 &&
                payload[0] == (byte)'M' && payload[1] == (byte)'G' &&
                payload[2] == (byte)'F' && payload[3] == (byte)'X')
            {
                mgfx = payload;
                return true;
            }

            // Defensive fallback: locate the blob directly if the layout ever
            // drifts (for an effect it is the container's final content, so
            // scanning to the end yields the full payload).
            for (var start = 0; start <= xnb.Length - 4; start++)
            {
                if (xnb[start] == (byte)'M' && xnb[start + 1] == (byte)'G' &&
                    xnb[start + 2] == (byte)'F' && xnb[start + 3] == (byte)'X')
                {
                    mgfx = xnb[start..];
                    return true;
                }
            }

            failure = "no MGFX blob found inside the XNB container.";
            return false;
        }
        catch (Exception exception)
        {
            failure = exception.Message;
            return false;
        }
    }

    private static void TryDelete(string path)    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp dirs are best-effort; the OS cleans the remainder.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
