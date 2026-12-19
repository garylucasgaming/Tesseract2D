using Engine.Core.Utilities;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Editor.Backend.PixelArt;

/// <summary>
/// Canonical <c>pixelgrid.v1</c> YAML serializer (see docs/20-pixel-art-tool-plan.md §3).
/// Follows the <c>SpritesheetSerializer</c> shape: a static class with a pinned
/// format constant, PascalCase DTO members, and YamlMember aliases that emit the
/// snake_case keys the format requires (<c>cell_size</c>, <c>flip_x</c>, ...).
/// Null properties are omitted (<c>ConfigureDefaultValuesHandling(OmitNull)</c>)
/// while the palette keeps its explicit <c>.: null</c> transparent entries via
/// the non-nullable <see cref="PixelPaletteColor"/> struct + type converter.
/// Dictionary order (palette tokens, animation clips) is preserved on
/// round-trips, so unedited documents save back byte-for-byte stable.
/// </summary>
public static class PixelGridSerializer
{
    /// <summary>Pinned pixelgrid format version; every saved document carries this literal.</summary>
    public const string Format = "pixelgrid.v1";

    /// <summary>File extensions a pixel-art document may use on disk.</summary>
    public static readonly string[] DocumentExtensions = { ".pxgrid.yaml", ".yaml" };

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .WithIndentedSequences()
        .WithTypeConverter(new PixelPaletteColorYamlConverter())
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .IgnoreUnmatchedProperties()
        .WithTypeConverter(new PixelPaletteColorYamlConverter())
        .Build();

    public static void Save(PixelGridDocument document, string absoluteFilePath)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (string.IsNullOrWhiteSpace(absoluteFilePath))
            throw new ArgumentException("A pixel-art document file path is required.", nameof(absoluteFilePath));

        var directory = Path.GetDirectoryName(absoluteFilePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        using (var writer = File.CreateText(absoluteFilePath))
        {
            Serializer.Serialize(writer, document);
        }

        Log.Info($"[PixelGridSerializer] Saved pixel-art document '{document.Name}' to {absoluteFilePath}");
    }

    /// <summary>Parses a document without validation; throws on malformed YAML.</summary>
    public static PixelGridDocument Load(string absoluteFilePath)
    {
        if (string.IsNullOrWhiteSpace(absoluteFilePath))
            throw new ArgumentException("A pixel-art document file path is required.", nameof(absoluteFilePath));

        if (!File.Exists(absoluteFilePath))
            throw new FileNotFoundException($"Pixel-art document not found: {absoluteFilePath}", absoluteFilePath);

        PixelGridDocument? document;
        using (var reader = File.OpenText(absoluteFilePath))
        {
            document = Deserializer.Deserialize<PixelGridDocument>(reader);
        }

        if (document is null)
            throw new InvalidOperationException($"[PixelGridSerializer] '{absoluteFilePath}' did not contain a pixelgrid document.");

        return document;
    }

    /// <summary>
    /// Load-with-validation, following the strict/default pattern of
    /// <c>GameObjectSerializer.ImportGameObject</c>: strict mode throws a
    /// <see cref="PixelGridValidationException"/> on the first validation batch;
    /// non-strict returns the document plus the structured errors so the editor
    /// can still open (and show) broken files.
    /// </summary>
    public static (PixelGridDocument Document, IReadOnlyList<PixelGridError> Errors) LoadDocument(
        string absoluteFilePath, bool strict)
    {
        var document = Load(absoluteFilePath);
        var errors = PixelGridValidator.Validate(document);
        if (strict && errors.Count > 0)
        {
            throw new PixelGridValidationException(errors);
        }

        return (document, errors);
    }
}

/// <summary>
/// YAML type converter for palette entries: emits <c>null</c> for transparent
/// and a double-quoted <c>#RRGGBB</c> string otherwise, and reads either form
/// (plus the empty scalar) back.
/// </summary>
public sealed class PixelPaletteColorYamlConverter : IYamlTypeConverter
{
    public bool Accepts(Type type) => type == typeof(PixelPaletteColor);

    public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        var scalar = parser.Consume<Scalar>();
        var value = scalar.Value;
        if (string.IsNullOrEmpty(value) || value is "null" or "~" or "Null" or "NULL")
        {
            return default(PixelPaletteColor);
        }

        return new PixelPaletteColor { Hex = value };
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer rootSerializer)
    {
        var hex = ((PixelPaletteColor)value!).Hex;
        if (hex is null)
        {
            emitter.Emit(new Scalar(null, null, "null", ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false));
        }
        else
        {
            emitter.Emit(new Scalar(null, null, hex, ScalarStyle.DoubleQuoted, isPlainImplicit: true, isQuotedImplicit: false));
        }
    }
}
