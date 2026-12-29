using System;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Marks a method as a server RPC: only the server ever executes the body.
    /// A client calling it sends an <c>RpcRequest</c> to the server, which runs
    /// its validation hooks and then executes the method locally. Marker only —
    /// all dispatch logic lives in <c>Engine.Networking.Rpc.RpcSystem</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
    public class ServerRpcAttribute : Attribute
    {
    }

    /// <summary>
    /// Marks a method as a client RPC: only the server may broadcast it, and
    /// every connected client (including the host's loopback client) executes
    /// the body locally. A client calling it is rejected with a diagnostic.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
    public class ClientRpcAttribute : Attribute
    {
    }

    /// <summary>
    /// Marks a method as a targeted RPC: the server sends it to exactly one
    /// connection (the API takes the <c>TransportConnectionId</c>) and only
    /// that client executes the body. Server-origin only — clients have no one
    /// to target and are rejected.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
    public class TargetRpcAttribute : Attribute
    {
    }
}
