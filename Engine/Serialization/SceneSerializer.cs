using Engine.Core.ECS;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
// Android bindings also declare Android.App.GameManager; pin the Engine type (Phase 0a KNI spike).
using GameManager = Engine.Core.Runtime.GameManager;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Tommy;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{


    public class SceneDataDto
    {
        public int Version { get; set; } = SceneSerializer.SceneFormatVersion;

        public string SceneName
        {
            get; set;
        }
        public string Id
        {
            get; set;
        }

        // Replaced inline MapDataDto lists with separate map file references
        public List<string> TileMapFiles { get; set; } = new List<string>();
        public int ActiveMapIndex { get; set; } = 0;

        // Names of the scene's maps that are drawn (map.IsEnabled). Null/absent means
        // the scene was saved before per-map visibility existed: every map loads visible.
        public List<string>? VisibleMaps { get; set; }

        public List<string> Managers { get; set; } = new List<string>();
        public List<string> Systems { get; set; } = new List<string>();
        public List<EntityDataDto> Entities { get; set; } = new List<EntityDataDto>();
    }

    // A clean representation of an individual GameObject
    public class EntityDataDto
    {
        public int Version { get; set; } = SceneSerializer.EntityFormatVersion;

        public string Name
        {
            get; set;
        }
        public string Id
        {
            get; set;
        }
        public string ParentId
        {
            get; set;
        }
        public List<string> Tags { get; set; } = new List<string>();

        // Key: Component Type Name (e.g., "TransformComponent"), Value: Field/Property key-value state
        public Dictionary<string, Dictionary<string, object>> Components { get; set; } = new Dictionary<string, Dictionary<string, object>>();
    }

    public static class SceneSerializer
    {
        /// <summary>Pinned Scene (.scene) schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int SceneFormatVersion = 1;

        /// <summary>Pinned per-entity schema version (validated by GameObjectSerializer as "Scene entity").</summary>
        public const int EntityFormatVersion = 1;

        // BF30: built-in systems are recreated by SystemsManager's constructor
        // on load, so they are never serialized into the scene file's Systems
        // list. A per-type registry set replaces the long typeof chain on the
        // save path; HashSet membership keeps the old exact-type semantics.
        private static readonly HashSet<Type> BuiltInSystemTypes = new()
        {
            typeof(TransformSystem),
            typeof(SpriteRenderSystem),
            typeof(PhysicsSystem),
            typeof(ScriptComponentSystem),
            typeof(UIRenderSystem),
            typeof(UILayoutSystem),
            typeof(UIInputSystem),
            typeof(AudioSystem),
            typeof(CameraSystem),
            typeof(AnimationSystem),
            typeof(InputActionSystem),
            // Doc 35 §4 shared gameplay primitives: no per-scene config; the
            // SystemsManager constructor recreates them on load.
            typeof(GridFootprintOccupancySystem),
            typeof(TriggerVolumeSystem),
            typeof(LifetimeSystem)
        };


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

#if KNI
        // KNI web spike (Phase 3): hosts without a disk (Blazor wasm) supply scene
        // text from a virtual store (wwwroot fetched over HTTP). The provider maps
        // the scene's ABSOLUTE path as passed to GameHost.LoadScene to a TextReader,
        // or returns null to fall through to the real file. Additive and inert on
        // platforms that never set it.
        private static Func<string, TextReader?>? s_virtualSceneReader;

        public static void SetVirtualSceneReader(Func<string, TextReader?>? provider)
            => s_virtualSceneReader = provider;
#endif

        public static void SaveScene(GameScene scene, string absoluteFilePath)
        {
            string sceneDir = Path.GetDirectoryName(absoluteFilePath) ?? string.Empty;
            if(!string.IsNullOrEmpty(sceneDir) && !Directory.Exists(sceneDir))
            {
                Directory.CreateDirectory(sceneDir);
            }

            var sceneDto = new SceneDataDto
            {
                SceneName = scene.SceneName,
                Id = scene.Id.ToString(),
                TileMapFiles = new List<string>()
            };

            // Serialize each map independently via TileMapSerializer
            foreach(var map in scene.SceneMaps)
            {
                string mapFileName = GetMapFileName(scene.SceneName, map.MapName);
                string mapFilePath = Path.Combine(sceneDir, mapFileName);

                TileMapSerializer.SaveMap(map, mapFilePath);
                sceneDto.TileMapFiles.Add(mapFileName);
            }

            // Track active map index safely using GameScene's ActiveMapIndex
            sceneDto.ActiveMapIndex = Math.Clamp(scene.ActiveMapIndex, 0, Math.Max(0, scene.SceneMaps.Count - 1));

            // Per-map visibility: record the maps that are actually drawn so the
            // scene YAML round-trips the map list panel's checkbox state.
            sceneDto.VisibleMaps = scene.SceneMaps
                .Where(map => map.IsEnabled)
                .Select(map => map.MapName)
                .ToList();

            // Serialize Managers
            sceneDto.Managers = new List<string>();
            foreach(var manager in scene.Managers.GetRegisteredManagers())
            {
                string typeName = manager.GetType().AssemblyQualifiedName ?? manager.GetType().FullName;
                sceneDto.Managers.Add(typeName);
            }

            // Serialize Custom Systems
            sceneDto.Systems = new List<string>();
            foreach(var system in scene.Systems._systemEntityCache.Keys)
            {
                // BF30: registry-flag membership instead of a typeof chain.
                if(!BuiltInSystemTypes.Contains(system.GetType()))
                {
                    var sysType = system.GetType();
                    string typeName = sysType.AssemblyQualifiedName ?? sysType.FullName;
                    sceneDto.Systems.Add(typeName);
                }
            }

            // Serialize Entities
            sceneDto.Entities = new List<EntityDataDto>();
            foreach(var entity in scene.Entities.GetSerializableEntities())
            {
                sceneDto.Entities.Add(GameObjectSerializer.ExportGameObject(entity));
            }

            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, sceneDto);
            }
            Log.Info($"[SceneSerializer] Saved Scene to {absoluteFilePath}");
        }

        /// <summary>
        /// Canonical sibling map file name for a scene/map pair — shared by
        /// SaveScene and the editor's pre-save recovery backup logic so both
        /// compute the same paths.
        /// </summary>
        public static string GetMapFileName(string sceneName, string mapName)
        {
            string safeMapName = string.IsNullOrEmpty(mapName) ? "UntitledMap" : mapName.Replace(" ", "_");
            return $"{sceneName}_{safeMapName}.yaml";
        }

        /// <summary>
        /// Writes a minimal, valid empty scene file without a live scene host:
        /// the same <see cref="SceneDataDto"/> projection and YamlDotNet
        /// serializer <see cref="SaveScene"/> uses, with empty maps, managers,
        /// systems, and entities. Used by the editor's scene-create command so
        /// new scene files are byte-format identical to a saved empty scene.
        /// </summary>
        public static void SaveEmptyScene(string sceneName, string absoluteFilePath)
        {
            var sceneDir = Path.GetDirectoryName(absoluteFilePath) ?? string.Empty;
            if(!string.IsNullOrEmpty(sceneDir) && !Directory.Exists(sceneDir))
            {
                Directory.CreateDirectory(sceneDir);
            }

            var sceneDto = new SceneDataDto
            {
                SceneName = sceneName,
                Id = Guid.NewGuid().ToString(),
                TileMapFiles = new List<string>(),
                VisibleMaps = new List<string>(),
                ActiveMapIndex = 0,
                Managers = new List<string>(),
                Systems = new List<string>(),
                Entities = new List<EntityDataDto>()
            };

            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, sceneDto);
            }
            Log.Info($"[SceneSerializer] Saved empty Scene to {absoluteFilePath}");
        }

        /// <summary>
        /// Diagnostic: logged once per session when TESSERACT2D_RECOVERY=0 so
        /// a bisect run is self-documenting without spamming per load.
        /// </summary>
        private static bool _recoveryDisabledLogged;

        private static void LogRecoveryDisabledOnce()
        {
            if(_recoveryDisabledLogged)
                return;

            _recoveryDisabledLogged = true;
            Log.Info(
                "[Recovery] recovery disabled (TESSERACT2D_RECOVERY=0); loads stay lenient, but no recovery reports are produced.",
                source: "SceneSerializer",
                category: "serialization");
        }

        /// <summary>
        /// Lenient load that also reports any recovery it performed. Each report
        /// carries the file's ORIGINAL bytes (read before the parse) so the
        /// editor can back that file up before a later save overwrites it:
        /// one report for the scene file itself, plus one per recovered sibling
        /// map file and per recovered database loaded for the scene. The
        /// recovery notes are the same strings the loaders log via
        /// <see cref="Log"/>. Null when the load recovered nothing.
        /// </summary>
        public static GameScene LoadScene(
            string absoluteFilePath,
            bool strict,
            IEngineContext? context,
            DatabaseManager? database,
            SessionGlobals? session,
            out List<LoadRecoveryReport>? recoveries)
        {
            recoveries = null;

            // Diagnostic bisect switch: with TESSERACT2D_RECOVERY=0 no
            // original-bytes read, no note capture and no report construction
            // happen; the load itself stays LENIENT (same rules, same result).
            if(!DiagnosticSwitches.LoadRecovery)
            {
                LogRecoveryDisabledOnce();
                return LoadSceneCore(absoluteFilePath, strict, context, database, session, null);
            }

            byte[] originalBytes = File.ReadAllBytes(absoluteFilePath);
            var fileReports = new List<LoadRecoveryReport>();

            var (scene, notes) = LoadRecoveryCapture.Run(() =>
                LoadSceneCore(absoluteFilePath, strict, context, database, session, fileReports));

            if(notes.Count > 0)
            {
                fileReports.Insert(0, new LoadRecoveryReport(absoluteFilePath, originalBytes, notes));
            }

            if(fileReports.Count > 0)
            {
                recoveries = fileReports;
            }

            return scene;
        }

        public static GameScene LoadScene(
            string absoluteFilePath,
            bool strict = false,
            IEngineContext? context = null,
            DatabaseManager? database = null,
            SessionGlobals? session = null)
        {
            return LoadSceneCore(absoluteFilePath, strict, context, database, session, null);
        }

        private static GameScene LoadSceneCore(
            string absoluteFilePath,
            bool strict,
            IEngineContext? context,
            DatabaseManager? database,
            SessionGlobals? session,
            List<LoadRecoveryReport>? fileReports)
        {
            string sceneDir = Path.GetDirectoryName(absoluteFilePath) ?? string.Empty;

            // The scene file pins its project: same-named component types
            // across projects resolve against the project's own gameplay
            // assembly instead of being reported ambiguous.
            var contextAssembly = TypeResolver.FindContextAssemblyForPath(absoluteFilePath);

#if KNI
            using(var reader = s_virtualSceneReader?.Invoke(absoluteFilePath) ?? File.OpenText(absoluteFilePath))
#else
            using(var reader = File.OpenText(absoluteFilePath))
#endif
            {
                var sceneDto = Deserializer.Deserialize<SceneDataDto>(reader);
                SerializationVersion.Validate(sceneDto.Version, "Scene", absoluteFilePath);

                Guid sceneId;
                if(!Guid.TryParse(sceneDto.Id, out sceneId))
                {
                    if(strict)
                    {
                        throw new InvalidOperationException($"[SceneSerializer] Scene '{sceneDto.SceneName}' has an invalid Id '{sceneDto.Id}' in '{absoluteFilePath}'.");
                    }

                    Log.Warning($"[SceneSerializer] Scene '{sceneDto.SceneName}' has an invalid Id '{sceneDto.Id}'. Generating a recovery GUID.");
                    sceneId = Guid.NewGuid();
                }

                var scene = new GameScene(context, database, session)
                {
                    SceneName = sceneDto.SceneName,
                    Id = sceneId
                };

                // Reconstruct Maps by loading individual tilemap files
                scene.SceneMaps.Clear();
                if(sceneDto.TileMapFiles != null && sceneDto.TileMapFiles.Count > 0)
                {



                    foreach(var mapFileName in sceneDto.TileMapFiles)
                    {
                        
                        // Standard combination (scene directory + map file name)
                        string mapFilePath = Path.Combine(sceneDir, mapFileName);
                     

                        if(File.Exists(mapFilePath))
                        {
                            var map = TileMapSerializer.LoadMap(mapFilePath, scene, strict, out var mapRecovery);
                            if(mapRecovery != null && fileReports != null)
                            {
                                fileReports.Add(mapRecovery);
                            }
                            if(map != null)
                            {
                                scene.SceneMaps.Add(map);
                            }
                            else if(strict)
                            {
                                throw new InvalidOperationException($"[SceneSerializer] Failed to load tilemap '{mapFilePath}' for scene '{absoluteFilePath}'.");
                            }
                        }
                        else if(strict)
                        {
                            throw new InvalidOperationException($"[SceneSerializer] Tilemap file not found: {mapFilePath}");
                        }
                        else
                        {
                            Log.Error($"[SceneSerializer] Tilemap file not found: {mapFilePath}");
                        }
                    }

                    // Assign active map index directly
                    scene.ActiveMapIndex = sceneDto.ActiveMapIndex;
                }

                // Restore per-map visibility. Scenes saved before the visibility set
                // existed have no VisibleMaps entry: every map stays visible.
                if(sceneDto.VisibleMaps == null)
                {
                    foreach(var map in scene.SceneMaps)
                    {
                        map.IsEnabled = true;
                    }
                }
                else
                {
                    foreach(var map in scene.SceneMaps)
                    {
                        map.IsEnabled = sceneDto.VisibleMaps.Contains(
                            map.MapName,
                            StringComparer.OrdinalIgnoreCase);
                    }
                }

                // Reconstruct Managers
                if(sceneDto.Managers != null)
                {
                    foreach(string managerTypeName in sceneDto.Managers)
                    {
                        Type? managerType = TypeResolver.FindType(managerTypeName, typeof(GameManager), contextAssembly);
                        if(managerType == null || managerType.IsAbstract)
                        {
                            if(strict)
                            {
                                throw new InvalidOperationException($"[SceneSerializer] Unknown manager type '{managerTypeName}' in '{absoluteFilePath}'.");
                            }

                            Log.Warning($"[SceneSerializer] Skipping manager '{managerTypeName}': unknown type or not derived from GameManager.");
                            continue;
                        }

                        try
                        {
                            if(Activator.CreateInstance(managerType) is GameManager managerInstance)
                            {
                                managerInstance.ContextScene = scene;
                                scene.Managers.AddManager(managerInstance);
                            }
                        }
                        catch(Exception ex)
                        {
                            if(strict)
                            {
                                throw new InvalidOperationException($"[SceneSerializer] Failed to instantiate manager '{managerTypeName}' in '{absoluteFilePath}'.", ex);
                            }

                            Log.Error($"[SceneSerializer] Failed to instantiate manager '{managerTypeName}': {ex.Message}");
                        }
                    }
                }

                // Reconstruct Custom Systems
                if(sceneDto.Systems != null)
                {
                    foreach(string systemTypeName in sceneDto.Systems)
                    {
                        Type? systemType = TypeResolver.FindType(systemTypeName, typeof(GameSystem), contextAssembly);
                        if(systemType == null || systemType.IsAbstract)
                        {
                            if(strict)
                            {
                                throw new InvalidOperationException($"[SceneSerializer] Unknown system type '{systemTypeName}' in '{absoluteFilePath}'.");
                            }

                            Log.Warning($"[SceneSerializer] Skipping system '{systemTypeName}': unknown type or not derived from GameSystem.");
                            continue;
                        }

                        // Built-in systems are created by SystemsManager's constructor;
                        // their serialized entries are redundant, and re-instantiating
                        // types whose constructors take parameters (AnimationSystem,
                        // InputActionSystem) cannot succeed and only logged noise.
                        if(scene.Systems.GetSystem(systemType) != null)
                            continue;

                        try
                        {
                            if(Activator.CreateInstance(systemType) is GameSystem systemInstance)
                            {
                                scene.Systems.AddSystem(systemInstance);
                            }
                        }
                        catch(Exception ex)
                        {
                            if(strict)
                            {
                                throw new InvalidOperationException($"[SceneSerializer] Failed to instantiate system '{systemTypeName}' in '{absoluteFilePath}'.", ex);
                            }

                            Log.Error($"[SceneSerializer] Failed to instantiate system '{systemTypeName}': {ex.Message}");
                        }
                    }
                }

                Log.Info($"[LoadScene] Loading YAML Scene: {scene.SceneName}");

                var idToEntityMap = new Dictionary<Guid, GameObject>();
                var entityList = new List<GameObject>();

                // Pass 1: Instantiate GameObjects & Load Primitives
                foreach(var entityDto in sceneDto.Entities)
                {
                    var entity = GameObjectSerializer.ImportGameObject(entityDto, strict, contextAssembly);
                    entityList.Add(entity);
                    idToEntityMap[entity.Id] = entity;
                }

                // Pass 2: Reconstruct Hierarchy Trees
                foreach(var entity in entityList)
                {
                    if(entity.ParentId != Guid.Empty && idToEntityMap.TryGetValue(entity.ParentId, out var parentEntity))
                    {
                        parentEntity.AddChild(entity);
                        entity.SetParent(parentEntity);
                    }
                }

                // Pass 3: Fill Scene Container
                foreach(var entity in entityList)
                {
                    scene.AddGameObject(entity);
                }

                // Pass 4: Resolve Component GameObject & Component References.
                // Pair by index because ImportGameObject may generate a recovery ID for a malformed DTO Id.
                for(int i = 0; i < sceneDto.Entities.Count; i++)
                {
                    var entityDto = sceneDto.Entities[i];
                    var entity = entityList[i];

                    // BF30: one case-insensitive name -> component map per
                    // entity replaces the nested per-key scan. First entry
                    // wins, matching the old linear search over
                    // entity.Components (insertion order, no removals).
                    var componentsByName = new Dictionary<string, GameComponent>(StringComparer.OrdinalIgnoreCase);
                    foreach(var liveCompKvp in entity.Components)
                    {
                        if(liveCompKvp.Key.Name != null && !componentsByName.ContainsKey(liveCompKvp.Key.Name))
                        {
                            componentsByName.Add(liveCompKvp.Key.Name, liveCompKvp.Value);
                        }
                    }

                    foreach(var compKvp in entityDto.Components)
                    {
                        if(componentsByName.TryGetValue(compKvp.Key, out var liveComponent))
                        {
                            // BF40: the injected database manager doubles as the
                            // database-by-ID registry, so a scene component's
                            // Database / cross-file row references re-wire here
                            // too (previously they stayed null on scene load).
                            ComponentSerializer.ResolveComponentReferences(liveComponent, compKvp.Value, idToEntityMap, databaseRowMap: null, owningDatabase: null, databaseRegistry: database);
                        }
                    }
                }

                scene.FinalizeInitialization();

                // Databases the scene loaded itself (lenient, during scene
                // construction) may have recovered too; their reports join the
                // scene's report set so the editor can back those files up.
                if(fileReports != null && scene.Database != null)
                {
                    fileReports.AddRange(scene.Database.RecoveryReports);
                }

                return scene;
            }
        }
    }
}