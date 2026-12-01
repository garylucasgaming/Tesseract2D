using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Input;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    public sealed class GameplayInputActionMapDto
    {
        public int Version { get; set; } = SerializationVersion.Current;
        public List<GameplayInputActionDto> Actions { get; set; } = new();
    }

    public sealed class GameplayInputActionDto
    {
        public string Name { get; set; } = string.Empty;
        public List<Keys> Keys { get; set; } = new();
        public List<Buttons> Buttons { get; set; } = new();
    }

    /// <summary>
    /// Reads and writes the engine-owned gameplay action map. The editor's
    /// <c>Content/InputActions.json</c> and its own <c>InputActionDto</c> are
    /// unrelated and stay editor-only.
    /// </summary>
    public static class GameplayInputActionMapSerializer
    {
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

            GameplayInputActionMapDto? dto;
            using(var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<GameplayInputActionMapDto>(reader);
            }

            if(dto is null)
                throw new InvalidOperationException($"[InputActionMap] '{absoluteFilePath}' did not contain an action map.");

            SerializationVersion.Validate(dto.Version, "InputActionMap", absoluteFilePath);

            var bindings = new List<InputActionBinding>();
            foreach(var action in dto.Actions ?? new List<GameplayInputActionDto>())
            {
                if(string.IsNullOrWhiteSpace(action.Name))
                    continue;

                bindings.Add(new InputActionBinding(action.Name, action.Keys, action.Buttons));
            }

            return new InputActionMap(bindings);
        }

        public static void Save(InputActionMap map, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(map);
            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("An input-action map path is required.", nameof(absoluteFilePath));

            var dto = new GameplayInputActionMapDto
            {
                Version = SerializationVersion.Current,
            };

            foreach(var action in map.Actions)
            {
                dto.Actions.Add(new GameplayInputActionDto
                {
                    Name = action.Name,
                    Keys = new List<Keys>(action.Keys),
                    Buttons = new List<Buttons>(action.Buttons),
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
