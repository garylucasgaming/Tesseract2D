namespace Editor.Backend.Spritesheets;

/// <summary>Result of <c>spritesheet.list</c>: one project's spritesheet summaries.</summary>
public sealed record SpritesheetListDto(string RootPath, IReadOnlyList<SpritesheetSummaryDto> Sheets);

/// <summary>
/// One <c>.sprsheet</c> file found under the Spritesheets assets folder.
/// <see cref="Error"/> carries the parse reason when the file could not be read.
/// </summary>
public sealed record SpritesheetSummaryDto(
    string Path,
    string Name,
    string TexturePath,
    int CellWidth,
    int CellHeight,
    int Spacing,
    int Margin,
    string? Error);

/// <summary>
/// Result of <c>spritesheet.get</c>/<c>spritesheet.save</c>: the full sheet plus
/// computed grid information. <see cref="TextureWidth"/>/<see cref="TextureHeight"/>
/// are 0 when the texture is missing or not a PNG; <see cref="TextureDataUrl"/> is
/// empty in that case and <see cref="TextureIssue"/> explains why.
/// </summary>
public sealed record SpritesheetDetailDto(
    string Path,
    string Name,
    string TexturePath,
    int CellWidth,
    int CellHeight,
    int Spacing,
    int Margin,
    IReadOnlyList<SpritesheetSliceEntryDto> Slices,
    int TextureWidth,
    int TextureHeight,
    int Columns,
    int Rows,
    int CellCount,
    string? TextureDataUrl,
    string? TextureIssue);

/// <summary>One named slice bound to a row-major cell index.</summary>
public sealed record SpritesheetSliceEntryDto(string Name, int Index);

/// <summary>
/// Result of <c>spritesheet.previewTexture</c>: PNG dimensions and a CSP-safe
/// data URL for one texture asset key. Empty dimensions with an issue mean the
/// texture could not be previewed (missing file or not a PNG).
/// </summary>
public sealed record SpritesheetTextureDto(
    string TexturePath,
    int TextureWidth,
    int TextureHeight,
    string TextureDataUrl,
    string? TextureIssue);

/// <summary>Result of <c>spritesheet.textures</c>: available texture asset keys.</summary>
public sealed record SpritesheetTextureKeysDto(string RootPath, IReadOnlyList<string> Keys);

/// <summary>Result of <c>spritesheet.keys</c>: spritesheet asset keys for SpriteSheetPath fields.</summary>
public sealed record SpritesheetKeysDto(string RootPath, IReadOnlyList<string> Keys);

/// <summary>Result of <c>spritesheet.save</c>: the saved project-relative path.</summary>
public sealed record SpritesheetSaveDto(string Path);
