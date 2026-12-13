using System;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework.Input;
using Xunit;
using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Engine.Tests;

/// <summary>
/// Covers the load-side version-migration hook (SerializationMigrations) and
/// its one real end-to-end use: the gameplay action map's v1 → v2 transform,
/// the only genuinely-motivated old-version change in the DTO history (every
/// other serializer format is still Version 1). The registry unit cases below
/// use a test-only synthetic DTO/versions; no real format has a chain yet.
/// </summary>
public class SerializationMigrationTests
{
    // ---------------------------------------------------------------------
    // End-to-end: real format (InputActionMap v1 → v2)
    // ---------------------------------------------------------------------

    private const string LegacyV1Yaml =
@"Version: 1
Actions:
- Name: Jump
  Keys: [Space]
  Buttons: [A]
- Name: MoveLeft
  Keys: [A, Left]
  Buttons: []";

    [Fact]
    public void ApplyMigratesV1ActionMapDtoToTheV2Shape()
    {
        // The migration is registered in the serializer's static ctor. This test
        // only references const members, which the compiler inlines and which do
        // NOT trigger the ctor — so force the registration to exist. (Production
        // load paths are safe: Load is a static method on the serializer class.)
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
            typeof(GameplayInputActionMapSerializer).TypeHandle);

        var probe = new GameplayInputActionMapDto
        {
            Version = GameplayInputActionMapSerializer.LegacyFormatVersion,
        };
        probe.Actions.Add(new GameplayInputActionDto { Name = "Jump", Keys = new() { Keys.Space }, Buttons = new() { Buttons.A } });

        var (dto, version) = SerializationMigrations.Apply(
            "InputActionMap", probe, probe.Version, GameplayInputActionMapSerializer.FormatVersion, "test.inputactions");

        var v2 = Assert.IsType<GameplayInputActionMapDtoV2>(dto);
        Assert.Equal(GameplayInputActionMapSerializer.FormatVersion, version);
        Assert.Equal(GameplayInputActionMapSerializer.FormatVersion, v2.Version);

        var action = Assert.Single(v2.Actions);
        Assert.Equal("Jump", action.Name);
        Assert.Equal(InputActionType.Button, action.Type);
        Assert.Equal(InputActionBinding.DefaultDeadzone, action.Deadzone);
        Assert.False(action.Invert);
        Assert.Equal(1f, action.Sensitivity);
        Assert.Equal(2, action.Bindings.Count);
        Assert.Equal(InputDevice.Keyboard, action.Bindings[0].Device);
        Assert.Equal("Space", action.Bindings[0].Code);
        Assert.Equal(InputDevice.Gamepad, action.Bindings[1].Device);
        Assert.Equal("A", action.Bindings[1].Code);
    }

    [Fact]
    public void LegacyV1ActionMapFileLoadsThroughTheMigrationToTheTypedShape()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"t2d-migration-{Guid.NewGuid():N}.inputactions");

        try
        {
            File.WriteAllText(path, LegacyV1Yaml);

            var loaded = GameplayInputActionMapSerializer.Load(path);

            Assert.Equal(2, loaded.Actions.Count);
            Assert.True(loaded.TryGet("Jump", out var jump));
            Assert.Equal(InputActionType.Button, jump.Type);
            Assert.Equal(2, jump.Bindings.Count);
            Assert.Equal(InputDevice.Keyboard, jump.Bindings[0].Device);
            Assert.Equal("Space", jump.Bindings[0].Code);
            Assert.Equal(InputDevice.Gamepad, jump.Bindings[1].Device);
            Assert.Equal(Buttons.A, jump.Bindings[1].GamepadButton);
            Assert.Contains(Keys.Space, jump.Keys);
            Assert.Contains(Buttons.A, jump.Buttons);

            Assert.True(loaded.TryGet("MoveLeft", out var left));
            Assert.Equal(2, left.Bindings.Count);
            Assert.All(left.Bindings, binding => Assert.Equal(InputDevice.Keyboard, binding.Device));
            Assert.Contains(Keys.Left, left.Keys);
            Assert.Empty(left.Buttons);
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void CurrentVersionActionMapFileRoundTripsByteIdentically()
    {
        var map = new InputActionMap(new[]
        {
            InputActionBinding.Button("Jump", InputBinding.Key(Keys.Space), InputBinding.Pad(Buttons.A)),
        });

        var firstPath = Path.Combine(Path.GetTempPath(), $"t2d-migration-{Guid.NewGuid():N}.inputactions");
        var secondPath = Path.Combine(Path.GetTempPath(), $"t2d-migration-{Guid.NewGuid():N}.inputactions");

        try
        {
            GameplayInputActionMapSerializer.Save(map, firstPath);

            var loaded = GameplayInputActionMapSerializer.Load(firstPath);
            GameplayInputActionMapSerializer.Save(loaded, secondPath);

            Assert.Equal(
                File.ReadAllBytes(firstPath),
                File.ReadAllBytes(secondPath));
        }
        finally
        {
            if(File.Exists(firstPath))
                File.Delete(firstPath);
            if(File.Exists(secondPath))
                File.Delete(secondPath);
        }
    }

    // ---------------------------------------------------------------------
    // Registry unit cases (synthetic test-only format)
    // ---------------------------------------------------------------------

    private sealed class MigrationProbeDtoV1
    {
        public int Version { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class MigrationProbeDtoV2
    {
        public int Version { get; set; }
        public string FullName { get; set; } = string.Empty;
    }

    private sealed class MigrationProbeDtoV3
    {
        public int Version { get; set; }
        public string FullName { get; set; } = string.Empty;
        public int Size { get; set; }
    }

    // The registry is global static state, so each test uses its own format
    // name: duplicate registrations for the same (format, source version)
    // throw by design.
    private const string ProbeFormatA = "MigrationTestFormat.A";
    private const string ProbeFormatB = "MigrationTestFormat.B";
    private const string ProbeFormatC = "MigrationTestFormat.C";
    private const string ProbeFormatD = "MigrationTestFormat.D";

    [Fact]
    public void ApplyRunsNothingForAFileAlreadyAtTheCurrentVersion()
    {
        SerializationMigrations.Register<MigrationProbeDtoV1, MigrationProbeDtoV2>(
            ProbeFormatA, 1, 2, v1 => new MigrationProbeDtoV2 { FullName = v1.Name });

        var dto = new MigrationProbeDtoV2 { Version = 2, FullName = "current" };
        var (result, version) = SerializationMigrations.Apply(ProbeFormatA, dto, 2, 2, "test");

        Assert.Same(dto, result);
        Assert.Equal(2, version);
    }

    [Fact]
    public void ApplyRunsChainedMigrationsFromTheOldestVersionUp()
    {
        SerializationMigrations.Register<MigrationProbeDtoV1, MigrationProbeDtoV2>(
            ProbeFormatB, 1, 2, v1 => new MigrationProbeDtoV2 { Version = 2, FullName = v1.Name });
        SerializationMigrations.Register<MigrationProbeDtoV2, MigrationProbeDtoV3>(
            ProbeFormatB, 2, 3, v2 => new MigrationProbeDtoV3 { Version = 3, FullName = v2.FullName, Size = v2.FullName.Length });

        var (dto, version) = SerializationMigrations.Apply(
            ProbeFormatB, new MigrationProbeDtoV1 { Version = 1, Name = "abc" }, 1, 3, "test");

        var v3 = Assert.IsType<MigrationProbeDtoV3>(dto);
        Assert.Equal(3, version);
        Assert.Equal("abc", v3.FullName);
        Assert.Equal(3, v3.Size);
    }

    [Fact]
    public void ApplyReturnsDtoUnchangedWhenNoMigrationCoversTheVersion()
    {
        SerializationMigrations.Register<MigrationProbeDtoV2, MigrationProbeDtoV3>(
            ProbeFormatC, 2, 3, v2 => new MigrationProbeDtoV3 { Version = 3, FullName = v2.FullName });

        var dto = new MigrationProbeDtoV1 { Version = 1, Name = "orphan" };
        var (result, version) = SerializationMigrations.Apply(ProbeFormatC, dto, 1, 3, "test");

        // The unregistered gap must preserve the legacy warn-and-load
        // behavior: the serializer decides what to do with the original DTO.
        Assert.Same(dto, result);
        Assert.Equal(1, version);
    }

    [Fact]
    public void RegisterRejectsDuplicateAndNonAdvancingMigrations()
    {
        SerializationMigrations.Register<MigrationProbeDtoV1, MigrationProbeDtoV2>(
            ProbeFormatD, 1, 2, v1 => new MigrationProbeDtoV2 { FullName = v1.Name });

        Assert.Throws<ArgumentException>(
            () => SerializationMigrations.Register<MigrationProbeDtoV1, MigrationProbeDtoV2>(
                ProbeFormatD, 2, 1, v1 => new MigrationProbeDtoV2 { FullName = v1.Name }));

        Assert.Throws<InvalidOperationException>(
            () => SerializationMigrations.Register<MigrationProbeDtoV1, MigrationProbeDtoV2>(
                ProbeFormatD, 1, 2, v1 => new MigrationProbeDtoV2 { FullName = v1.Name }));
    }
}
