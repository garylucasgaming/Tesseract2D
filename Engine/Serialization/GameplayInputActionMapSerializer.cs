using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Input;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Legacy Version 1 action entry (keyboard keys + gamepad buttons only). Kept so
    /// existing v1 files keep loading unchanged; new saves write Version 2.
    /// </summary>
    public sealed class GameplayInputActionMapDto
    {
        public int Version { get; set; } = GameplayInputActionMapSerializer.LegacyFormatVersion;
        public List<GameplayInputActionDto> Actions { get; set; } = new();
    }

    public sealed class GameplayInputActionDto
    {
        public string Name { get; set; } = string.Empty;
        public List<Keys> Keys { get; set; } = new();
        public List<Buttons> Buttons { get; set; } = new();
    }

    /// <summary>
    /// Version 2 action map: device-typed bindings, action type and per-action
    /// deadzone/invert/sensitivity.
    /// </summary>
    public sealed class GameplayInputActionMapDtoV2
    {
        public int Version { get; set; } = GameplayInputActionMapSerializer.FormatVersion;
        public List<GameplayInputActionDtoV2> Actions { get; set; } = new();
    }

    public sealed class GameplayInputActionDtoV2
    {
        public string Name { get; set; } = string.Empty;
        public InputActionType Type { get; set; } = InputActionType.Button;
        public List<GameplayInputBindingDto> Bindings { get; set; } = new();
        public float Deadzone { get; set; } = InputActionBinding.DefaultDeadzone;
        public bool Invert { get; set; }
        public float Sensitivity { get; set; } = 1f;
    }

    public sealed class GameplayInputBindingDto
    {
        public InputDevice Device { get; set; } = InputDevice.Keyboard;
        public string Code { get; set; } = string.Empty;
        public float Sign { get; set; } = 1f;
        public List<Keys> Modifiers { get; set; } = new();
    }

    /// <summary>
    /// Reads and writes the engine-owned gameplay action map. The current format is
    /// Version 2 (device-typed bindings); Version 1 files still load unchanged, with
    /// their keyboard entries assumed Keyboard device. The editor's input-actions
    /// tool reads and writes this same file through these commands.
    /// </summary>
    public static class GameplayInputActionMapSerializer
    {
        public const int FormatVersion = 2;
        public const int LegacyFormatVersion = 1;

        private const string FormatName = "InputActionMap";

        static GameplayInputActionMapSerializer()
        {
            // Version-migration hook: the only real old-version transform in
            // the DTO history. v1 keyboard/gamepad-button entries become
            // device-typed v2 bindings with the legacy constructor's defaults,
            // so a v1 file now flows through the exact same conversion as a
            // current-version file.
            SerializationMigrations.Register<GameplayInputActionMapDto, GameplayInputActionMapDtoV2>(
                FormatName,
                LegacyFormatVersion,
                FormatVersion,
                MigrateV1ToV2);
        }

        private static GameplayInputActionMapDtoV2 MigrateV1ToV2(GameplayInputActionMapDto legacy)
        {
            var dto = new GameplayInputActionMapDtoV2
            {
                Version = FormatVersion,
            };

            foreach(var action in legacy.Actions ?? new List<GameplayInputActionDto>())
            {
                if(string.IsNullOrWhiteSpace(action.Name))
                    continue;

                var bindings = new List<GameplayInputBindingDto>();
                foreach(var key in action.Keys ?? new List<Keys>())
                {
                    if(key == Keys.None)
                        continue;

                    bindings.Add(new GameplayInputBindingDto
                    {
                        Device = InputDevice.Keyboard,
                        Code = key.ToString(),
                        Sign = 1f,
                        Modifiers = new List<Keys>(),
                    });
                }

                foreach(var button in action.Buttons ?? new List<Buttons>())
                {
                    if(button == Buttons.None)
                        continue;

                    bindings.Add(new GameplayInputBindingDto
                    {
                        Device = InputDevice.Gamepad,
                        Code = button.ToString(),
                        Sign = 1f,
                        Modifiers = new List<Keys>(),
                    });
                }

                dto.Actions.Add(new GameplayInputActionDtoV2
                {
                    Name = action.Name,
                    Type = InputActionType.Button,
                    Bindings = bindings,
                    Deadzone = InputActionBinding.DefaultDeadzone,
                    Invert = false,
                    Sensitivity = 1f,
                });
            }

            return dto;
        }

        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static InputActionMap Load(string absoluteFilePath)
        {
            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("An input-action map path is required.", nameof(absoluteFilePath));

            if(!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Input action map not found: {absoluteFilePath}", absoluteFilePath);

            var text = File.ReadAllText(absoluteFilePath);

            // Probe the version with the legacy DTO first; v2 members are unmatched
            // and ignored, so only the Version member decides which shape to parse.
            GameplayInputActionMapDto? probe;
            using(var probeReader = new StringReader(text))
            {
                probe = Deserializer.Deserialize<GameplayInputActionMapDto>(probeReader);
            }

            if(probe is null)
                throw new InvalidOperationException($"[InputActionMap] '{absoluteFilePath}' did not contain an action map.");

            if(probe.Version >= FormatVersion)
                return LoadV2(probe.Version, text, absoluteFilePath);

            SerializationVersion.Validate(probe.Version, FormatName, absoluteFilePath);

            // Version-migration hook: run the registered v1→v2 transform so a
            // legacy file loads through the exact same v2 conversion as a
            // current-version file. A stale version with no registered
            // migration comes back unchanged and keeps the direct v1
            // conversion below (warn-and-load, as before the hook existed).
            var (migratedDto, _) = SerializationMigrations.Apply(
                FormatName,
                probe,
                probe.Version,
                FormatVersion,
                absoluteFilePath);

            if(migratedDto is GameplayInputActionMapDtoV2 migratedV2)
                return ToInputActionMap(migratedV2);

            var bindings = new List<InputActionBinding>();
            foreach(var action in probe.Actions ?? new List<GameplayInputActionDto>())
            {
                if(string.IsNullOrWhiteSpace(action.Name))
                    continue;

                bindings.Add(new InputActionBinding(action.Name, action.Keys, action.Buttons));
            }

            return new InputActionMap(bindings);
        }

        /// <summary>Converts a current-format (v2) DTO into runtime bindings.</summary>
        private static InputActionMap ToInputActionMap(GameplayInputActionMapDtoV2 dto)
        {
            var bindings = new List<InputActionBinding>();
            foreach(var action in dto.Actions ?? new List<GameplayInputActionDtoV2>())
            {
                if(string.IsNullOrWhiteSpace(action.Name))
                    continue;

                var actionBindings = new List<InputBinding>();
                foreach(var binding in action.Bindings ?? new List<GameplayInputBindingDto>())
                {
                    if(string.IsNullOrWhiteSpace(binding.Code))
                        continue;

                    actionBindings.Add(new InputBinding(
                        binding.Device,
                        binding.Code,
                        binding.Sign,
                        binding.Modifiers));
                }

                bindings.Add(new InputActionBinding(
                    action.Name,
                    action.Type,
                    actionBindings,
                    action.Deadzone,
                    action.Invert,
                    action.Sensitivity));
            }

            return new InputActionMap(bindings);
        }

        private static InputActionMap LoadV2(int version, string text, string absoluteFilePath)
        {
            if(version > FormatVersion)
            {
                throw new SerializationVersionException(
                    $"[Serialization] InputActionMap '{absoluteFilePath}' uses Version {version}; this build supports up to Version {FormatVersion}.");
            }

            if(version < LegacyFormatVersion)
            {
                throw new SerializationVersionException(
                    $"[Serialization] InputActionMap '{absoluteFilePath}' uses unsupported Version {version}.");
            }

            GameplayInputActionMapDtoV2 dto;
            using(var reader = new StringReader(text))
            {
                dto = Deserializer.Deserialize<GameplayInputActionMapDtoV2>(reader);
            }

            if(dto is null)
                throw new InvalidOperationException($"[InputActionMap] '{absoluteFilePath}' did not contain an action map.");

            return ToInputActionMap(dto);
        }

        public static void Save(InputActionMap map, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(map);
            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("An input-action map path is required.", nameof(absoluteFilePath));

            var dto = new GameplayInputActionMapDtoV2
            {
                Version = FormatVersion,
            };

            foreach(var action in map.Actions)
            {
                var bindings = new List<GameplayInputBindingDto>();
                foreach(var binding in action.Bindings)
                {
                    bindings.Add(new GameplayInputBindingDto
                    {
                        Device = binding.Device,
                        Code = binding.Code,
                        Sign = binding.Sign,
                        Modifiers = new List<Keys>(binding.Modifiers),
                    });
                }

                dto.Actions.Add(new GameplayInputActionDtoV2
                {
                    Name = action.Name,
                    Type = action.Type,
                    Bindings = bindings,
                    Deadzone = action.Deadzone,
                    Invert = action.Invert,
                    Sensitivity = action.Sensitivity,
                });
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if(!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }
        }
    }
}
