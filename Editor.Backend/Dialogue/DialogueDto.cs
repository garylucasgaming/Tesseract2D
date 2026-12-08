using Editor.Backend.Graphs;

namespace Editor.Backend.Dialogue;

/// <summary>
/// React-safe descriptions for the dialogue tool. No live <c>NodeGraph</c>,
/// <c>Database</c> or <c>DataComponent</c> instance crosses the command
/// boundary; rows and field values are string tokens matching the database
/// tool's contract.
/// </summary>
public sealed record DialogueListDto(
    string RootPath,
    IReadOnlyList<DialogueGraphSummaryDto> Graphs);

public sealed record DialogueGraphSummaryDto(
    string RelativePath,
    string Name,
    int NodeCount,
    int EdgeCount,
    string DatabaseName,
    string? Issue);

public sealed record DialogueOpenDto(
    GraphDocumentDto Graph,
    IReadOnlyList<GraphIssueDto> Issues);

public sealed record DialogueNodeTypesDto(IReadOnlyList<NodeTypeCatalogDto> NodeTypes);

public sealed record DialogueDatabaseDto(string Name, string TypeName, int RowCount);

public sealed record DialogueDatabasesDto(IReadOnlyList<DialogueDatabaseDto> Databases);

public sealed record DialogueRowDto(string AssetId, string DisplayName);

public sealed record DialogueRowsDto(string DatabaseName, IReadOnlyList<DialogueRowDto> Rows);

public sealed record DialogueFieldValueDto(
    string Name,
    string DisplayName,
    string Kind,
    string TypeName,
    IReadOnlyList<string> AllowedValues,
    string Value);

public sealed record DialogueRowSchemaDto(
    string DatabaseName,
    string AssetId,
    string DisplayName,
    IReadOnlyList<DialogueFieldValueDto> Fields);

public sealed record DialogueSampleDatabaseDto(string DatabaseName, int RowCount, string RelativePath);
