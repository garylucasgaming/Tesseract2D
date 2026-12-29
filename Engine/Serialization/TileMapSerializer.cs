using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    public class MapDataDto
    {
        public int Version { get; set; } = TileMapSerializer.FormatVersion;

        public string MapName { get; set; } = string.Empty;
        public int Width
        {
            get; set;
        }
        public int Height
        {
            get; set;
        }
        public int TileSize
        {
            get; set;
        }
        public int LayerOrder
        {
            get; set;
        }
        public string TilesetPath { get; set; } = string.Empty;
        public bool IsEnabled { get; set; } = true;
        public string TileDatabaseName { get; set; } = string.Empty;

        // Optional smart-tiling ruleset asset referenced by this map (a separate
        // .tilerules.yaml file). Empty = no ruleset; legacy YAML without this
        // field loads unchanged.
        public string TileRulesetPath { get; set; } = string.Empty;

        // Optional spritesheet binding for tileset slicing (project-relative
        // .sprsheet asset plus its effective cell metrics; see Map.SprSheetPath).
        // Defaults keep legacy YAML without these fields loading unchanged
        // (uniform TileSize slicing).
        public string SprSheetPath { get; set; } = string.Empty;
        public int SprCellWidth { get; set; }
        public int SprCellHeight { get; set; }
        public int SprSpacing { get; set; }
        public int SprMargin { get; set; }

        // World-space origin of cell (0,0) and parallax scroll factor. Both default
        // to the legacy behavior (origin at world zero, scroll with the world), so
        // older map YAML files that omit these fields load unchanged.
        public float OriginX { get; set; }
        public float OriginY { get; set; }
        public float ScrollFactorX { get; set; } = 1f;
        public float ScrollFactorY { get; set; } = 1f;

        // Raycast sector fields (R1). Heights are world px; HasCeiling=false
        // encodes open sky. Defaults keep legacy map YAML (which omits these
        // fields) loading unchanged: not raycast geometry, floor at 0, no
        // ceiling, ceiling height at one standard tile.
        public bool IsRaycastGeometry { get; set; }
        public float FloorHeight { get; set; }
        public bool HasCeiling { get; set; }
        public float CeilingHeight { get; set; } = Map.DefaultCeilingHeight;

        // Per-map draw-time tint/opacity. Defaults keep legacy YAML (white,
        // fully opaque) loading unchanged.
        public float TintR { get; set; } = 1f;
        public float TintG { get; set; } = 1f;
        public float TintB { get; set; } = 1f;
        public float Opacity { get; set; } = 1f;

        // Projection/picking model. Default Square keeps legacy YAML (which has
        // no GridType field) loading unchanged.
        public MapGridType GridType { get; set; } = MapGridType.Square;

        // Phase 6b map-level collision gate for TileMapColliderSystem. Default
        // true keeps legacy YAML (which has no CollisionEnabled field) loading
        // as collision-enabled — hasCollider data is then finally consumed; maps
        // that never used it have no solid cells and behave exactly as before.
        public bool CollisionEnabled { get; set; } = true;

        public List<int> GridFlattened { get; set; } = new List<int>();
        public Dictionary<int, int> TileProperties { get; set; } = new Dictionary<int, int>();

        // Use object dictionary for deserialization safety so YamlDotNet doesn't throw on polymorphic DataComponent reflection
        public Dictionary<int, object> TileIndexDataDictionary { get; set; } = new Dictionary<int, object>();
    }

    public static class TileMapSerializer
    {
        /// <summary>Pinned Map (.map) schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreFields()
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void SaveMap(Map map, string targetPath)
        {
            if(map == null)
                return;

            try
            {
                var tileIndexData = new Dictionary<int, object>();
                foreach(var kvp in map.TileIndexDataDictionary)
                {
                    var exported = ComponentSerializer.ExportComponent(kvp.Value);
                    exported["AssetID"] = kvp.Value.AssetID.ToString();
                    tileIndexData[kvp.Key] = exported;
                }

                var dto = new MapDataDto
                {
                    MapName = map.MapName,
                    Width = map.Width,
                    Height = map.Height,
                    TileSize = map.TileSize,
                    LayerOrder = map.LayerOrder,
                    TilesetPath = map.TileSetPath,
                    IsEnabled = map.IsEnabled,
                    TileDatabaseName = map.TileDatabaseName,
                    TileRulesetPath = map.TileRulesetPath,
                    SprSheetPath = map.SprSheetPath,
                    SprCellWidth = map.SprCellWidth,
                    SprCellHeight = map.SprCellHeight,
                    SprSpacing = map.SprSpacing,
                    SprMargin = map.SprMargin,
                    OriginX = map.Origin.X,
                    OriginY = map.Origin.Y,
                    IsRaycastGeometry = map.IsRaycastGeometry,
                    FloorHeight = map.FloorHeight,
                    HasCeiling = map.HasCeiling,
                    CeilingHeight = map.CeilingHeight,
                    ScrollFactorX = map.ScrollFactor.X,
                    ScrollFactorY = map.ScrollFactor.Y,
                    TintR = map.Tint.R / 255f,
                    TintG = map.Tint.G / 255f,
                    TintB = map.Tint.B / 255f,
                    Opacity = map.Opacity,
                    GridType = map.GridType,
                    CollisionEnabled = map.CollisionEnabled,
                    TileProperties = map.TileProperties,
                    GridFlattened = map.GridFlattened,
                    TileIndexDataDictionary = tileIndexData
                };

                string dir = Path.GetDirectoryName(targetPath);
                if(!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using(var writer = File.CreateText(targetPath))
                {
                    Serializer.Serialize(writer, dto);
                }

                Log.Info($"[TileMapSerializer] Map saved successfully to {targetPath}");
            }
            catch(Exception ex)
            {
                Log.Error($"[TileMapSerializer] Failed to save map to {targetPath}: {ex.Message}");
            }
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
                source: "TileMapSerializer",
                category: "serialization");
        }

        /// <summary>
        /// Lenient load that also reports any recovery it performed. The report
        /// carries the file's ORIGINAL bytes (read before the parse) so the
        /// editor can back the file up before a later save overwrites it. The
        /// recovery notes are the same strings this loader logs via
        /// <see cref="Log"/>. Null report when the load recovered nothing.
        /// </summary>
        public static Map LoadMap(string absoluteFilePath, GameScene activeScene, bool strict, out LoadRecoveryReport? recovery)
        {
            recovery = null;

            // Diagnostic bisect switch: with TESSERACT2D_RECOVERY=0 no
            // original-bytes read, no note capture and no report construction
            // happen; the load itself stays LENIENT (same rules, same result).
            if(!DiagnosticSwitches.LoadRecovery)
            {
                LogRecoveryDisabledOnce();
                return LoadMap(absoluteFilePath, activeScene, strict);
            }

            if(!File.Exists(absoluteFilePath))
            {
                recovery = null;
                return LoadMap(absoluteFilePath, activeScene, strict);
            }

            byte[] originalBytes = File.ReadAllBytes(absoluteFilePath);
            var (map, notes) = LoadRecoveryCapture.Run(() => LoadMap(absoluteFilePath, activeScene, strict));

            // Only a load that produced a map can later be overwritten by a save
            // of that map; a failed load is reported through the scene report.
            if(map != null && notes.Count > 0)
            {
                recovery = new LoadRecoveryReport(absoluteFilePath, originalBytes, notes);
            }

            return map;
        }

        public static Map LoadMap(string absoluteFilePath, GameScene activeScene = null, bool strict = false)
        {
            if(!File.Exists(absoluteFilePath))
            {
                Log.Error($"[TileMapSerializer] Map file not found at: {absoluteFilePath}");
                return null;
            }

            try
            {
                MapDataDto dto;
                using(var reader = File.OpenText(absoluteFilePath))
                {
                    dto = Deserializer.Deserialize<MapDataDto>(reader);
                }

                if(dto == null)
                    return null;

                SerializationVersion.Validate(dto.Version, "Map", absoluteFilePath);

                // 1. Create instance with dimensions
                var map = new Map(dto.Width, dto.Height);

                // 2. Set primitive metadata FIRST
                map.ContextScene = activeScene;
                map.MapName = dto.MapName;
                map.TileSize = dto.TileSize;
                map.LayerOrder = dto.LayerOrder;
                map.TileSetPath = dto.TilesetPath;
                map.IsEnabled = dto.IsEnabled;
                map.TileDatabaseName = dto.TileDatabaseName;
                map.TileRulesetPath = dto.TileRulesetPath;
                map.SprSheetPath = dto.SprSheetPath;
                map.SprCellWidth = dto.SprCellWidth;
                map.SprCellHeight = dto.SprCellHeight;
                map.SprSpacing = dto.SprSpacing;
                map.SprMargin = dto.SprMargin;
                map.Origin = new Microsoft.Xna.Framework.Vector2(dto.OriginX, dto.OriginY);
                map.IsRaycastGeometry = dto.IsRaycastGeometry;
                map.FloorHeight = dto.FloorHeight;
                map.HasCeiling = dto.HasCeiling;
                map.CeilingHeight = dto.CeilingHeight;
                map.ScrollFactor = new Microsoft.Xna.Framework.Vector2(dto.ScrollFactorX, dto.ScrollFactorY);
                map.Tint = new Microsoft.Xna.Framework.Color(
                    (byte)MathF.Round(Math.Clamp(dto.TintR, 0f, 1f) * 255f),
                    (byte)MathF.Round(Math.Clamp(dto.TintG, 0f, 1f) * 255f),
                    (byte)MathF.Round(Math.Clamp(dto.TintB, 0f, 1f) * 255f));
                map.Opacity = Math.Clamp(dto.Opacity, 0f, 1f);
                map.GridType = dto.GridType;
                map.CollisionEnabled = dto.CollisionEnabled;
                map.TileProperties = dto.TileProperties ?? new Dictionary<int, int>();

                // 3. Resolve database reference against active scene BEFORE rebuilding grids
                if(activeScene != null)
                {
                    map.ResolveDatabase(activeScene);
                }
                map.TileIndexDataDictionary = new Dictionary<int, DataComponent>();
                if(dto.TileIndexDataDictionary != null && dto.TileIndexDataDictionary.Count > 0)
                {
                    if(map.TileDatabase?.ComponentDatabase == null)
                    {
                        if(strict)
                        {
                            throw new InvalidOperationException(
                                $"[TileMapSerializer] Map '{dto.MapName}' has tile data but database '{map.TileDatabaseName}' could not be resolved in '{absoluteFilePath}'.");
                        }
                    }
                    else
                    {
                        foreach(var kvp in dto.TileIndexDataDictionary)
                        {
                            int tileIdx = kvp.Key;
                            var rawObj = kvp.Value;
                            bool resolved = false;

                            if(rawObj is DataComponent directComp)
                            {
                                map.TileIndexDataDictionary[tileIdx] = directComp;
                                resolved = true;
                            }
                            else if(rawObj is IDictionary<object, object> yamlDict)
                            {
                                // Extract identifier/name fields saved in the YAML dictionary
                                string compName = yamlDict.TryGetValue("DisplayName", out var dn) ? dn?.ToString() :
                                                 (yamlDict.TryGetValue("Name", out var n) ? n?.ToString() : string.Empty);

                                string assetIdStr = yamlDict.TryGetValue("AssetID", out var id) ? id?.ToString() : string.Empty;

                                // Find matching live DataComponent from the map's resolved TileDatabase
                                var matchedDbComponent = map.TileDatabase.ComponentDatabase.Values.FirstOrDefault(c =>
                                    (Guid.TryParse(assetIdStr, out var g) && g != Guid.Empty && c.AssetID == g) ||
                                    (!string.IsNullOrEmpty(compName) && c.DisplayName.Equals(compName, StringComparison.OrdinalIgnoreCase))
                                );

                                if(matchedDbComponent != null)
                                {
                                    map.TileIndexDataDictionary[tileIdx] = matchedDbComponent;
                                    resolved = true;
                                }
                            }

                            if(strict && !resolved)
                            {
                                throw new InvalidOperationException(
                                    $"[TileMapSerializer] Tile data at index {tileIdx} in '{absoluteFilePath}' could not be resolved against database '{map.TileDatabaseName}'.");
                            }
                        }
                    }
                }
                // 4. Assign GridFlattened LAST, then rebuild the derived grid against the completed data map.
                map.GridFlattened = dto.GridFlattened ?? new List<int>();
                map.RebuildTileDataGrid();

                Log.Info($"[TileMapSerializer] Loaded map '{map.MapName}' from {absoluteFilePath}");
                return map;
            }
            catch(SerializationVersionException)
            {
                throw;
            }
            catch(InvalidOperationException)
            {
                throw;
            }
            catch(Exception ex)
            {
                Log.Error($"[TileMapSerializer] Failed to load map from {absoluteFilePath}: {ex.ToString()}");
                return null;
            }
        }
    }
}