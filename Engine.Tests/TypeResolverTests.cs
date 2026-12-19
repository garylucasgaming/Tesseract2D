using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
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

    // --- cross-assembly duplicate names (the combined RPG + Cards suite) -----

    /// <summary>
    /// Builds a throwaway non-collectible assembly that defines a
    /// <see cref="DataComponent"/> with a fixed short name, so two instances
    /// reproduce the real-world shape: two gameplay projects each defining
    /// the same global-namespace type (TopDownRpg and CardRoguelite both
    /// define <c>EnemyDataComponent</c> and <c>RelicDataComponent</c>).
    /// </summary>
    private sealed class CrossAssemblyDuplicateScope : IDisposable
    {
        public const string TypeName = "CrossAssemblyDuplicateProbe";

        public CrossAssemblyDuplicateScope(string assemblyName)
        {
            var builder = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName(assemblyName), AssemblyBuilderAccess.Run);
            var module = builder.DefineDynamicModule(assemblyName);
            var type = module.DefineType(
                TypeName,
                TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed,
                typeof(DataComponent));

            MethodAttributes accessor =
                MethodAttributes.Public | MethodAttributes.Virtual |
                MethodAttributes.HideBySig | MethodAttributes.SpecialName;

            var getter = type.DefineMethod("get_DisplayName", accessor, typeof(string), Type.EmptyTypes);
            var getterIl = getter.GetILGenerator();
            getterIl.Emit(OpCodes.Ldstr, assemblyName);
            getterIl.Emit(OpCodes.Ret);

            var setter = type.DefineMethod("set_DisplayName", accessor, null, new[] { typeof(string) });
            setter.GetILGenerator().Emit(OpCodes.Ret);

            var property = type.DefineProperty("DisplayName", PropertyAttributes.None, typeof(string), null);
            property.SetGetMethod(getter);
            property.SetSetMethod(setter);

            CreatedType = type.CreateType();
            Assembly = builder;
        }

        public Assembly Assembly { get; }

        /// <summary>The runtime type created inside this assembly.</summary>
        public Type CreatedType { get; }

        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "t2d-type-resolver-context", Guid.NewGuid().ToString("N"));

        public void Dispose() { }
    }

    [Fact]
    public void FindTypeRejectsSameShortNameDefinedInTwoAssembliesWithoutContext()
    {
        // Both template assemblies define EnemyDataComponent in the global
        // namespace; with both loaded (no preferred assembly, no context),
        // the name must not silently resolve to whichever assembly the
        // AppDomain scan happened to hit first.
        using var first = new CrossAssemblyDuplicateScope("TypeResolverCrossA");
        using var second = new CrossAssemblyDuplicateScope("TypeResolverCrossB");

        Assert.Null(TypeResolver.FindType(CrossAssemblyDuplicateScope.TypeName, typeof(DataComponent)));
    }

    [Fact]
    public void FindTypePrefersTheRegisteredContextAssemblyForTheFile()
    {
        using var first = new CrossAssemblyDuplicateScope("TypeResolverCrossC");
        using var second = new CrossAssemblyDuplicateScope("TypeResolverCrossD");

        try
        {
            TypeResolver.RegisterContextAssembly(first.Root, first.Assembly);
            TypeResolver.RegisterContextAssembly(second.Root, second.Assembly);

            string firstDatabase = Path.Combine(
                first.Root, "Content", "Assets", "Databases", "Enemies.database");
            string secondDatabase = Path.Combine(
                second.Root, "Content", "Assets", "Databases", "Enemies.database");

            Assert.Equal(first.Assembly, TypeResolver.FindContextAssemblyForPath(firstDatabase));
            Assert.Equal(second.Assembly, TypeResolver.FindContextAssemblyForPath(secondDatabase));
            Assert.Null(TypeResolver.FindContextAssemblyForPath(Path.GetTempPath()));

            Assert.Equal(
                first.CreatedType,
                TypeResolver.FindType(CrossAssemblyDuplicateScope.TypeName, typeof(DataComponent),
                    TypeResolver.FindContextAssemblyForPath(firstDatabase)));
            Assert.Equal(
                second.CreatedType,
                TypeResolver.FindType(CrossAssemblyDuplicateScope.TypeName, typeof(DataComponent),
                    TypeResolver.FindContextAssemblyForPath(secondDatabase)));
        }
        finally
        {
            TypeResolver.ClearContextAssemblies();
            TypeResolver.ClearCache();
        }
    }

    [Fact]
    public void DatabaseSerializerResolvesDuplicateRowTypePerProjectInOneProcess()
    {
        // End to end: two projects' gameplay assemblies loaded, each with a
        // database file whose row type has the same short name; strict loads
        // must both succeed and bind rows to the owning project's type.
        using var first = new CrossAssemblyDuplicateScope("TypeResolverCrossE");
        using var second = new CrossAssemblyDuplicateScope("TypeResolverCrossF");
        TypeResolver.RegisterContextAssembly(first.Root, first.Assembly);
        TypeResolver.RegisterContextAssembly(second.Root, second.Assembly);

        try
        {
            const string yaml =
                "Version: 1\n" +
                "ID: 97f8f6ee-f1c1-4c5c-681d-4dc2e7e7e36c\n" +
                "DataType: CrossAssemblyDuplicateProbe\n" +
                "Name: Enemies\n" +
                "DataEntries:\n" +
                "  Slime:\n" +
                "    DisplayName: Slime\n" +
                "    AssetID: 246ed405-09da-b16a-6ff1-c30b67c2fd06\n";

            Database? fromFirst = DatabaseSerializer.LoadDatabaseFromString(
                yaml, strict: true, sourceName: Path.Combine(
                    first.Root, "Content", "Assets", "Databases", "Enemies.database"));
            Database? fromSecond = DatabaseSerializer.LoadDatabaseFromString(
                yaml, strict: true, sourceName: Path.Combine(
                    second.Root, "Content", "Assets", "Databases", "Enemies.database"));

            Assert.NotNull(fromFirst);
            Assert.NotNull(fromSecond);
            Assert.Equal(
                first.CreatedType,
                Assert.Single(fromFirst!.ComponentDatabase).Value.GetType());
            Assert.Equal(
                second.CreatedType,
                Assert.Single(fromSecond!.ComponentDatabase).Value.GetType());
        }
        finally
        {
            TypeResolver.ClearContextAssemblies();
            TypeResolver.ClearCache();
        }
    }
}
