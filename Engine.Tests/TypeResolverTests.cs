using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace Engine.Tests;

public class TypeResolverTests
{
    [Fact]
    public void FindTypeResolvesAssemblyQualifiedFullAndShortNames()
    {
        Assert.Equal(
            typeof(TileDataComponent),
            TypeResolver.FindType(typeof(TileDataComponent).AssemblyQualifiedName!));
        Assert.Equal(
            typeof(TileDataComponent),
            TypeResolver.FindType(typeof(TileDataComponent).FullName!));
        Assert.Equal(
            typeof(TileDataComponent),
            TypeResolver.FindType("tiledatacomponent", typeof(DataComponent)));
        Assert.Null(TypeResolver.FindType(nameof(ResolverProbe), typeof(DataComponent)));
        Assert.Null(TypeResolver.FindType("Type.That.Does.Not.Exist"));
    }

    [Fact]
    public void FindTypeRejectsAmbiguousShortNames()
    {
        Assert.Null(TypeResolver.FindType(nameof(CollisionA.DuplicateResolverProbe), typeof(DataComponent)));
    }

    [Fact]
    public void FindTypeRejectsNullPublicKeyTokenForSignedAssembly()
    {
        AssemblyName coreLibName = typeof(string).Assembly.GetName();
        byte[]? token = coreLibName.GetPublicKeyToken();
        Assert.NotNull(token);
        Assert.NotEmpty(token!);

        // The same full name/version/culture with PublicKeyToken=null must not
        // fall through to the signed System.Private.CoreLib assembly.
        string assemblyQualifiedName =
            $"{typeof(string).FullName}, {coreLibName.Name}, Version={coreLibName.Version}, Culture=neutral, PublicKeyToken=null";
        Assert.Null(TypeResolver.FindType(assemblyQualifiedName));
    }

    [Fact]
    public void FindTypeCollapsesDuplicateAssemblyIdentityAndHonorsPreferredAssembly()
    {
        // Simulates the editor loading the same gameplay DLL again into a
        // collectible context. Both copies have the same assembly identity and
        // short type name, but they must not be reported as ambiguous.
        byte[] assemblyBytes = File.ReadAllBytes(typeof(PrimitiveFixtureComponent).Assembly.Location);
        var loadContext = new AssemblyLoadContext("TypeResolverDuplicateTest", isCollectible: true);
        Assembly duplicateAssembly;
        using(var stream = new MemoryStream(assemblyBytes))
        {
            duplicateAssembly = loadContext.LoadFromStream(stream);
        }

        try
        {
            TypeResolver.SetPreferredAssembly(duplicateAssembly);

            Type? resolvedByShortName = TypeResolver.FindType(
                nameof(PrimitiveFixtureComponent),
                typeof(Engine.Core.ECS.GameComponent));

            Assert.NotNull(resolvedByShortName);
            Assert.Equal(duplicateAssembly, resolvedByShortName!.Assembly);

            string assemblyQualifiedName =
                $"{typeof(PrimitiveFixtureComponent).FullName}, {duplicateAssembly.FullName}";
            Type? resolvedByAssemblyQualifiedName = TypeResolver.FindType(
                assemblyQualifiedName,
                typeof(Engine.Core.ECS.GameComponent));

            Assert.NotNull(resolvedByAssemblyQualifiedName);
            Assert.Equal(duplicateAssembly, resolvedByAssemblyQualifiedName!.Assembly);
        }
        finally
        {
            TypeResolver.SetPreferredAssembly(null);
            loadContext.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    [Fact]
    public void GameObjectSerializerInstantiatesPreferredDuplicateAssemblyComponent()
    {
        // Reproduces the editor failure end to end: two copies of the gameplay
        // assembly are loaded, the current one is preferred, and serialized
        // components must be instantiated from that copy rather than skipped.
        byte[] assemblyBytes = File.ReadAllBytes(typeof(PrimitiveFixtureComponent).Assembly.Location);
        var loadContext = new AssemblyLoadContext("GameObjectSerializerDuplicateTest", isCollectible: true);
        Assembly duplicateAssembly;
        using(var stream = new MemoryStream(assemblyBytes))
        {
            duplicateAssembly = loadContext.LoadFromStream(stream);
        }

        try
        {
            TypeResolver.SetPreferredAssembly(duplicateAssembly);

            var dto = new EntityDataDto
            {
                Name = "duplicate-probe",
                Id = Guid.NewGuid().ToString(),
                ParentId = string.Empty,
                Components =
                {
                    [nameof(PrimitiveFixtureComponent)] = new Dictionary<string, object>()
                }
            };

            GameObject gameObject = GameObjectSerializer.ImportGameObject(dto, strict: true);
            Type resolvedType = Assert.Single(gameObject.Components.Keys);

            Assert.Equal(nameof(PrimitiveFixtureComponent), resolvedType.Name);
            Assert.Equal(duplicateAssembly, resolvedType.Assembly);
        }
        finally
        {
            TypeResolver.SetPreferredAssembly(null);
            loadContext.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    [Fact]
    public void ClearCacheDropsStaleTypeResolutions()
    {
        var cacheField = typeof(TypeResolver).GetField(
            "_typeCache",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(cacheField);

        var cache = (Dictionary<string, Type>)cacheField!.GetValue(null)!;
        cache[nameof(ResolverProbe)] = typeof(string);

        Assert.Equal(typeof(string), TypeResolver.FindType(nameof(ResolverProbe)));

        TypeResolver.ClearCache();

        Assert.Equal(typeof(ResolverProbe), TypeResolver.FindType(nameof(ResolverProbe)));
    }

    [Fact]
    public void PreferredAssemblyScopesTheOnMissScan()
    {
        try
        {
            TypeResolver.SetPreferredAssembly(typeof(TileDataComponent).Assembly);

            // Engine types still resolve through the scoped scan.
            Assert.Equal(typeof(TileDataComponent),
                TypeResolver.FindType("tiledatacomponent", typeof(DataComponent)));

            // Types from other loaded assemblies no longer do: with a
            // provider injected, the on-miss scan is scoped to the provider
            // plus the engine assembly instead of sweeping the whole
            // AppDomain (which could re-introduce stale copies of a
            // hot-reloaded gameplay assembly).
            Assert.Null(TypeResolver.FindType(nameof(ResolverProbe)));
            Assert.Null(TypeResolver.FindType(
                nameof(FixtureTileDataComponent), typeof(DataComponent)));
        }
        finally
        {
            TypeResolver.SetPreferredAssembly(null);
            TypeResolver.ClearCache();
        }
    }

    private static class CollisionA
    {
        public sealed class DuplicateResolverProbe : DataComponent
        {
            public override string DisplayName
            {
                get;
                set;
            } = "A";
        }
    }

    private static class CollisionB
    {
        public sealed class DuplicateResolverProbe : DataComponent
        {
            public override string DisplayName
            {
                get;
                set;
            } = "B";
        }
    }
}
