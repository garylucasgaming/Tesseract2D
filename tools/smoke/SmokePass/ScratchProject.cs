namespace SmokePass;

/// <summary>
/// Copies a saved project into a scratch directory before the host boots,
/// so the smoke pass never writes into the saved projects
/// (AGENTS.md rule 6). Nothing is excluded: the copy stays byte-identical
/// to the original so the boot sees exactly what the editor saved.
/// </summary>
internal static class ScratchProject
{
    public static string Copy(string projectRoot, string? scratchOverride)
    {
        var source = Path.GetFullPath(projectRoot);
        if(!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Project root not found: '{source}'.");

        var scratch = scratchOverride is { Length: > 0 }
            ? Path.GetFullPath(scratchOverride)
            : DefaultScratchPath(source);

        // The scratch directory is owned by this run: an existing copy is
        // stale, so replace it outright instead of mixing files.
        if(Directory.Exists(scratch))
            Directory.Delete(scratch, recursive: true);

        Directory.CreateDirectory(scratch);
        CopyDirectory(source, scratch);
        return scratch;
    }

    private static string DefaultScratchPath(string source)
    {
        var projectName = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        var timeStamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        return Path.Combine(
            Directory.GetCurrentDirectory(),
            "artifacts",
            "smoke-scratch",
            $"{projectName}-{timeStamp}");
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach(var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach(var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            File.Copy(file, target, overwrite: true);
        }
    }
}
