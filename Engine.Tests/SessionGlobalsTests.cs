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
}
