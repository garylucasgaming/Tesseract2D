namespace Editor.Backend.Databases;

/// <summary>
/// React-safe descriptions of a YAML-backed database asset. No live Database or
/// DataComponent instance crosses the command boundary; values are string tokens
/// compatible with ComponentSerializer's supported field kinds.
/// </summary>
public sealed record DatabaseListDto(
    string RootPath,
    string DatabasesPath,
    IReadOnlyList<DatabaseSummaryDto> Databases,
    IReadOnlyList<DatabaseTypeDto> AvailableTypes);

public sealed record DatabaseSummaryDto(
    string Name,
    string Id,
    string TypeName,
    int RowCount,
    string Path);

public sealed record DatabaseTypeDto(string Name, string FullName);

public sealed record DatabaseDetailDto(
    string Name,
    string Id,
    string TypeName,
    string Path,
    IReadOnlyList<DatabaseFieldDto> Fields,
    IReadOnlyList<DatabaseRowDto> Rows,
    IReadOnlyList<DatabaseTypeDto> AvailableTypes);

public sealed record DatabaseFieldDto(
    string Name,
    string DisplayName,
    string Kind,
    string TypeName,
    IReadOnlyList<string> AllowedValues);

public sealed record DatabaseRowDto(
    string AssetId,
    string DisplayName,
    IReadOnlyDictionary<string, string> Values);

public sealed record DatabaseSaveDto(
    string Name,
    string Path,
    int RowCount,
    bool Verified);
