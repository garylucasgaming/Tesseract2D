using Editor.Backend.Scenes;

namespace Editor.Backend.SceneGraph;

/// <summary>
/// Builds the read-only scene graph projection: one node per GameObject
/// (hierarchy DTO), one node per attached component, and one node per scene
/// system/manager (<c>lifecycle.list</c> payload), plus GameObject → component
/// membership edges. The projection is rebuilt per call from the live session —
/// it never caches scene state, so hierarchy/lifecycle edits are reflected on
/// the next <c>scenegraph.list</c> without extra invalidation.
/// </summary>
public sealed class SceneGraphToolService
{
    private const string GameObjectKind = "gameObject";
    private const string ComponentKind = "component";
    private const string SystemKind = "system";
    private const string ManagerKind = "manager";

    /// <summary>TypeName the inspector's GameObject card uses for property reads.</summary>
    private const string GameObjectTypeName = "Engine.Core.ECS.GameObject";

    private readonly EditorSceneSession _session;

    public SceneGraphToolService(EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    public SceneGraphDto List()
    {
        var hierarchy = _session.GetHierarchy();
        if (!hierarchy.IsLoaded)
        {
            return new SceneGraphDto(
                hierarchy.SceneName,
                hierarchy.ScenePath,
                false,
                hierarchy.Status,
                hierarchy.SelectedId,
                Array.Empty<SceneGraphNodeDto>(),
                Array.Empty<SceneGraphEdgeDto>());
        }

        var nodes = new List<SceneGraphNodeDto>();
        var edges = new List<SceneGraphEdgeDto>();

        foreach (var entity in hierarchy.Entities)
        {
            var gameObjectId = GameObjectNodeId(entity.Id);
            nodes.Add(new SceneGraphNodeDto(
                gameObjectId,
                GameObjectKind,
                entity.Name,
                GameObjectTypeName,
                string.Empty,
                entity.Id,
                entity.IsActive,
                entity.Depth,
                entity.Order,
                string.Empty,
                entity.ComponentTypeNames));

            // SceneEntityDto lists short component type names in sorted order;
            // duplicates (two components of the same type on one GameObject) get
            // a "#<n>" id suffix so node ids stay unique per attached instance.
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var componentIndex = 0;
            foreach (var typeName in entity.ComponentTypeNames)
            {
                var seen = counts.TryGetValue(typeName, out var count) ? count : 0;
                counts[typeName] = seen + 1;
                var componentId = ComponentNodeId(entity.Id, typeName, seen);
                nodes.Add(new SceneGraphNodeDto(
                    componentId,
                    ComponentKind,
                    typeName,
                    typeName,
                    gameObjectId,
                    entity.Id,
                    entity.IsActive,
                    entity.Depth,
                    componentIndex,
                    string.Empty,
                    Array.Empty<string>()));
                componentIndex++;

                edges.Add(new SceneGraphEdgeDto(
                    gameObjectId,
                    componentId,
                    SceneGraphEdgeDto.MembershipKind,
                    string.Empty));
            }
        }

        // Scene systems and managers are scene-level objects, not entity data:
        // they carry no entity GUID and no property pipeline, so their node ids
        // key off the registered type's FullName (stable per scene contents).
        // One lifecycle query per projection: ListLifecycle scans the loaded
        // assemblies twice for its "available" lists, so calling it again per
        // loop would double that cost for nothing.
        var lifecycle = _session.ListLifecycle();

        var systemOrder = 0;
        foreach (var system in lifecycle.Systems)
        {
            nodes.Add(new SceneGraphNodeDto(
                $"{SystemKind}:{system.FullName}",
                SystemKind,
                system.Name,
                system.FullName,
                string.Empty,
                string.Empty,
                true,
                0,
                systemOrder,
                system.UpdatePolicy,
                Array.Empty<string>()));
            systemOrder++;
        }

        var managerOrder = 0;
        foreach (var manager in lifecycle.Managers)
        {
            nodes.Add(new SceneGraphNodeDto(
                $"{ManagerKind}:{manager.FullName}",
                ManagerKind,
                manager.Name,
                manager.FullName,
                string.Empty,
                string.Empty,
                true,
                0,
                managerOrder,
                manager.Assembly,
                Array.Empty<string>()));
            managerOrder++;
        }

        return new SceneGraphDto(
            hierarchy.SceneName,
            hierarchy.ScenePath,
            true,
            null,
            hierarchy.SelectedId,
            nodes,
            edges);
    }

    /// <summary>
    /// Resolves one node into the ids the existing property commands need for
    /// lazy field loads. GameObject/component nodes are resolved from the
    /// hierarchy alone — a full projection (and the lifecycle assembly scans it
    /// triggers) is only spent when the id could name a system/manager node.
    /// Unknown node ids are rejected like every other command.
    /// </summary>
    public SceneGraphNodeDetailDto Get(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            throw new ArgumentException("A node id is required.", nameof(nodeId));
        }

        if (nodeId.StartsWith(GameObjectPrefix, StringComparison.Ordinal))
        {
            var entityGuid = nodeId[GameObjectPrefix.Length..];
            if (TryGetHierarchyEntity(entityGuid, out _))
            {
                return new SceneGraphNodeDetailDto(nodeId, entityGuid, GameObjectTypeName);
            }
        }
        else if (nodeId.StartsWith(ComponentPrefix, StringComparison.Ordinal)
                 && ParseComponentNodeId(nodeId) is { } parsed
                 && TryGetHierarchyEntity(parsed.EntityGuid, out var owner)
                 && owner.ComponentTypeNames.Any(name =>
                     string.Equals(name, parsed.TypeName, StringComparison.OrdinalIgnoreCase)))
        {
            return new SceneGraphNodeDetailDto(nodeId, parsed.EntityGuid, parsed.TypeName);
        }
        else if (nodeId.StartsWith($"{SystemKind}:", StringComparison.Ordinal)
                 || nodeId.StartsWith($"{ManagerKind}:", StringComparison.Ordinal))
        {
            var node = List().Nodes.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, nodeId, StringComparison.Ordinal));
            if (node is not null)
            {
                return new SceneGraphNodeDetailDto(node.Id, string.Empty, string.Empty);
            }
        }

        throw new InvalidOperationException($"Unknown scene graph node '{nodeId}'.");
    }

    private const string GameObjectPrefix = "go:";
    private const string ComponentPrefix = "comp:";

    private bool TryGetHierarchyEntity(string entityGuid, out SceneEntityDto entity)
    {
        entity = Guid.TryParse(entityGuid, out _)
            ? _session.GetHierarchy().Entities.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, entityGuid, StringComparison.OrdinalIgnoreCase))
            : null;
        return entity is not null;
    }

    /// <summary>
    /// Component node ids look like <c>comp:&lt;guid&gt;:&lt;TypeName&gt;</c>,
    /// optionally suffixed <c>#&lt;n&gt;</c> when one GameObject carries two
    /// components whose short type names collide. Returns the entity GUID and
    /// the property-command type name, or null for a malformed id.
    /// </summary>
    private static (string EntityGuid, string TypeName)? ParseComponentNodeId(string nodeId)
    {
        var rest = nodeId[ComponentPrefix.Length..];
        var separator = rest.IndexOf(':');
        if (separator <= 0)
        {
            return null;
        }

        var entityGuid = rest[..separator];
        var typeName = rest[(separator + 1)..];
        var duplicateSuffix = typeName.IndexOf('#', StringComparison.Ordinal);
        if (duplicateSuffix >= 0)
        {
            typeName = typeName[..duplicateSuffix];
        }

        return string.IsNullOrWhiteSpace(typeName)
            ? null
            : (entityGuid, typeName);
    }

    private static string GameObjectNodeId(string entityGuid) => $"go:{entityGuid}";

    private static string ComponentNodeId(string entityGuid, string typeName, int duplicateIndex)
    {
        var id = $"comp:{entityGuid}:{typeName}";
        return duplicateIndex > 0 ? $"{id}#{duplicateIndex}" : id;
    }
}
