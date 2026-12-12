using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Scene-facing prefab operations for Alpha: non-destructive export (serialize
    /// the subtree and link the live root) and instantiation (fresh GUIDs, rebuilt
    /// hierarchy, resolved component references, inert
    /// <see cref="PrefabInstanceComponent"/> marker on the root). No overrides,
    /// revert, or prefab nesting in Alpha.
    /// </summary>
    public static class PrefabRuntime
    {
        /// <summary>
        /// Serializes <paramref name="root"/> and its descendants to a
        /// <c>.prefab</c> file and links the live root with a
        /// <see cref="PrefabInstanceComponent"/>. The root's parent link is not
        /// stored. Re-exporting a linked root keeps the existing
        /// <see cref="PrefabInstanceComponent.PrefabId"/> unless one is passed.
        /// Returns the prefab id.
        /// </summary>
        public static string ExportPrefab(
            GameScene scene,
            GameObject root,
            string absoluteFilePath,
            string? prefabId = null)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(root);
            ArgumentException.ThrowIfNullOrWhiteSpace(absoluteFilePath);

            if (root.ContextScene is not null && !ReferenceEquals(root.ContextScene, scene))
                throw new InvalidOperationException("[PrefabRuntime] The prefab root must belong to the target scene.");

            var subtree = CollectSubtree(root);

            var existingMarker = root.GetComponent<PrefabInstanceComponent>();
            var resolvedId = prefabId
                ?? (string.IsNullOrWhiteSpace(existingMarker?.PrefabId) ? null : existingMarker.PrefabId)
                ?? Guid.NewGuid().ToString("D");

            var dto = new PrefabDataDto
            {
                PrefabId = resolvedId,
                Name = root.Name,
                RootId = root.Id.ToString(),
            };

            foreach (var entity in subtree)
            {
                var entityDto = GameObjectSerializer.ExportGameObject(entity);
                if (ReferenceEquals(entity, root))
                    entityDto.ParentId = Guid.Empty.ToString();

                dto.Entities.Add(entityDto);
            }

            PrefabSerializer.Save(dto, absoluteFilePath);

            LinkRoot(scene, root, resolvedId, absoluteFilePath);
            return resolvedId;
        }

        /// <summary>
        /// Loads a <c>.prefab</c> file and spawns its subtree into the scene with
        /// freshly generated GUIDs, the original hierarchy, and resolved component
        /// references. A prefab that contains instance markers (e.g. one exported
        /// from a linked root) gets exactly one fresh marker on its spawned root.
        /// Editor placements leave <paramref name="isRuntimeCreated"/> false so the
        /// instance persists with the scene; gameplay spawners pass true.
        /// Returns the spawned root.
        /// </summary>
        public static GameObject InstantiatePrefab(
            GameScene scene,
            string absoluteFilePath,
            bool isRuntimeCreated = false,
            bool strict = false)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentException.ThrowIfNullOrWhiteSpace(absoluteFilePath);

            var dto = PrefabSerializer.Load(absoluteFilePath);

            // Fresh GUID for every entity; the original (possibly malformed) id is
            // only a remap key, so parent links stay consistent.
            var newIdByOldId = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var entityDto in dto.Entities)
            {
                if (string.IsNullOrEmpty(entityDto.Id) || newIdByOldId.ContainsKey(entityDto.Id))
                    continue;

                newIdByOldId[entityDto.Id] = Guid.NewGuid();
            }

            var remappedEntities = new List<EntityDataDto>();
            foreach (var entityDto in dto.Entities)
            {
                var remapped = new EntityDataDto
                {
                    Name = entityDto.Name,
                    Id = newIdByOldId.TryGetValue(entityDto.Id ?? string.Empty, out var newId)
                        ? newId.ToString()
                        : Guid.NewGuid().ToString(),
                    ParentId = newIdByOldId.TryGetValue(entityDto.ParentId ?? string.Empty, out var newParentId)
                        ? newParentId.ToString()
                        : Guid.Empty.ToString(),
                    Tags = entityDto.Tags ?? new List<string>(),
                };

                foreach (var componentPair in entityDto.Components)
                {
                    // Instance markers are never imported; a fresh one is attached below.
                    if (componentPair.Key.Equals(typeof(PrefabInstanceComponent).Name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    remapped.Components[componentPair.Key] = componentPair.Value;
                }

                remappedEntities.Add(remapped);
            }

            var idToEntityMap = new Dictionary<Guid, GameObject>();
            var oldIdToEntityMap = new Dictionary<Guid, GameObject>();
            var entityList = new List<GameObject>();

            // Pass 1: instantiate GameObjects and import primitive state.
            for (var index = 0; index < remappedEntities.Count; index++)
            {
                var entity = GameObjectSerializer.ImportGameObject(remappedEntities[index], strict);
                entityList.Add(entity);
                idToEntityMap[entity.Id] = entity;

                // Component reference payloads still carry the prefab's original
                // GUIDs, so pass 4 resolves through an original-id map.
                if (Guid.TryParse(dto.Entities[index].Id, out var originalId))
                    oldIdToEntityMap[originalId] = entity;
            }

            // Pass 2: rebuild the subtree hierarchy.
            foreach (var entity in entityList)
            {
                if (entity.ParentId != Guid.Empty && idToEntityMap.TryGetValue(entity.ParentId, out var parent))
                {
                    parent.AddChild(entity);
                    entity.SetParent(parent);
                }
            }

            // Pass 3: join the scene.
            foreach (var entity in entityList)
            {
                entity.IsRuntimeCreated = isRuntimeCreated;
                scene.AddGameObject(entity);
            }

            // Pass 4: resolve GameObject/Component/GameEvent references against the
            // prefab's original GUIDs, matching SceneSerializer's pass order.
            for (var index = 0; index < remappedEntities.Count; index++)
            {
                var entityDto = remappedEntities[index];
                var entity = entityList[index];
                foreach (var componentPair in entityDto.Components)
                {
                    foreach (var livePair in entity.Components)
                    {
                        if (livePair.Key.Name.Equals(componentPair.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            // BF40 rider: the scene's DatabaseManager doubles as
                            // the database-by-ID registry, so a prefab component's
                            // Database / cross-file row references re-wire here
                            // too (previously they stayed null on instantiation).
                            ComponentSerializer.ResolveComponentReferences(livePair.Value, componentPair.Value, oldIdToEntityMap, databaseRowMap: null, owningDatabase: null, databaseRegistry: scene.Database);
                            break;
                        }
                    }
                }
            }

            var rootIndex = FindRootIndex(dto, remappedEntities);
            var root = entityList[rootIndex];
            LinkRoot(scene, root, dto.PrefabId, absoluteFilePath);
            return root;
        }

        private static List<GameObject> CollectSubtree(GameObject root)
        {
            var subtree = new List<GameObject> { root };
            subtree.AddRange(root.GetAllChildren());
            return subtree;
        }

        private static int FindRootIndex(PrefabDataDto dto, List<EntityDataDto> remappedEntities)
        {
            for (var index = 0; index < remappedEntities.Count; index++)
            {
                if (string.Equals(remappedEntities[index].Id, dto.RootId, StringComparison.OrdinalIgnoreCase))
                    return index;
            }

            return 0;
        }

        private static void LinkRoot(GameScene scene, GameObject root, string prefabId, string absoluteFilePath)
        {
            var marker = root.GetComponent<PrefabInstanceComponent>();
            if (marker is null)
                marker = root.AddComponent<PrefabInstanceComponent>();

            marker.PrefabId = prefabId;
            marker.SourcePath = scene.Context.GetRelativePath(absoluteFilePath);
        }
    }
}
