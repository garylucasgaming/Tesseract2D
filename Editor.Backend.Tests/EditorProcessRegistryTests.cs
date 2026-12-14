using System.Diagnostics;
using Editor.Backend.Processes;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the exit-time child-process registry: registered,
/// editor-owned processes are killed with their whole tree on exit; unregistered
/// and deliberately detached (user-facing) spawns are not; an exited or
/// disposed process never breaks the shutdown pass.
/// </summary>
public sealed class EditorProcessRegistryTests
{
    [Fact]
    public void KillAllOnExitKillsRegisteredProcessTree()
    {
        if (!OperatingSystem.IsWindows())
            return;

        EditorProcessRegistry.KillAllOnExit();
        using var process = SpawnLingerer();
        EditorProcessRegistry.Register(process, "test lingerer");

        var killed = EditorProcessRegistry.KillAllOnExit();

        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(5)));
        Assert.True(killed >= 1);
        Assert.Equal(0, EditorProcessRegistry.RegisteredCount);
    }

    [Fact]
    public void UnregisterPreventsKillOnExit()
    {
        if (!OperatingSystem.IsWindows())
            return;

        EditorProcessRegistry.KillAllOnExit();
        var process = SpawnLingerer();
        try
        {
            EditorProcessRegistry.Register(process, "test lingerer");
            EditorProcessRegistry.Unregister(process);

            var killed = EditorProcessRegistry.KillAllOnExit();

            Assert.False(process.HasExited);
            Assert.Equal(0, EditorProcessRegistry.RegisteredCount);
        }
        finally
        {
            TryKill(process);
        }
    }

    [Fact]
    public void ExitedProcessesAreSkippedSilently()
    {
        if (!OperatingSystem.IsWindows())
            return;

        EditorProcessRegistry.KillAllOnExit();
        using var process = SpawnExiter();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(5)));
        EditorProcessRegistry.Register(process, "test exiter");

        var killed = EditorProcessRegistry.KillAllOnExit();

        Assert.Equal(0, killed);
        Assert.Equal(0, EditorProcessRegistry.RegisteredCount);
    }

    [Fact]
    public void DetachedProcessesAreNotKilled()
    {
        if (!OperatingSystem.IsWindows())
            return;

        EditorProcessRegistry.KillAllOnExit();
        var process = SpawnLingerer();
        try
        {
            EditorProcessRegistry.RegisterDetached(process, "test detached");

            EditorProcessRegistry.KillAllOnExit();

            Assert.False(process.HasExited);
            Assert.Equal(0, EditorProcessRegistry.RegisteredCount);
        }
        finally
        {
            TryKill(process);
        }
    }

    private static Process SpawnLingerer()
        => Spawn("cmd.exe", "/c ping -n 30 127.0.0.1");

    private static Process SpawnExiter()
        => Spawn("cmd.exe", "/c exit 0");

    private static Process Spawn(string fileName, string arguments)
    {
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        Assert.NotNull(process);
        return process;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already gone.
        }
    }
}
