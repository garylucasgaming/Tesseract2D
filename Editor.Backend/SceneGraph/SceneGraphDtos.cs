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
/// <param name="EventPins">
/// Component nodes: one entry per exposed GameEvent property (Phase 4) — the
/// wireable output pins. Target fields carry the serialized triple verbatim;
/// empty when the pin is unwired.
/// </param>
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
    IReadOnlyList<string> ComponentTypeNames,
    IReadOnlyList<SceneGraphEventPinDto>? EventPins = null);

/// <summary>
/// One wireable GameEvent pin on a component node (Phase 4). The triple fields
/// mirror <c>GameEvent.TargetGameObject / TargetComponentTypeName / MethodName</c>
/// as serialized; <see cref="Wired"/> is false while the target id is empty.
/// </summary>
public sealed record SceneGraphEventPinDto(
    string PropertyName,
    string DisplayName,
    string TargetId,
    string TargetComponentTypeName,
    string MethodName,
    bool Wired);

/// <summary>
/// One graph edge. Membership edges (GameObject → its components) are emitted
/// from Phase 1 on; GameEvent edges (Phase 4) run from a component's event pin
/// to the target component node and carry the flattened triple they serialize.
/// <see cref="Status"/> is <c>dangling</c> when the target GameObject or
/// component is no longer in the scene — those edges render dashed instead of
/// being dropped silently.
/// </summary>
public sealed record SceneGraphEdgeDto(
    string From,
    string To,
    string Kind,
    string Label,
    string SourceProperty = "",
    string TargetGameObjectId = "",
    string TargetComponentTypeName = "",
    string MethodName = "",
    string Status = "ok")
{
    public const string MembershipKind = "membership";
    public const string GameEventKind = "gameEvent";
    public const string OkStatus = "ok";
    public const string DanglingStatus = "dangling";
}

/// <summary>
/// One <c>scenegraph.validate</c> finding, mirroring the graph editor's issue
/// shape (severity/code/message + anchor). <see cref="NodeId"/> anchors node and
/// pin badges; <see cref="PropertyName"/> disambiguates the pin
/// (<c>nodeId:propertyName</c> keys on the frontend); <see cref="EdgeId"/> is
/// <c>from-&gt;to#propertyName</c> for edge badges, empty otherwise.
/// </summary>
public sealed record SceneGraphIssueDto(
    string Severity,
    string Code,
    string Message,
    string NodeId,
    string PropertyName = "",
    string EdgeId = "");

/// <summary>Result of <c>scenegraph.validate</c>. Empty issues = healthy graph.</summary>
public sealed record SceneGraphValidateDto(IReadOnlyList<SceneGraphIssueDto> Issues);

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
