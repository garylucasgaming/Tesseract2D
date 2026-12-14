using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Builds;

/// <summary>
/// Registers the async build-job commands: <c>build.jobs.start</c> accepts one
/// job at a time and returns the job id immediately, <c>build.jobs.status</c>
/// reports the running or last job, and <c>build.jobs.cancel</c> cancels the
/// running one. Progress and completion arrive through the
/// <c>BuildJobUpdated</c>/<c>BuildJobCompleted</c> events the service publishes
/// from the job thread, so the emitted-events lists stay empty (same pattern as
/// <c>scripts.reloadTypes</c>). No scene mutation, no undo, no dirty flag.
/// </summary>
public static class BuildJobCommands
{
    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        IProjectBuildService builds,
        EventBus eventBus,
        BuildJobService? jobService = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(eventBus);

        var jobs = jobService ?? new BuildJobService(builds, session, eventBus);

        catalog.Register(
            CreateMetadata(
                "build.jobs.start",
                "Start Build Job",
                new[] { "kind" },
                "project:manage",
                properties: new
                {
                    kind = new
                    {
                        type = "string",
                        @enum = new[] { BuildJobService.KindPackage, BuildJobService.KindScripts, BuildJobService.KindContent },
                    },
                    target = new { type = "string" },
                },
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<StartJobRequest>(input);
                return Serialize(jobs.Start(request.Kind, request.Target));
            });

        catalog.Register(
            CreateMetadata(
                "build.jobs.status",
                "Build Job Status",
                Array.Empty<string>(),
                "project:read",
                properties: new { jobId = new { type = "string" } }),
            (input, _) =>
            {
                var request = Deserialize<StatusJobRequest>(input);
                var status = jobs.Status(request.JobId);
                if (status is null && !string.IsNullOrWhiteSpace(request.JobId))
                {
                    throw new InvalidOperationException($"Unknown build job id '{request.JobId}'.");
                }

                return Serialize(new { job = status });
            });

        catalog.Register(
            CreateMetadata(
                "build.jobs.cancel",
                "Cancel Build Job",
                Array.Empty<string>(),
                "project:manage",
                properties: new { jobId = new { type = "string" } }),
            (input, _) =>
            {
                var request = Deserialize<CancelJobRequest>(input);
                if (!jobs.TryCancel(request.JobId, out var jobId))
                {
                    throw new InvalidOperationException(jobId);
                }

                return Serialize(new { jobId, cancelling = true });
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string permission,
        object? properties = null,
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: properties is null
                ? JsonSerializer.SerializeToElement(new { type = "object", required })
                : JsonSerializer.SerializeToElement(new { type = "object", required, properties }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false,
            RequiresEditorMode: requiresEditorMode);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(BuildCommands.InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, BuildCommands.OutputOptions);

    private sealed class StartJobRequest
    {
        public string? Kind { get; set; }
        public string? Target { get; set; }
    }

    private sealed class StatusJobRequest
    {
        public string? JobId { get; set; }
    }

    private sealed class CancelJobRequest
    {
        public string? JobId { get; set; }
    }
}
