namespace Editor.Backend.SceneGraph;

/// <summary>
/// One node of the read-only scene graph projection. Node ids are stable within
/// a scene so the frontend can key layout state by them:
/// <c>go:&lt;entityGuid&gt;</c>, <c>comp:&lt;entityGuid&gt;:&lt;TypeName&gt;</c>
/// (a <c>#&lt;n&gt;</c> suffix disambiguates duplicate component types on one
/// GameObject), <c>system:&lt;FullName&gt;</c>, <c>manager:&lt;FullName&gt;</c>.
/// </summary>
/// <param name="Kind">One of <c>gameObject</c>, <c>component</c>, <c>system</c>, <c>manager</c>.</param>
/// <param name="Name">Display name: GameObject name, component/system/manager short type name.</param>
/// <param name="TypeName">
/// Type passed to <c>property.describe</c>/<c>property.get</c> for field data:
/// GameObject nodes carry <c>Engine.Core.ECS.GameObject</c>, component nodes the
/// component type name from the hierarchy DTO, systems/managers their FullName.
/// </param>
/// <param name="OwnerId">Component nodes: the owning GameObject node id; empty otherwise.</param>
/// <param name="EntityGuid">
/// Entity GUID (GameObject id, "D" format) for layout keying and selection:
/// GameObject nodes their own id, component nodes the owner's, systems/managers empty.
/// </param>
/// <param name="Detail">
/// Kind-specific single-line summary: systems carry the update policy,
/// managers the assembly name; GameObject/component nodes are empty.
/// </param>
/// <param name="ComponentTypeNames">GameObject nodes: attached component type names; empty otherwise.</param>
public sealed record SceneGraphNodeDto(
    string Id,
    string Kind,
    string Name,
    string TypeName,
    string OwnerId,
    string EntityGuid,
    bool IsActive,
    int Depth,
    int Order,
    string Detail,
    IReadOnlyList<string> ComponentTypeNames);

/// <summary>
/// One graph edge. Phase 1 only emits <see cref="MembershipKind"/> edges
/// (GameObject → its components); the GameEvent edge kind arrives in Phase 4.
/// </summary>
public sealed record SceneGraphEdgeDto(
    string From,
    string To,
    string Kind,
    string Label)
{
    public const string MembershipKind = "membership";
    public const string GameEventKind = "gameEvent";
}

/// <summary>
/// Full read-only projection of the active scene. <see cref="Status"/> is set
/// only when no scene is open; then the node/edge lists are empty.
/// </summary>
public sealed record SceneGraphDto(
    string? SceneName,
    string? ScenePath,
    bool IsLoaded,
    string? Status,
    string? SelectedId,
    IReadOnlyList<SceneGraphNodeDto> Nodes,
    IReadOnlyList<SceneGraphEdgeDto> Edges);

/// <summary>
/// Result of <c>scenegraph.get</c>: the node plus the ids the existing
/// <c>property.describe</c>/<c>property.get</c> commands need to lazy-load its
/// fields. <see cref="EntityId"/> is empty for system/manager nodes (no property
/// pipeline exists for scene lifecycle objects) and <see cref="ComponentTypeName"/>
/// is empty there too.
/// </summary>
public sealed record SceneGraphNodeDetailDto(
    string NodeId,
    string EntityId,
    string ComponentTypeName);
