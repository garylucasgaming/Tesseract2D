using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

// SessionGlobals.GlobalStateOrThrow: the loud convenience accessor fails with
// an exception naming the fix until a host wires GlobalState; the nullable
// property itself stays the host-wiring surface.
public class SessionGlobalsTests
{
    [Fact]
    public void GlobalStateOrThrowFailsLoudlyUntilWired()
    {
        var session = new SessionGlobals();

        var exception = Assert.Throws<InvalidOperationException>(
            () => _ = session.GlobalStateOrThrow);
        Assert.Contains("host must wire GlobalState", exception.Message);
    }

    [Fact]
    public void GlobalStateOrThrowReturnsTheWiredStore()
    {
        var session = new SessionGlobals();
        var store = new GlobalStateStore();
        session.GlobalState = store;

        Assert.Same(store, session.GlobalStateOrThrow);
    }

    [Fact]
    public void HostSeamIsNullWithoutAHost()
    {
        // "No host" behavior is an explicit null: a session created outside a
        // host (editor tooling, bare tests) reports null rather than throwing.
        var session = new SessionGlobals();
        Assert.Null(session.Host);
    }

    [Fact]
    public void HeadlessGameHostWiresItselfIntoTheSession()
    {
        var fixtureRoot = System.IO.Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        var host = new GameHost(context, session, new NullFrameRenderer());
        try
        {
            Assert.Same(host, session.Host);
        }
        finally
        {
            host.Shutdown();
        }
    }

    [Fact]
    public void CompatibilitySessionDoesNotRegisterOnTheInputFacade()
    {
        // The lazy SessionGlobals.Current fallback can initialize after a real
        // host session registered itself. It must never hijack the static Input
        // façade with a manager no one updates.
        Input.ClearRegistration();
        try
        {
            var compatibility = SessionGlobals.CreateCompatibilitySession();
            Assert.NotNull(compatibility);
            Assert.Null(Input.Current);
        }
        finally
        {
            Input.ClearRegistration();
        }
    }

    [Fact]
    public void RealSessionRegistrationSurvivesGlobalsCurrentAssignment()
    {
        Input.ClearRegistration();
        try
        {
            var source = new NullInputSource();
            var session = new SessionGlobals(new EngineContext(), source);
            Globals.Current = session;
            Assert.Same(session.InputManager, Input.Current);
        }
        finally
        {
            Input.ClearRegistration();
        }
    }
}
