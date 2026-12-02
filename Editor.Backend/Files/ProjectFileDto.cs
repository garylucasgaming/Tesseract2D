namespace Editor.Backend.Files;

/// <summary>
/// DTO-only view of a project entry. <see cref="Path"/> is always relative to
/// the open project root with forward slashes; no live filesystem object crosses
/// the command boundary.
/// </summary>
public sealed record ProjectFileDto(
    string Path,
    string Name,
    string Kind,
    string ContentRoot);

/// <summary>
/// One directory listing from the project browser. Paths are project-relative;
/// the absolute project root is never serialized to the webview.
/// </summary>
public sealed record ProjectFileListDto(
    string RelativePath,
    IReadOnlyList<ProjectFileDto> Entries);

/// <summary>
/// Result of a folder/file mutation. Reports the DTO path, kind, content-root
/// classification and a short human-readable message.
/// </summary>
public sealed record ProjectFileMutationDto(
    string Path,
    string Kind,
    string ContentRoot,
    string Message);

/// <summary>
/// A captured shell-launch intent. The backend never launches a process directly
/// in tests; callers inject a seam that records or performs the request.
/// </summary>
public sealed record ProcessLaunchRequest(
    string FileName,
    string Arguments,
    bool UseShellExecute);

/// <summary>
/// Alpha asset preview for one project file: <see cref="Kind"/> is
/// <c>image</c> (data-URL in <see cref="Content"/>), <c>text</c> (file text in
/// <see cref="Content"/>), or <c>unsupported</c>. <see cref="Issue"/> carries a
/// short reason when the preview could not be produced, and
/// <see cref="Note"/> a non-blocking limitation.
/// </summary>
public sealed record FilePreviewDto(
    string Path,
    string Kind,
    string? Content,
    string? Issue,
    string? Note);
