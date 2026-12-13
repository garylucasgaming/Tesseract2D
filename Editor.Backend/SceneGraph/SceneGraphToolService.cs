using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Backend.Properties;
using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.Runtime;

namespace Editor.Backend.SceneGraph;

/// <summary>
/// Builds the read-only scene graph projection: one node per GameObject
/// (hierarchy DTO), one node per attached component, and one node per scene
/// system/manager (<c>lifecycle.list</c> payload), plus GameObject → component
/// membership edges and — Phase 4 — GameEvent pins and edges. The projection is
/// rebuilt per call from the live session — it never caches scene state, so
/// hierarchy/lifecycle edits are reflected on the next <c>scenegraph.list</c>
/// without extra invalidation.
/// </summary>
public sealed class SceneGraphToolService
{
    private const string GameObjectKind = "gameObject";
    private const string ComponentKind = "component";
    private const string SystemKind = "system";
    private const string ManagerKind = "manager";
    private const string ErrorSeverity = "error";
    private const string WarningSeverity = "warning";

    /// <summary>TypeName the inspector's GameObject card uses for property reads.</summary>
    private const string GameObjectTypeName = "Engine.Core.ECS.GameObject";

    private readonly EditorSceneSession _session;
    private readonly PropertySchemaService? _properties;

    public SceneGraphToolService(EditorSceneSession session, PropertySchemaService? properties = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _properties = properties;
    }

    /// <summary>
    /// One GameEvent pin fact: the owning component node plus the triple read
    /// from the live component. Shared by <see cref="List"/> (pins + edges) and
    /// <see cref="Validate"/> (dangling/warning checks) so both agree.
    /// </summary>
    private sealed record EventPinFact(
        string SourceNodeId,
        string SourceEntityGuid,
        string SourceComponentTypeName,
        string PropertyName,
        string DisplayName,
        string TargetId,
        string TargetComponentTypeName,
        string MethodName,
        bool Wired);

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

        // Phase 4: one pin per exposed GameEvent property and one gameEvent edge
        // per wired triple. Collected once — Validate reuses the same facts.
        var eventFacts = CollectGameEventFacts(hierarchy.Entities);
        var pinsByNode = new Dictionary<string, List<EventPinFact>>(StringComparer.Ordinal);
        foreach (var fact in eventFacts)
        {
            if (!pinsByNode.TryGetValue(fact.SourceNodeId, out var list))
            {
                list = new List<EventPinFact>();
                pinsByNode[fact.SourceNodeId] = list;
            }
            list.Add(fact);
        }

        var entitiesById = new Dictionary<string, SceneEntityDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in hierarchy.Entities)
        {
            entitiesById[entity.Id] = entity;
        }

        // Direct child counts keyed by entity id — one pass feeds the
        // GameObject nodes' ChildCount (the collapsed-branch chip on the
        // frontend) without a recount per node.
        var childCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in hierarchy.Entities)
        {
            if (!string.IsNullOrEmpty(entity.ParentId))
            {
                childCounts[entity.ParentId] = (childCounts.TryGetValue(entity.ParentId, out var count) ? count : 0) + 1;
            }
        }

        foreach (var entity in hierarchy.Entities)
        {
            var gameObjectId = GameObjectNodeId(entity.Id);
            var parentEntityId = entity.ParentId ?? string.Empty;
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
                entity.ComponentTypeNames,
                EventPins: null,
                ParentId: string.IsNullOrEmpty(parentEntityId) ? string.Empty : GameObjectNodeId(parentEntityId),
                ChildCount: childCounts.TryGetValue(entity.Id, out var childCount) ? childCount : 0));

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
                pinsByNode.TryGetValue(componentId, out var pinFacts);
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
                    Array.Empty<string>(),
                    pinFacts?.Select(ToPinDto).ToArray() ?? Array.Empty<SceneGraphEventPinDto>()));
                componentIndex++;

                edges.Add(new SceneGraphEdgeDto(
                    gameObjectId,
                    componentId,
                    SceneGraphEdgeDto.MembershipKind,
                    string.Empty));
            }
        }

        // GameEvent edges (Phase 4): from the owning component's event pin to
        // the target component node, labeled with the method name. Triples that
        // point off-canvas (removed GameObject/component) still emit, flagged
        // dangling so the frontend renders them dashed instead of dropping them.
        foreach (var fact in eventFacts)
        {
            if (!fact.Wired) continue;
            var (targetNodeId, issueCode) = ResolveTargetComponentNodeId(fact, entitiesById);
            edges.Add(new SceneGraphEdgeDto(
                fact.SourceNodeId,
                targetNodeId,
                SceneGraphEdgeDto.GameEventKind,
                fact.MethodName,
                fact.PropertyName,
                fact.TargetId,
                fact.TargetComponentTypeName,
                fact.MethodName,
                issueCode is null ? SceneGraphEdgeDto.OkStatus : SceneGraphEdgeDto.DanglingStatus));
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
    /// Read-only validation of the active scene graph (Phase 4). One pass over
    /// the already-projected data plus the hierarchy reads the projection uses.
    /// Method existence reuses the <c>PropertySchemaService</c> GameEvent
    /// cascade (the inspector's declared zero-arg <c>void</c> list) — still a
    /// reflection-backed scan, but the same one the inspector pays, cached per
    /// target type within the call. Facts:
    /// duplicate GameObject names, orphan entities the hierarchy cannot reach
    /// (anchored to their closest reachable ancestor), and per wired triple —
    /// missing target GameObject/component, case drift against the runtime's
    /// case-sensitive matching (never binds), a method outside the editor's
    /// declared zero-arg <c>void</c> list (known inherited-method drift),
    /// full-name component keys, and partially wired triples the runtime
    /// silently no-ops.
    /// </summary>
    public SceneGraphValidateDto Validate()
    {
        var hierarchy = _session.GetHierarchy();
        if (!hierarchy.IsLoaded)
        {
            return new SceneGraphValidateDto(Array.Empty<SceneGraphIssueDto>());
        }

        var issues = new List<SceneGraphIssueDto>();

        foreach (var group in hierarchy.Entities
                     .GroupBy(entity => entity.Name, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            foreach (var entity in group)
            {
                issues.Add(new SceneGraphIssueDto(
                    WarningSeverity,
                    "duplicateGameObjectName",
                    $"'{group.Key}' is used by {group.Count()} GameObjects — serialized references key entity GUIDs, but the hierarchy and event-target dropdowns name entities.",
                    GameObjectNodeId(entity.Id)));
            }
        }

        // Orphan components: live entities the hierarchy DTO cannot reach (a
        // parent chain broken out-of-band). Their components have no canvas
        // node, so nothing on the graph shows or edits them.
        var liveEntities = new Dictionary<string, Engine.Core.ECS.GameObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in _session.RequireActiveScene().Entities.GetSerializableEntities())
        {
            if (candidate is not null)
            {
                liveEntities.TryAdd(candidate.Id.ToString("D"), candidate);
            }
        }

        var reachableIds = hierarchy.Entities.Select(entity => entity.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reachableNodeIds = reachableIds.Select(GameObjectNodeId).ToHashSet(StringComparer.Ordinal);
        foreach (var orphanPair in liveEntities.Where(pair => !reachableIds.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var orphan = orphanPair.Value;
            // Anchor the finding to the closest REACHABLE ancestor so the
            // badge renders on a real card (the orphan itself has none).
            string anchorNodeId = GameObjectNodeId(orphanPair.Key);
            var anchorVisited = new HashSet<string>(StringComparer.Ordinal);
            var ancestor = orphan.Parent;
            while (ancestor is not null && anchorVisited.Add(ancestor.Id.ToString("D")))
            {
                if (reachableNodeIds.Contains(GameObjectNodeId(ancestor.Id.ToString("D"))))
                {
                    anchorNodeId = GameObjectNodeId(ancestor.Id.ToString("D"));
                    break;
                }
                ancestor = ancestor.Parent;
            }

            issues.Add(new SceneGraphIssueDto(
                ErrorSeverity,
                "orphanComponent",
                $"'{orphan.Name}' ({orphanPair.Key}) is not reachable from the hierarchy — its {orphan.Components.Count} component(s) have no node on the graph.",
                anchorNodeId));
        }

        var entitiesById = new Dictionary<string, SceneEntityDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in hierarchy.Entities)
        {
            entitiesById[entity.Id] = entity;
        }

        var facts = CollectGameEventFacts(hierarchy.Entities);
        // L2: the method list depends only on the target component type, so
        // one lookup per DISTINCT type per validate call instead of one
        // reflective scan per wired fact.
        var choicesCache = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var fact in facts)
        {
            if (!fact.Wired)
            {
                continue;
            }

            var (targetNodeId, issueCode) = ResolveTargetComponentNodeId(fact, entitiesById);
            var edgeId = $"{fact.SourceNodeId}->{targetNodeId}#{fact.PropertyName}";

            if (issueCode == "danglingTarget")
            {
                issues.Add(new SceneGraphIssueDto(
                    ErrorSeverity,
                    issueCode,
                    $"Event '{fact.PropertyName}' targets GameObject '{fact.TargetId}', which is not in the scene (removed?) — invoking it silently no-ops.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
                continue;
            }

            if (issueCode == "danglingComponent")
            {
                issues.Add(new SceneGraphIssueDto(
                    ErrorSeverity,
                    issueCode,
                    $"Event '{fact.PropertyName}' targets component '{fact.TargetComponentTypeName}' on '{fact.TargetId}', which no longer carries it — invoking it silently no-ops.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
                continue;
            }

            if (issueCode == "caseDriftComponent")
            {
                issues.Add(new SceneGraphIssueDto(
                    ErrorSeverity,
                    issueCode,
                    $"Event '{fact.PropertyName}' targets component '{fact.TargetComponentTypeName}', whose spelling only matches case-insensitively. The runtime lookup is case-sensitive, so this event can never fire — re-wire with the exact type name.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
                continue;
            }

            // Known pitfall (docs/10): the editor's method list is declared-only
            // zero-arg void while the runtime binds inherited methods too. A
            // method outside the list still gets a warning, not an error.
            if (fact.TargetComponentTypeName.Length == 0 || fact.MethodName.Length == 0)
            {
                issues.Add(new SceneGraphIssueDto(
                    WarningSeverity,
                    "partialWire",
                    $"Event '{fact.PropertyName}' is partially wired (component '{fact.TargetComponentTypeName}', method '{fact.MethodName}') — the runtime invoke no-ops until both are set.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
                continue;
            }

            if (!choicesCache.TryGetValue(fact.TargetComponentTypeName, out var choices))
            {
                choices = GameEventMethodChoices(fact);
                choicesCache[fact.TargetComponentTypeName] = choices;
            }
            if (choices.Contains(fact.MethodName, StringComparer.Ordinal))
            {
                // Exact, declared, zero-arg void — the runtime binds it.
            }
            else if (choices.Contains(fact.MethodName, StringComparer.OrdinalIgnoreCase))
            {
                // Known pitfall (docs/10): GetMethod is case-sensitive
                // (GameEvent.cs:58-64), so a spelling that only matches
                // case-insensitively can never bind.
                issues.Add(new SceneGraphIssueDto(
                    ErrorSeverity,
                    "caseDriftMethod",
                    $"Event '{fact.PropertyName}' calls '{fact.MethodName}', whose spelling only matches case-insensitively. Method binding is case-sensitive, so this event can never fire — re-wire with the exact method name.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
            }
            else
            {
                // Known pitfall (docs/10): the editor's method list is
                // declared-only zero-arg void while the runtime binds inherited
                // methods too. A method outside the list still gets a warning,
                // not an error.
                issues.Add(new SceneGraphIssueDto(
                    WarningSeverity,
                    "unknownMethod",
                    $"Event '{fact.PropertyName}' calls '{fact.MethodName}', which is not a declared zero-arg void method on '{fact.TargetComponentTypeName}'. The runtime also binds inherited methods, so this may still invoke — but it binds case-sensitively, and names with parameters or a return value never bind.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
            }

            if (fact.TargetComponentTypeName.Contains('.', StringComparison.Ordinal))
            {
                issues.Add(new SceneGraphIssueDto(
                    WarningSeverity,
                    "fullNameComponent",
                    $"Event '{fact.PropertyName}' stores the full name '{fact.TargetComponentTypeName}'. The runtime matches the full or short name exactly (case-sensitive), but the hierarchy and event dropdowns key short names.",
                    fact.SourceNodeId,
                    fact.PropertyName,
                    edgeId));
            }
        }

        return new SceneGraphValidateDto(issues);
    }

    private static SceneGraphEventPinDto ToPinDto(EventPinFact fact)
        => new(
            fact.PropertyName,
            fact.DisplayName,
            fact.TargetId,
            fact.TargetComponentTypeName,
            fact.MethodName,
            fact.Wired);

    /// <summary>
    /// Reads every exposed GameEvent property on every attached component of
    /// <paramref name="entities"/> from the live components. Types are described
    /// through <see cref="PropertySchemaService.GetSchema"/> — the exact surface
    /// <c>property.describe</c> uses — with one schema fetch per distinct type;
    /// values go through <see cref="PropertySchemaService.GetValue"/>, which
    /// also derives the inspector's method-choice list per GameEvent value (a
    /// reflection-backed scan, same as every property.get the inspector pays).
    /// No new property pipeline. Duplicate types on one GameObject (the
    /// <c>#n</c> node ids) all bind the first instance, matching how every
    /// property command resolves them.
    /// </summary>
    private List<EventPinFact> CollectGameEventFacts(IReadOnlyList<SceneEntityDto> entities)
    {
        var facts = new List<EventPinFact>();
        if (_properties is null)
        {
            return facts;
        }

        var schemaCache = new Dictionary<string, IReadOnlyList<PropertyFieldDto>>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var typeName in entity.ComponentTypeNames)
            {
                var seen = counts.TryGetValue(typeName, out var count) ? count : 0;
                counts[typeName] = seen + 1;

                if (!schemaCache.TryGetValue(typeName, out var eventFields))
                {
                    eventFields = GameEventFields(typeName);
                    schemaCache[typeName] = eventFields;
                }

                if (eventFields.Count == 0)
                {
                    continue;
                }

                var sourceNodeId = ComponentNodeId(entity.Id, typeName, seen);
                var component = _session.TryGetComponent(entity.Id, typeName, out var live)
                    ? live
                    : null;
                foreach (var field in eventFields)
                {
                    var token = component is null
                        ? string.Empty
                        : _properties.GetValue(component, field.Name)?.Value ?? string.Empty;
                    var parts = token.Split('|');
                    var targetId = parts.Length > 0 ? parts[0].Trim() : string.Empty;
                    var targetComponentTypeName = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                    var methodName = parts.Length > 2 ? parts[2].Trim() : string.Empty;
                    var wired = Guid.TryParse(targetId, out var targetGuid) && targetGuid != Guid.Empty;
                    facts.Add(new EventPinFact(
                        sourceNodeId,
                        entity.Id,
                        typeName,
                        field.Name,
                        field.DisplayName,
                        targetId,
                        targetComponentTypeName,
                        methodName,
                        wired));
                }
            }
        }

        return facts;
    }

    /// <summary>
    /// The GameEvent fields of one component type, from the shared schema
    /// service. A type the schema service cannot resolve contributes no pins —
    /// the projection must never fail on it.
    /// </summary>
    private IReadOnlyList<PropertyFieldDto> GameEventFields(string typeName)
    {
        if (_properties is null)
        {
            return Array.Empty<PropertyFieldDto>();
        }

        try
        {
            return _properties.GetSchema(typeName).Fields
                .Where(field => field.Kind == PropertySchemaKinds.GameEvent && field.Browsable)
                .ToArray();
        }
        catch (InvalidOperationException)
        {
            return Array.Empty<PropertyFieldDto>();
        }
    }

    /// <summary>
    /// Resolves a wired triple's target component node id. Candidate lookup
    /// goes through <c>EditorSceneSession.TryGetComponent</c>, which matches
    /// short or full names case-INsensitively — deliberately wider than
    /// <c>GameEvent.Invoke</c>, whose comparisons are case-sensitive plain
    /// <c>==</c> (<c>GameEvent.cs:52-53</c>). A triple that only matches
    /// case-insensitively therefore resolves to a node here but can never bind
    /// at runtime, and is reported as <c>caseDriftComponent</c>. Returns the
    /// best-effort node id plus null when healthy, or the failing issue code
    /// otherwise.
    /// </summary>
    private (string TargetNodeId, string? IssueCode) ResolveTargetComponentNodeId(
        EventPinFact fact,
        Dictionary<string, SceneEntityDto> entitiesById)
    {
        var bestEffortId = ComponentNodeId(fact.TargetId, fact.TargetComponentTypeName, 0);
        if (!entitiesById.TryGetValue(fact.TargetId, out _))
        {
            return (bestEffortId, "danglingTarget");
        }

        if (!_session.TryGetComponent(fact.TargetId, fact.TargetComponentTypeName, out var component)
            || component is null)
        {
            return (bestEffortId, "danglingComponent");
        }

        // Bind the node id to the live type's short name (the hierarchy DTO's
        // keying), so a full-name triple still anchors to the right card.
        var nodeId = ComponentNodeId(fact.TargetId, component.GetType().Name, 0);
        var liveName = component.GetType().Name;
        var liveFullName = component.GetType().FullName ?? liveName;
        var ordinalMatch = string.Equals(fact.TargetComponentTypeName, liveName, StringComparison.Ordinal)
            || string.Equals(fact.TargetComponentTypeName, liveFullName, StringComparison.Ordinal);
        return ordinalMatch ? (nodeId, null) : (nodeId, "caseDriftComponent");
    }

    /// <summary>
    /// The method list the inspector's dropdown shows for this triple's target
    /// component type — reused from <see cref="PropertySchemaService.GetValue"/>
    /// with the GameEvent context. Callers cache per target type (see
    /// <see cref="Validate"/>), so the reflective scan runs once per distinct
    /// type per validate call, not once per wired fact.
    /// </summary>
    private IReadOnlyList<string> GameEventMethodChoices(EventPinFact fact)
    {
        if (_properties is null
            || fact.TargetComponentTypeName.Length == 0
            || !_session.TryGetComponent(fact.SourceEntityGuid, fact.SourceComponentTypeName, out var source)
            || source is null)
        {
            return Array.Empty<string>();
        }

        var value = _properties.GetValue(
            source,
            fact.PropertyName,
            new PropertyValueContext(fact.SourceEntityGuid, fact.TargetComponentTypeName));
        return value?.MethodChoices ?? Array.Empty<string>();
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
