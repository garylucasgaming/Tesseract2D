using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Editor.Backend.Scenes;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Editor.Backend.Graphs;

/// <summary>
/// Backs the animation tree tool's asset side. All filesystem access, loading,
/// and validation live here; commands only validate input and serialize DTOs.
/// Animation trees are authored under the project's AnimTrees assets folder as
/// engine-owned <c>.animtree</c> files (one tree per file) and are never
/// applied to the live scene: components pick them up through asset-key fields
/// and the runtime loads them lazily through the host context, exactly like
/// <c>.graph</c> / <c>.curve</c> assets.
/// </summary>
public sealed class AnimTreeToolService
{
    public const string StateNodeType = "anim.state";
    public const string AnimationNodeType = "anim.animation";
    public const string EntryNodeType = "anim.entry";
    public const string AnyStateNodeType = "anim.any";

    private readonly EditorSceneSession _session;
    private readonly NodeTypeRegistry _nodeTypes;

    public AnimTreeToolService(EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _nodeTypes = new NodeTypeRegistry();

        var builtInDirectory = NodeTypeRegistry.ResolveDefaultDescriptorDirectory();
        if (builtInDirectory is not null)
        {
            _nodeTypes.RegisterDirectory(builtInDirectory);
        }
    }

    /// <summary>Lists every <c>.animtree</c> under the project's AnimTrees folder.</summary>
    public AnimTreeListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var treesRootPath = _session.RequireAnimTreesRootPath();
        var entries = new List<AnimTreeSummaryDto>();

        if (Directory.Exists(treesRootPath) && new DirectoryInfo(treesRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(treesRootPath, "*.animtree", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                {
                    continue;
                }

                entries.Add(ToSummary(rootPath, file));
            }
        }

        return new AnimTreeListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.animtree</c> as a full editing document.</summary>
    public AnimTreeDocumentDto Get(string relativePath)
    {
        var fullPath = ResolveTreeFile(relativePath, mustExist: true);
        var tree = AnimTreeSerializer.Load(fullPath);
        return ToDocument(relativePath, tree);
    }

    /// <summary>
    /// Opens one project-relative <c>.animtree</c> for editing: the full
    /// document plus its current validation issues, so the editor can render
    /// inline feedback in the same round trip.
    /// </summary>
    public AnimTreeOpenDto Open(string relativePath)
    {
        var fullPath = ResolveTreeFile(relativePath, mustExist: true);
        var tree = AnimTreeSerializer.Load(fullPath);
        return new AnimTreeOpenDto(ToDocument(relativePath, tree), ValidateTree(tree).Issues);
    }

    /// <summary>
    /// Writes one <c>.animtree</c>. With no <paramref name="request.RelativePath"/>
    /// the file is created under the AnimTrees folder from the sanitized tree
    /// name with a numeric collision suffix; with a path, the existing file is
    /// overwritten. Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveAnimTreeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = RequireName(request.Name);
        if ((request.AnyStateX.HasValue && !float.IsFinite(request.AnyStateX.Value)) ||
            (request.AnyStateY.HasValue && !float.IsFinite(request.AnyStateY.Value)))
        {
            throw new ArgumentException("The Any State node has a non-finite position.", nameof(request));
        }

        var tree = new AnimTree
        {
            Name = name,
            EntryStateId = request.EntryStateId?.Trim() ?? string.Empty,
            AnyStateX = request.AnyStateX,
            AnyStateY = request.AnyStateY,
        };

        foreach (var requestState in request.States ?? new List<SaveAnimTreeStateRequest>())
        {
            if (string.IsNullOrWhiteSpace(requestState.Id))
            {
                throw new ArgumentException("Every animation tree state needs an id.", nameof(request));
            }

            if (float.IsNaN(requestState.X) || float.IsInfinity(requestState.X) ||
                float.IsNaN(requestState.Y) || float.IsInfinity(requestState.Y))
            {
                throw new ArgumentException($"State '{requestState.Id}' has a non-finite position.", nameof(request));
            }

            tree.States.Add(new AnimTreeState
            {
                Id = requestState.Id.Trim(),
                DisplayName = requestState.DisplayName?.Trim() ?? string.Empty,
                AnimationId = requestState.AnimationId?.Trim() ?? string.Empty,
                Fps = requestState.Fps,
                Loop = requestState.Loop,
                Speed = requestState.Speed,
                X = requestState.X,
                Y = requestState.Y,
            });
        }

        foreach (var requestAnimation in request.Animations ?? new List<SaveAnimTreeAnimationRequest>())
        {
            if (string.IsNullOrWhiteSpace(requestAnimation.Id))
            {
                throw new ArgumentException("Every animation tree animation needs an id.", nameof(request));
            }

            if (float.IsNaN(requestAnimation.X) || float.IsInfinity(requestAnimation.X) ||
                float.IsNaN(requestAnimation.Y) || float.IsInfinity(requestAnimation.Y))
            {
                throw new ArgumentException($"Animation '{requestAnimation.Id}' has a non-finite position.", nameof(request));
            }

            var animation = new AnimTreeAnimation
            {
                Id = requestAnimation.Id.Trim(),
                SheetPath = requestAnimation.SheetPath?.Trim() ?? string.Empty,
                Fps = requestAnimation.Fps,
                Loop = requestAnimation.Loop,
                Speed = requestAnimation.Speed,
                X = requestAnimation.X,
                Y = requestAnimation.Y,
                ExposeCellPorts = requestAnimation.ExposeCellPorts,
            };

            animation.Frames.AddRange(requestAnimation.Frames ?? new List<int>());
            foreach (var cellEvent in requestAnimation.CellEvents ?? new List<SaveAnimTreeCellEventRequest>())
            {
                animation.CellEvents.Add(new AnimTreeCellEvent
                {
                    CellIndex = cellEvent.CellIndex,
                    TargetGameObjectId = ParseTargetId(cellEvent.TargetGameObjectId, animation.Id),
                    TargetComponentTypeName = cellEvent.TargetComponentTypeName?.Trim() ?? string.Empty,
                    MethodName = cellEvent.MethodName?.Trim() ?? string.Empty,
                });
            }

            tree.Animations.Add(animation);
        }

        foreach (var requestTransition in request.Transitions ?? new List<SaveAnimTreeTransitionRequest>())
        {
            var transition = new AnimTreeTransition
            {
                FromStateId = requestTransition.FromStateId?.Trim() ?? string.Empty,
                ToStateId = requestTransition.ToStateId?.Trim() ?? string.Empty,
                Trigger = requestTransition.Trigger?.Trim() ?? string.Empty,
                ExitTimeFraction = requestTransition.ExitTimeFraction,
                TimerSeconds = requestTransition.TimerSeconds,
                Priority = requestTransition.Priority,
            };

            foreach (var condition in requestTransition.Conditions ?? new List<SaveAnimTreeConditionRequest>())
            {
                transition.Conditions.Add(new AnimTreeCondition
                {
                    ComponentType = condition.ComponentType?.Trim() ?? string.Empty,
                    PropertyName = condition.PropertyName?.Trim() ?? string.Empty,
                    Operator = condition.Operator?.Trim() ?? string.Empty,
                    Value = condition.Value?.Trim() ?? string.Empty,
                });
            }

            tree.Transitions.Add(transition);
        }

        var fullPath = request.RelativePath is null
            ? ResolveNewTreeFile(SanitizeFileName(name))
            : ResolveTreeFile(request.RelativePath, mustExist: true);

        AnimTreeSerializer.Save(tree, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    /// <summary>Validates one project-relative <c>.animtree</c>.</summary>
    public AnimTreeValidateDto Validate(string relativePath)
    {
        var fullPath = ResolveTreeFile(relativePath, mustExist: true);
        var tree = AnimTreeSerializer.Load(fullPath);
        return ValidateTree(tree);
    }

    private AnimTreeSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var tree = AnimTreeSerializer.Load(file.FullName);
            return new AnimTreeSummaryDto(
                relativePath,
                tree.Name,
                tree.States.Count,
                tree.Transitions.Count,
                null);
        }
        catch (Exception exception)
        {
            return new AnimTreeSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                0,
                0,
                exception.Message);
        }
    }

    private AnimTreeDocumentDto ToDocument(string relativePath, AnimTree tree) => new(
        relativePath.Replace('\\', '/'),
        tree.Name,
        tree.EntryStateId,
        tree.AnyStateX,
        tree.AnyStateY,
        tree.Animations.Select(animation => new AnimTreeDocumentAnimationDto(
            animation.Id,
            animation.SheetPath,
            animation.Frames.ToList(),
            animation.Fps,
            animation.Loop,
            animation.Speed,
            animation.CellEvents.Select(cellEvent => new AnimTreeCellEventDto(
                cellEvent.CellIndex,
                cellEvent.TargetGameObjectId,
                cellEvent.TargetComponentTypeName,
                cellEvent.MethodName)).ToList(),
            animation.X,
            animation.Y,
            animation.ExposeCellPorts,
            InputPortsFor(AnimationNodeType, _nodeTypes),
            OutputPortsFor(animation, _nodeTypes))).ToList(),
        tree.States.Select(state => new AnimTreeDocumentStateDto(
            state.Id,
            state.DisplayName,
            state.AnimationId,
            state.Fps,
            state.Loop,
            state.Speed,
            state.X,
            state.Y,
            PortsFromDescriptor(StateNodeType, _nodeTypes, descriptor => descriptor.Inputs),
            PortsFromDescriptor(StateNodeType, _nodeTypes, descriptor => descriptor.Outputs))).ToList(),
        tree.Transitions.Select(transition => new AnimTreeDocumentTransitionDto(
            transition.FromStateId,
            transition.ToStateId,
            transition.Trigger,
            transition.Conditions.Select(condition => new AnimTreeConditionDto(
                condition.ComponentType,
                condition.PropertyName,
                condition.Operator,
                condition.Value)).ToList(),
            transition.ExitTimeFraction,
            transition.TimerSeconds,
            transition.Priority)).ToList());

    /// <summary>
    /// Static descriptor ports plus — when the animation exposes them — one
    /// typed output port per event-bearing cell, so the editor renders the
    /// same ports validation assumes. Port ids are index-stable cell indices.
    /// </summary>
    private static List<NodeTypePortDto> OutputPortsFor(AnimTreeAnimation animation, NodeTypeRegistry nodeTypes)
    {
        var ports = new List<NodeTypePortDto>();
        if (nodeTypes.TryGet(AnimationNodeType, out var descriptor) && descriptor is not null)
        {
            ports.AddRange(descriptor.Outputs);
        }

        if (animation.ExposeCellPorts)
        {
            foreach (var cellIndex in animation.CellEvents.Select(cellEvent => cellEvent.CellIndex).Distinct().OrderBy(index => index))
            {
                ports.Add(new NodeTypePortDto
                {
                    Id = $"cell{cellIndex}",
                    Name = $"Cell {cellIndex}",
                    Type = "event",
                });
            }
        }

        return ports;
    }

    private List<NodeTypePortDto> InputPortsFor(string nodeType, NodeTypeRegistry nodeTypes) =>
        PortsFromDescriptor(nodeType, nodeTypes, descriptor => descriptor.Inputs);

    private static List<NodeTypePortDto> PortsFromDescriptor(
        string nodeType, NodeTypeRegistry nodeTypes, Func<NodeTypeDescriptor, IEnumerable<NodeTypePortDto>> select)
    {
        var ports = new List<NodeTypePortDto>();
        if (nodeTypes.TryGet(nodeType, out var descriptor) && descriptor is not null)
        {
            ports.AddRange(select(descriptor));
        }

        return ports;
    }

    private AnimTreeValidateDto ValidateTree(AnimTree tree)
    {
        var issues = new List<AnimTreeIssueDto>();
        var stateIds = tree.States.Select(state => state.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var group in tree.States
                     .GroupBy(state => state.Id, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
        {
            issues.Add(new AnimTreeIssueDto(
                "error",
                "duplicateStateId",
                $"State id '{group.Key}' is used by {group.Count()} states.",
                group.Key));
        }

        if (string.IsNullOrWhiteSpace(tree.EntryStateId))
        {
            issues.Add(new AnimTreeIssueDto(
                "error",
                "missingEntryState",
                "The animation tree has no entry state.",
                null));
        }
        else if (!stateIds.Contains(tree.EntryStateId))
        {
            issues.Add(new AnimTreeIssueDto(
                "error",
                "missingEntryState",
                $"Entry state '{tree.EntryStateId}' does not match any state in the tree.",
                tree.EntryStateId));
        }

        var sheetKeys = SheetKeys();

        foreach (var group in tree.Animations
                     .GroupBy(animation => animation.Id, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
        {
            issues.Add(new AnimTreeIssueDto(
                "error",
                "duplicateAnimationId",
                $"Animation id '{group.Key}' is used by {group.Count()} animations.",
                group.Key));
        }

        var animationIds = tree.Animations.Select(animation => animation.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var animation in tree.Animations)
        {
            if (string.IsNullOrWhiteSpace(animation.SheetPath))
            {
                issues.Add(new AnimTreeIssueDto(
                    "warning",
                    "missingSheet",
                    $"Animation '{animation.Id}' has no sprite sheet bound.",
                    animation.Id));
            }
            else if (!sheetKeys.Contains(animation.SheetPath))
            {
                issues.Add(new AnimTreeIssueDto(
                    "error",
                    "unknownSheet",
                    $"Animation '{animation.Id}' references spritesheet '{animation.SheetPath}' which does not exist in the project.",
                    animation.Id));
            }
        }

        foreach (var state in tree.States)
        {
            if (string.IsNullOrWhiteSpace(state.AnimationId))
            {
                issues.Add(new AnimTreeIssueDto(
                    "warning",
                    "missingAnimation",
                    $"State '{state.Id}' has no animation bound — drag from an animation node's out port.",
                    state.Id));
            }
            else if (!animationIds.Contains(state.AnimationId))
            {
                issues.Add(new AnimTreeIssueDto(
                    "error",
                    "unknownAnimation",
                    $"State '{state.Id}' references animation '{state.AnimationId}' which does not exist in the tree.",
                    state.Id));
            }
        }

        foreach (var transition in tree.Transitions)
        {
            var fromState = tree.FindState(transition.FromStateId);
            if (fromState is null && !transition.IsAnyState)
            {
                issues.Add(new AnimTreeIssueDto(
                    "error",
                    "danglingTransition",
                    $"Transition references missing from-state '{transition.FromStateId}'.",
                    transition.FromStateId));
                continue;
            }

            var toState = tree.FindState(transition.ToStateId);
            if (toState is null)
            {
                issues.Add(new AnimTreeIssueDto(
                    "error",
                    "danglingTransition",
                    $"Transition from '{transition.FromStateId}' references missing to-state '{transition.ToStateId}'.",
                    transition.FromStateId));
                continue;
            }

            // Transition ports come from the node-type descriptors; run them
            // through the same compatibility rule the graph framework uses so
            // the two tools cannot drift apart. Any-state edges (empty
            // from-state, Slice D) have no from-state node — their source is
            // the descriptor's flow output, so evaluate from 'flow'.
            var fromPortType = transition.IsAnyState
                ? "flow"
                : PortType(fromState!.Id, _nodeTypes.TryGet(StateNodeType, out var fromDescriptor) ? fromDescriptor?.Outputs : null, "out");
            var toPortType = PortType(toState.Id, _nodeTypes.TryGet(StateNodeType, out var toDescriptor) ? toDescriptor?.Inputs : null, "in");
            if (fromPortType is not null && toPortType is not null &&
                !NodeGraph.ArePortTypesCompatible(fromPortType, toPortType))
            {
                issues.Add(new AnimTreeIssueDto(
                    "error",
                    "portTypeMismatch",
                    $"Transition '{fromState?.Id ?? "(any state)"}' -> '{toState.Id}' connects incompatible port types '{fromPortType}' and '{toPortType}'.",
                    fromState?.Id));
            }
        }

        // Conditions reference component properties by name (Slice D); an
        // unknown type or property would silently evaluate false at runtime, so
        // surface it as a warning using the same PropertySchemaService that
        // feeds the Inspector's authoring dropdowns.
        var propertySchemas = new Editor.Backend.Properties.PropertySchemaService();
        foreach (var transition in tree.Transitions)
        {
            foreach (var condition in transition.Conditions)
            {
                if (string.IsNullOrWhiteSpace(condition.ComponentType) || string.IsNullOrWhiteSpace(condition.PropertyName))
                {
                    issues.Add(new AnimTreeIssueDto(
                        "warning",
                        "incompleteCondition",
                        $"A condition on the transition from '{transition.FromStateId}' has no component/property bound.",
                        transition.FromStateId));
                    continue;
                }

                try
                {
                    var schema = propertySchemas.GetSchema(condition.ComponentType, includeReadOnly: true);
                    if (!schema.Fields.Any(field => string.Equals(field.Name, condition.PropertyName, StringComparison.Ordinal)))
                    {
                        issues.Add(new AnimTreeIssueDto(
                            "warning",
                            "unknownConditionProperty",
                            $"Condition references '{condition.ComponentType}.{condition.PropertyName}', which is not an exposed property.",
                            transition.FromStateId));
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
                {
                    issues.Add(new AnimTreeIssueDto(
                        "warning",
                        "unknownConditionType",
                        $"Condition references component type '{condition.ComponentType}', which could not be resolved.",
                        transition.FromStateId));
                }
            }
        }

        return new AnimTreeValidateDto(issues);
    }

    private static string? PortType(string stateId, IEnumerable<NodeTypePortDto>? ports, string portId) =>
        ports?.FirstOrDefault(port => string.Equals(port.Id, portId, StringComparison.OrdinalIgnoreCase))?.Type;

    /// <summary>Spritesheet asset keys in the form state SheetPath fields expect.</summary>
    private HashSet<string> SheetKeys(StringComparer comparer)
    {
        var keys = new Editor.Backend.Spritesheets.SpritesheetToolService(_session).ListSheetKeys();
        return keys.Keys.ToHashSet(comparer);
    }

    private HashSet<string> SheetKeys() => SheetKeys(StringComparer.OrdinalIgnoreCase);

    private string ResolveTreeFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("An animation tree path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".animtree", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".animtree";
        }

        // Two path dialects reach this service: project-relative paths from
        // animtree.list ("Assets/AnimTrees/foo.animtree"), and AnimTrees-folder
        // asset keys from inspector fields ("player/combat") — the same form
        // AnimTree.ResolvePath accepts. Try the project root first, then the
        // AnimTrees root, and only reject when neither exists.
        var projectCandidate = CandidateUnder(_session.RequireProjectRootPath(), normalized, relativePath);
        if (File.Exists(projectCandidate))
        {
            return projectCandidate;
        }

        var treesCandidate = CandidateUnder(_session.RequireAnimTreesRootPath(), normalized, relativePath);
        if (File.Exists(treesCandidate))
        {
            return treesCandidate;
        }

        if (!mustExist)
        {
            return projectCandidate;
        }

        throw new FileNotFoundException($"Animation tree file not found: '{relativePath}'.", projectCandidate);
    }

    /// <summary>
    /// Resolves <paramref name="normalized"/> under <paramref name="rootPath"/>,
    /// rejecting paths that escape the root or are reparse points.
    /// </summary>
    private static string CandidateUnder(string rootPath, string normalized, string originalPath)
    {
        var root = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Animation tree path '{originalPath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Animation tree path '{originalPath}' is a reparse point.");
        }

        return fullPath;
    }

    private string ResolveNewTreeFile(string fileName)
    {
        var treesRootPath = _session.RequireAnimTreesRootPath();
        Directory.CreateDirectory(treesRootPath);

        var candidate = Path.Combine(treesRootPath, $"{fileName}.animtree");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(treesRootPath, $"{fileName} ({index}).animtree");
            index++;
        }

        return candidate;
    }

    private static Guid ParseTargetId(string? raw, string nodeId)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Guid.Empty;
        }

        return Guid.TryParse(raw, out var id)
            ? id
            : throw new ArgumentException($"Node '{nodeId}' has a cell event with a non-Guid targetGameObjectId.", nameof(nodeId));
    }

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("An animation tree name is required.", nameof(name));
        }

        return name.Trim();
    }

    private static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".animtree", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".animtree".Length].Trim();
        }

        return cleaned.Length == 0 ? "AnimTree" : cleaned;
    }
}

/// <summary>Result of <c>animtree.list</c>.</summary>
public sealed record AnimTreeListDto(string RootPath, IReadOnlyList<AnimTreeSummaryDto> Trees);

public sealed record AnimTreeSummaryDto(
    string RelativePath,
    string Name,
    int StateCount,
    int TransitionCount,
    string? Issue);

/// <summary>Full editing document served by <c>animtree.get</c> and <c>animtree.open</c>.</summary>
public sealed record AnimTreeDocumentDto(
    string RelativePath,
    string Name,
    string EntryStateId,
    float? AnyStateX,
    float? AnyStateY,
    IReadOnlyList<AnimTreeDocumentAnimationDto> Animations,
    IReadOnlyList<AnimTreeDocumentStateDto> States,
    IReadOnlyList<AnimTreeDocumentTransitionDto> Transitions);

/// <summary>One reusable animation clip in the editing document (the file's Animations list, legacy trees included — the loader synthesizes implicit clips for inline legacy states).</summary>
public sealed record AnimTreeDocumentAnimationDto(
    string Id,
    string SheetPath,
    IReadOnlyList<int> Frames,
    float? Fps,
    bool? Loop,
    float? Speed,
    IReadOnlyList<AnimTreeCellEventDto> CellEvents,
    float X,
    float Y,
    bool ExposeCellPorts,
    IReadOnlyList<NodeTypePortDto> InputPorts,
    IReadOnlyList<NodeTypePortDto> OutputPorts);

public sealed record AnimTreeDocumentStateDto(
    string Id,
    string DisplayName,
    string AnimationId,
    float? Fps,
    bool? Loop,
    float? Speed,
    float X,
    float Y,
    IReadOnlyList<NodeTypePortDto> InputPorts,
    IReadOnlyList<NodeTypePortDto> OutputPorts);

public sealed record AnimTreeCellEventDto(
    int CellIndex,
    Guid TargetGameObjectId,
    string TargetComponentTypeName,
    string MethodName);

public sealed record AnimTreeDocumentTransitionDto(
    string FromStateId,
    string ToStateId,
    string Trigger,
    IReadOnlyList<AnimTreeConditionDto> Conditions,
    float ExitTimeFraction,
    float? TimerSeconds,
    int Priority);

public sealed record AnimTreeConditionDto(
    string ComponentType,
    string PropertyName,
    string Operator,
    string Value);

/// <summary>Result of <c>animtree.open</c>: document plus inline validation feedback.</summary>
public sealed record AnimTreeOpenDto(AnimTreeDocumentDto Tree, IReadOnlyList<AnimTreeIssueDto> Issues);

public sealed record AnimTreeIssueDto(
    string Severity,
    string Code,
    string Message,
    string? StateId);

/// <summary>Result of <c>animtree.validate</c>.</summary>
public sealed record AnimTreeValidateDto(IReadOnlyList<AnimTreeIssueDto> Issues);

/// <summary>Command input for <c>animtree.save</c>.</summary>
public sealed class SaveAnimTreeRequest
{
    public string? RelativePath { get; set; }
    public string? Name { get; set; }
    public string? EntryStateId { get; set; }

    /// <summary>
    /// Canvas position of the implicit Any State node; null keeps the file
    /// positionless so the editor falls back to its computed anchor.
    /// </summary>
    public float? AnyStateX { get; set; }
    public float? AnyStateY { get; set; }

    public List<SaveAnimTreeAnimationRequest>? Animations { get; set; }
    public List<SaveAnimTreeStateRequest>? States { get; set; }
    public List<SaveAnimTreeTransitionRequest>? Transitions { get; set; }
}

/// <summary>One reusable animation clip; mirrors the old inline state shape.</summary>
public sealed class SaveAnimTreeAnimationRequest
{
    public string? Id { get; set; }
    public string? SheetPath { get; set; }
    public List<int>? Frames { get; set; }
    public float? Fps { get; set; }
    public bool? Loop { get; set; }
    public float? Speed { get; set; }
    public List<SaveAnimTreeCellEventRequest>? CellEvents { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public bool ExposeCellPorts { get; set; }
}

public sealed class SaveAnimTreeStateRequest
{
    public string? Id { get; set; }
    public string? DisplayName { get; set; }

    /// <summary>Id of the animation this state plays (authored as a binding edge); empty when unbound.</summary>
    public string? AnimationId { get; set; }

    /// <summary>Playback overrides; null keeps the bound animation's value.</summary>
    public float? Fps { get; set; }
    public bool? Loop { get; set; }
    public float? Speed { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
}

public sealed class SaveAnimTreeCellEventRequest
{
    public int CellIndex { get; set; }
    public string? TargetGameObjectId { get; set; }
    public string? TargetComponentTypeName { get; set; }
    public string? MethodName { get; set; }
}

public sealed class SaveAnimTreeTransitionRequest
{
    public string? FromStateId { get; set; }
    public string? ToStateId { get; set; }
    public string? Trigger { get; set; }
    public List<SaveAnimTreeConditionRequest>? Conditions { get; set; }
    public float ExitTimeFraction { get; set; } = 1f;

    /// <summary>Timer gate in seconds (Slice D); null keeps the transition on exit time.</summary>
    public float? TimerSeconds { get; set; }

    public int Priority { get; set; }
}

public sealed class SaveAnimTreeConditionRequest
{
    public string? ComponentType { get; set; }
    public string? PropertyName { get; set; }
    public string? Operator { get; set; }
    public string? Value { get; set; }
}
