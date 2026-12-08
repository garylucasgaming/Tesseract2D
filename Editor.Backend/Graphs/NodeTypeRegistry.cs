using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Editor.Backend.Graphs;

/// <summary>
/// Declarative editor-side shape of one node type: id, display name,
/// category, typed ports, and property metadata. Descriptors are data, not
/// codegen — consumers ship <c>*.nodetype.yaml</c> files and the registry
/// discovers them, which keeps the graph framework reusable without coupling
/// it to any one tool. Runtime behavior for the same id lives in
/// <c>Engine.Core.Runtime.INodeEvaluator</c> implementations.
/// </summary>
public sealed class NodeTypeDescriptor
{
    public string Id { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public List<NodeTypePortDto> Inputs { get; set; } = new();

    public List<NodeTypePortDto> Outputs { get; set; } = new();

    public List<NodeTypePropertyDto> Properties { get; set; } = new();

    public static NodeTypeDescriptor LoadFile(string path)
    {
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        NodeTypeDescriptor? descriptor;
        using (var reader = File.OpenText(path))
        {
            descriptor = deserializer.Deserialize<NodeTypeDescriptor>(reader);
        }

        if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.Id))
        {
            throw new InvalidOperationException($"Node type descriptor '{path}' is missing an Id.");
        }

        return descriptor;
    }
}

public sealed class NodeTypePortDto
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>"flow" for execution ports, "data:*" or any other id for data, "any" for a wildcard.</summary>
    public string Type { get; set; } = "any";

    public bool Required { get; set; }
}

public sealed class NodeTypePropertyDto
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Editor widget hint: string, number, bool, or any consumer-defined id.</summary>
    public string Type { get; set; } = "string";

    public object? Default { get; set; }

    /// <summary>
    /// Optional allowed values for string properties; editors render a
    /// dropdown instead of a free-text field when present (e.g. noise
    /// <c>fractal</c>: none/fbm/ridged/pingpong).
    /// </summary>
    public List<string>? Options { get; set; }
}

/// <summary>
/// Discovers node-type descriptors from <c>*.nodetype.yaml</c> files. The
/// framework ships the sample descriptors as built-in content; consumers
/// extend the set with <see cref="RegisterDirectory"/> — no codegen, no
/// framework edits.
/// </summary>
public sealed class NodeTypeRegistry
{
    private readonly Dictionary<string, NodeTypeDescriptor> _descriptors =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Locates the built-in descriptor folder: next to the deployed binaries,
    /// or the Editor.Backend source tree when running from a repo checkout.
    /// </summary>
    public static string? ResolveDefaultDescriptorDirectory()
    {
        var deployed = Path.Combine(AppContext.BaseDirectory, "Graphs", "NodeTypes");
        if (Directory.Exists(deployed))
        {
            return deployed;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
        {
            var source = Path.Combine(directory.FullName, "Editor.Backend", "Graphs", "NodeTypes");
            if (Directory.Exists(source))
            {
                return source;
            }
        }

        return null;
    }

    /// <summary>Loads every <c>*.nodetype.yaml</c> under a directory (recursive).</summary>
    public void RegisterDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(directoryPath, "*.nodetype.yaml", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Register(NodeTypeDescriptor.LoadFile(path));
            }
            catch (Exception exception)
            {
                Log.Error($"[NodeTypeRegistry] Skipping descriptor '{path}': {exception.Message}");
            }
        }
    }

    public void Register(NodeTypeDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (string.IsNullOrWhiteSpace(descriptor.Id))
        {
            throw new ArgumentException("A node type descriptor Id is required.", nameof(descriptor));
        }

        _descriptors[descriptor.Id] = descriptor;
    }

    public bool TryGet(string nodeTypeId, out NodeTypeDescriptor? descriptor) =>
        _descriptors.TryGetValue(nodeTypeId, out descriptor);

    /// <summary>Known descriptors ordered by category, then display name.</summary>
    public IReadOnlyList<NodeTypeDescriptor> List() =>
        _descriptors.Values
            .OrderBy(descriptor => descriptor.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(descriptor => descriptor.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
