using System;

namespace Engine.Tests;

/// <summary>
/// Serializes the template Gameplay csproj builds that test-class harnesses
/// trigger on stale assemblies (EnsureGameplayAssemblyBuilt). Each template
/// class previously locked on its own typeof(XTemplateTests), which only
/// serialized builds WITHIN a class — seven classes building seven DIFFERENT
/// csprojs in parallel raced on MSBuild node reuse and obj/ state, failing
/// whole template suites nondeterministically (observed as all-Rts failures
/// in full runs that passed per-filter). One process-wide gate makes any
/// in-test template build exclusive.
/// </summary>
internal static class TemplateBuildGate
{
    public static readonly object BuildLock = new();
}
