using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

public class ToolWindowOwnerWiringTests
{
    [Fact]
    public void ShellHandleGettersReturnTheShellHandleBeforeTheEditorActivates()
    {
        var state = new ViewportRenderState();
        var coordinator = new ViewportWindowCoordinator(state);

        Assert.False(TryGetShellHandle(state).Found);
        Assert.False(TryGetShellHandle(coordinator).Found);

        state.SetShellHandle(new IntPtr(1234));

        var fromState = TryGetShellHandle(state);
        var fromCoordinator = TryGetShellHandle(coordinator);
        Assert.True(fromState.Found);
        Assert.Equal(new IntPtr(1234), fromState.Handle);
        Assert.True(fromCoordinator.Found);
        Assert.Equal(new IntPtr(1234), fromCoordinator.Handle);
        Assert.False(state.TryGetWindowHandles(out _, out _));
    }

    [Fact]
    public void ProgramWiresCoordinatorShellHandleIntoTheToolWindowManager()
    {
        var source = RepoSource("Engine.Frontend", "Program.cs");

        Assert.Contains("new ViewportWindowCoordinator(state, frameHub, forwardedViewportInput)", source, StringComparison.Ordinal);
        Assert.Contains("new ToolWindowManager(", source, StringComparison.Ordinal);
        Assert.Contains("coordinator.TryGetShellHandle", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewportAttachesAsAShellChildInsteadOfFightingToolWindowZOrder()
    {
        // Real reparenting needs live Win32 windows, so this is a source
        // contract: the viewport becomes a child of the shell (Win32 moves and
        // clips it with the editor), and the old activation-driven z-order
        // shuffle is gone.
        var game = RepoSource("Engine.Frontend", "Viewport", "FrontendGame.cs");
        var program = RepoSource("Engine.Frontend", "Program.cs");
        var coordinator = RepoSource("Engine.Frontend", "Viewport", "ViewportWindowCoordinator.cs");
        var interop = RepoSource("Engine.Frontend", "Interop", "Win32Window.cs");

        Assert.Contains("EnsureViewportAttached", game, StringComparison.Ordinal);
        Assert.Contains("Win32Window.TryAttachAsChild(viewportHandle, shellHandle, out var failure)", game, StringComparison.Ordinal);
        Assert.Contains("Win32Window.MoveChildClientTo(", game, StringComparison.Ordinal);
        Assert.Contains("AlignThreadDpiAwarenessToWindow", program, StringComparison.Ordinal);
        Assert.Contains("private static extern IntPtr SetThreadDpiAwarenessContextImpl(IntPtr context)", interop, StringComparison.Ordinal);
        Assert.DoesNotContain("viewportActivated", game, StringComparison.Ordinal);
        Assert.DoesNotContain("RaiseToolsAboveViewport", program, StringComparison.Ordinal);
        Assert.DoesNotContain("SetOwner(viewportHandle, shellHandle)", coordinator, StringComparison.Ordinal);
        Assert.Contains("public static bool AttachAsChild(IntPtr child, IntPtr parent)", interop, StringComparison.Ordinal);
        Assert.Contains("private static extern IntPtr SetParentImpl(IntPtr hWndChild, IntPtr hWndNewParent)", interop, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepBelowIgnoresFakeSurfacesAndUnknownHandles()
    {
        // Fakes report IntPtr.Zero handles and the coordinator has no viewport
        // yet, so the manager must treat both as no-ops.
        var manager = RepoSource("Engine.Frontend", "Shell", "ToolWindowManager.cs");
        Assert.Contains(".Where(handle => handle != IntPtr.Zero)", manager, StringComparison.Ordinal);
        Assert.Contains("if (handles.Count == 0 || windowHandle == IntPtr.Zero)", manager, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolWindowManagerForwardsTheOwnerProviderToTheDefaultPhotinoFactory()
    {
        var source = RepoSource("Engine.Frontend", "Shell", "ToolWindowManager.cs");

        Assert.Contains("Func<IntPtr>? ownerHandleProvider = null", source, StringComparison.Ordinal);
        Assert.Contains("new PhotinoToolWindowFactory(options, ownerHandleProvider)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PhotinoFactorySetsTheNativeOwnerWithoutTopmostOrForcedFocus()
    {
        var source = RepoSource("Engine.Frontend", "Shell", "PhotinoToolWindowFactory.cs");

        Assert.Contains("WindowCreated", source, StringComparison.Ordinal);
        Assert.Contains("engine.frontend.interop", source.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Contains("Win32Window.SetOwner", source, StringComparison.Ordinal);
        Assert.Contains("ownerHandleProvider", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Topmost", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SetForegroundWindow", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SetFocus", source, StringComparison.Ordinal);
    }

    private static (bool Found, IntPtr Handle) TryGetShellHandle(object target)
    {
        var method = target.GetType().GetMethod("TryGetShellHandle");
        Assert.NotNull(method);

        var arguments = new object?[] { IntPtr.Zero };
        var found = (bool)method!.Invoke(target, arguments)!;
        return (found, (IntPtr)arguments[0]!);
    }

    private static string RepoSource(params string[] segments)
        => File.ReadAllText(Path.Combine([RepositoryRoot, .. segments]));

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
                root = root.Parent;

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
