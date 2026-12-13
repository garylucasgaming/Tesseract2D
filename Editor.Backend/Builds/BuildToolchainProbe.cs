using System.Runtime.InteropServices;

namespace Editor.Backend.Builds;

/// <summary>
/// Answers whether a build target's external toolchain is installed. The Build
/// tool combines this with the manifest's platform selection: a target is
/// offered (and buildable) only when the platform is enabled AND the toolchain
/// is present. Probes are consulted by build.targets.list, so they must be
/// cheap and never throw.
/// </summary>
public interface IBuildToolchainProbe
{
    /// <returns>null when the toolchain is present, otherwise a human-readable
    /// reason why the target cannot currently be built.</returns>
    string? GetUnavailableReason(string targetId);
}

/// <summary>
/// Default probe. DesktopGL needs no workload and web needs nothing beyond the
/// .NET SDK that ships net8.0-browser (KniWebTfm is a plain MSBuild property).
/// Android's canonical net8.0 band is verified by looking for the matching
/// Microsoft.Android.Sdk workload pack: the workload manifest can claim android
/// is installed (e.g. VS-sourced) while the pack for the running SDK's band is
/// missing, which fails the build with NETSDK1147 — so the pack directory is the
/// source of truth, not dotnet workload list.
/// </summary>
public sealed class DotnetBuildToolchainProbe : IBuildToolchainProbe
{
    // Microsoft.Android.Sdk pack majors by .NET band (verified against the
    // installed packs): net8.0 → 34.x, net9.0 → 35.x, net10.0 → 36.x,
    // net11.0 → 37.x. Bump when the canonical Engine.Android band moves.
    private const string AndroidSdkPackName = "Microsoft.Android.Sdk.Windows";
    private const string AndroidNet8PackMajor = "34.";

    private static readonly Lazy<string?> AndroidReason = new(
        ProbeAndroidWorkload, LazyThreadSafetyMode.ExecutionAndPublication);

    public string? GetUnavailableReason(string targetId)
    {
        if (string.Equals(targetId, BuildTargets.Android, StringComparison.OrdinalIgnoreCase))
        {
            return AndroidReason.Value;
        }

        // desktopgl needs no workload; web needs no extra workload.
        return null;
    }

    private static string? ProbeAndroidWorkload()
    {
        try
        {
            var dotnetRoot = GetDotnetRoot();
            if (dotnetRoot is null)
            {
                return "The .NET installation could not be located; cannot verify the .NET Android workload.";
            }

            var packs = Path.Combine(dotnetRoot, "packs", AndroidSdkPackName);
            if (!Directory.Exists(packs))
            {
                return $"No '{AndroidSdkPackName}' workload packs were found under '{dotnetRoot}\\packs'. Install the android workload (dotnet workload install android).";
            }

            var hasNet8Band = Directory
                .EnumerateDirectories(packs)
                .Any(directory => Path.GetFileName(directory)
                    .StartsWith(AndroidNet8PackMajor, StringComparison.Ordinal));
            if (!hasNet8Band)
            {
                return $"'{AndroidSdkPackName}' packs were found but none for the net8.0 band (expected a {AndroidNet8PackMajor}x pack); the canonical net8.0-android build would fail with NETSDK1147. Install the matching workload (dotnet workload install android).";
            }

            return null;
        }
        catch (Exception ex)
        {
            return $"The .NET Android workload could not be probed: {ex.Message}";
        }
    }

    /// <summary>
    /// Resolves the dotnet root from the runtime the editor itself runs on:
    /// &lt;root&gt;\shared\Microsoft.NETCore.App\&lt;version&gt;\ is three levels
    /// below the root.
    /// </summary>
    private static string? GetDotnetRoot()
    {
        var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        if (string.IsNullOrWhiteSpace(runtimeDirectory))
        {
            return null;
        }

        var directory = new DirectoryInfo(Path.TrimEndingDirectorySeparator(runtimeDirectory));
        return directory.Parent?.Parent?.Parent?.FullName;
    }
}
