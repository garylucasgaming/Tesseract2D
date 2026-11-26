# 10 — Known Issues

This is the consolidated catalogue of gotchas, inconsistencies, and half-implemented behaviours found across the codebase. Each entry has a source citation so you can verify the current state. Subsystem docs contain deeper explanation: this file is the quick lookup and the "why does this behave oddly?" index.

**Status:** `Partial` — the engine works, but many of these are load-bearing quirks rather than cosmetic bugs.

> Line numbers reflect the snapshot this documentation was written against. If a citation looks off by a few lines, search by member name.

## 1. ECS and queries

| Issue | Detail | Source |
|---|---|---|
| **Resolved (P1-4, add paths):** Component `isEnabled` default | Both `AddComponent<T>()` and `AddComponent(GameComponent)` register the component before setting `isEnabled = true`; duplicate non-generic adds are rejected before hooks and unchanged assignments are ignored. `entity.isActive` remains the separate system cache gate. Non-generic removal still does not disable the component. | `Engine/ECS/GameObject.cs:213-250`, `:326-337`; `Engine/ECS/GameComponent.cs:46-64`; `Engine/ECS/Managers/SystemsManager.cs:291` |
| Two different enable hooks (by design) | `GameComponent.OnEnabled/OnDisabled` and `ScriptComponent.OnEnable/OnDisable` are separate contracts; `ScriptComponent` is a MonoBehaviour-like subsystem driven by `ScriptComponentSystem`. Do not merge them. | `Engine/ECS/GameComponent.cs:70-76`; `Engine/ECS/Components/ScriptComponent.cs:19-33`; `Engine/ECS/Systems/ScriptComponentSystem.cs:28-66` |
| `Has<T>` vs `HasComponent<T>` semantics (by design) | `Query.Has<T>` is polymorphic (`IsAssignableFrom`) for systems; `GameObject.HasComponent<T>` and `EntityManager` buckets are exact-type. `QueryTests` pins the distinction. | `Engine/ECS/Query.cs:46-55`; `Engine/ECS/GameObject.cs:272-281`; `Engine/ECS/Managers/EntityManager.cs:184-195`; `Engine.Tests/QueryTests.cs:9` |
| Query evaluation does not use component buckets | `EntityManager.GetQuery` re-scans all entities; the type buckets service a different lookup API. The manifest's "high-speed buckets" claim does not describe `Query`. | `Engine/ECS/Managers/EntityManager.cs:214-228`, `Engine/ECS/Query.cs`, `Engine/Engine_Manifest.txt:17` |
| **Resolved (P1-2):** System caches are add-only | Warm `HashSet<GameObject>` caches now add or evict entities from `entity.isActive && RequiredComponents.IsMatched(entity)`. Activation changes are republished by `EntityManager` and routed through `GameScene`. `GameComponent.isEnabled` is still intentionally outside the cache gate. | `Engine/ECS/Managers/SystemsManager.cs:283-317`, `Engine/ECS/GameScene.cs:85-90`, `Engine/ECS/Managers/EntityManager.cs:27`, `:45`, `:95`, `:149-155` |
| `EntityUpdate` systems get zero delta | `OnEntityChanged` passes `deltaTime = 0` and `playModeActive = true` by default. | `Engine/ECS/Managers/SystemsManager.cs:283` |
| **Resolved (P0-6):** `FixedUpdate` accumulator | The timer subtracts `UpdateInterval`, passes the fixed interval to the system, caps catch-up at 8 ticks while keeping the sub-interval remainder, and guards non-positive intervals. | `Engine/ECS/Managers/SystemsManager.cs:24`, `:171-193` |
| **Resolved (P1-7):** `AddChild` registration | `AddChild` delegates to `SetParent`, registers unregistered children with the scene, rejects cycles, and `RemoveChild` clears `ParentId` and fires the child's `ParentChangedEvent`. | `Engine/ECS/GameObject.cs:78-124`, `:170-206`; `Engine.Tests/HierarchyRegistrationTests.cs:9-97` |
| `GameComponent.Parent` setter is a no-op | Declared but does nothing. | `Engine/ECS/GameComponent.cs:39-41` |
| `TransformComponent` cannot be removed | Both generic and non-generic removal paths guard it. | `GameObject.cs:307-308`, `:328-329` |
| No `OnDestroy` hook | `GameObject.Destroy()` unregisters/unlinks and resets script `hasStarted`, but does not call a destruction callback. | `GameObject.cs:370-401` |
| **Resolved (P2-5):** Lifecycle manager hooks had no call sites | `SceneManager` now initializes/updates active managers and shuts down all registered managers on deactivation, unload, or host shutdown; duplicate calls are suppressed (`Engine/Runtime/SceneManager.cs:143-184`, `Engine/Runtime/GameHost.cs:340-349`). `IsPersistent` is still intentionally inert. See [12-future-roadmap.md §3.7](12-future-roadmap.md). | `Engine/Runtime/GameManager.cs:11-37`, `Engine/Runtime/SceneManager.cs:143-184`, `Engine/Runtime/GameHost.cs:340-349` |
| **Resolved (P1-9):** Scene-switch state was not reset | `resetContextSceneInManagers()` is now an alias for the canonical `FinalizeInitialization()`, which rebinds contexts and rebuilds warm caches. `InitializeManagers()` is idempotent for managers, events, and database loading, and `SceneSerializer.LoadScene` finalizes before returning. | `Engine/ECS/GameScene.cs:80-124`, `:126-137`, `:286-289`; `Engine/ECS/Managers/SystemsManager.cs:122-150`; `Engine/Serialization/SceneSerializer.cs:337` |
| `GameSpace.ActiveScene` is never assigned | `GameSpace` is metadata only; `GameHost` refreshes `IEngineContext.ActiveScene` from the `SceneManager` active set, and the WinForms `ActiveLoadedScene` bridge reads/writes the same context field. | `Engine/ECS/GameSpace.cs:22-27`; `Engine/Runtime/GameHost.cs:450-453`; `Engine/Runtime/SceneManager.cs:47`; `Editor/Services/EditorContextManager.cs:82-86` |

See [02-ecs.md](02-ecs.md) for the mechanics behind these.

## 2. Physics (Aether)

| Issue | Detail | Source |
|---|---|---|
| **Resolved (P1-10):** One-shot body initialization | `InitializeEntity` runs for each matching entity on every tick and is guarded per body and per collider, so late spawns and late-added colliders join the next simulation step. | `Engine/ECS/Systems/PhysicsSystem.cs:75-109`, `:133-137` |
| **Resolved (P1-10):** Transform → body sync was missing | Before `Step`, a changed transform is pushed to the Aether body using `WorldPosition / PixelsPerMeter` with position/rotation epsilons; after `Step`, dynamics/kinematics write pose back to the transform. | `Engine/ECS/Systems/PhysicsSystem.cs:139-172` |
| **Resolved (P1-10):** One collider per body assumed | Initialization now loops over every `ColliderComponent` on the entity and attaches each fixture. | `Engine/ECS/Systems/PhysicsSystem.cs:95-98` |
| `ColliderComponent.Offset` is unused | Declared but not applied. | `Engine/ECS/ColliderComponent.cs` |
| Collision callbacks lose the other party (deferred sub-item) | Callback type is `Action<GameObject>` and receives the owner, not the collider/contact that was hit. No contact payload. Signature change tracked in [13-refactor-todo.md](13-refactor-todo.md). | `Engine/ECS/ColliderComponent.cs:98-101`, `:138-159` |
| Physics does not run in editor | `PhysicsSystem` has `UsedInEditor = false`; the editor drives a fixed-step accumulator only in play mode. | `Engine/ECS/Systems/PhysicsSystem.cs:44-45`, `Editor/MGWindowControl.cs:92-111` |

## 3. Runtime and boot

| Issue | Detail | Source |
|---|---|---|
| Serialized disk loading is host-owned | The old static `SceneManager` slots, `AddScene`/`LoadFirstScene`/`SetNextScene`/`LoadNextScene`, and empty `LoadScene`/`PreLoadScene` methods were replaced by an instance registry. `GameHost.LoadScene`/`LoadManifestScenes` call `SceneSerializer.LoadScene`; `SceneManager` never touches disk (`Engine/Runtime/GameHost.cs:81-189`). | `Engine/Runtime/SceneManager.cs:15-141`; `Engine/Runtime/GameHost.cs:81-189` |
| **Superseded (P0-7):** `SetNextScene` key/Count mismatch | The old sorted-key fix belonged to the removed static active/next API. Deterministic order is now load-order then name in `GetActiveScenes`, with duplicate load orders rejected. | `Engine/Runtime/SceneManager.cs:51-67`, `:186-192` |
| `GameManager.IsPersistent` is unused | Declared but intentionally inert: persistent managers are shut down like any other. | `Engine/Runtime/GameManager.cs:21`, `Engine/Runtime/SceneManager.cs:168-184`, `Engine.Tests/HeadlessHostTests.cs:124-140` |
| **Resolved (P2-5):** No standalone boot path | DesktopGL `Game1` constructs `EngineContext`, `SessionGlobals`, and `GameHost`; `TESSERACT2D_SCENE` is an explicit override that boots without requiring a readable manifest, and otherwise a manifest under `TESSERACT2D_PROJECT_ROOT` boots registered scenes through `LoadManifestScenes` (`Engine.Desktop/Game1.cs:35-105`). Runtime asset loading and a GUI visual pass remain unverified. | `Engine.Desktop/Game1.cs:35-138`, `Engine/Runtime/GameHost.cs:130-189` |
| Platform hosts are mixed maturity | Desktop now boots the shared host and can load manifest scenes; iOS/Android/Web and `Engine.Gameplay` remain template stubs. | `Engine.Desktop/Game1.cs:35-105`; `Engine.Ios/Game1.cs:23`; `Engine.Web/Engine.WebGame.cs:37` |
| `MockGame` has no in-repo call sites — this is intentional | It is a pure sentinel `Game` for an experimental MonoGame dev-branch content builder that requires a `Game` reference but does not use that instance's state or folder. The class performs no work of its own; do not try to wire behaviour into it. The in-code XML comment now states this too. The consumer is external, so it is **not** dead code despite having no local callers. The dev branch is ~5 months old as of this doc and may be obsolete upstream. | `Engine/Utilities/MockGame.cs:26-45`, comment at `:26-29` |
| **Resolved (P2-4):** `Globals` was static process-wide | `SessionGlobals` owns per-session `InputManager`, `EditorCamera`, and `Viewport` (`Engine/Runtime/SessionGlobals.cs:11-41`); `Globals.Current` remains a compatibility shim for not-yet-injected callers. | `Engine/Runtime/SessionGlobals.cs:11-41`, `Engine/Runtime/Globals.cs` |

See [05-runtime.md](05-runtime.md).

## 4. Projects, manifest, and content

> **Scope note:** the content-related rows below describe the **checked-in** MonoGame configuration. The author's experimental dev-branch pipeline auto-registers new files in the `.mgcb` list and hot-reloads assets, so some of these (stale `BuildContent.targets`, the `ContentOutPut` typo, empty `.mgcb` manifests) may not apply in practice. See [09-build-and-content.md §4.4](09-build-and-content.md).

> **Resolved (P0-1):** `LoadManifest` used to append `Content/ProjectManifest.db` to an already-complete path. It now takes the full manifest path and delegates to `ProjectManifestSerializer.Load` (`Editor/Tesseract2DLauncher.cs:319-332`), so the launcher's existing call sites at `:109` and `:303` read real manifest values instead of falling back to `null`. The launcher also prefers the manifest's `ProjectName` for history (`:111`). See the [archived P0 hardening notes](archive/11-health-todo.md).

> **Resolved (P0-2) / Alpha Phase 2:** `ProjectDirectoryFactory.CreateNewProject` calls `ProjectManifest.CreateInitialManifest` (`Engine/Serialization/ProjectDirectoryFactory.cs:22`, `:72-74`) instead of writing `"{}"`; the launcher passes its selected platforms (`Editor/Tesseract2DLauncher.cs:45`). New projects get a version-1 manifest with `Main.scene` registered and selected as startup (`Engine/Serialization/ProjectManifest.cs:100-118`). The author's three saved test projects now use the same v1 schema; back them up before additive schema changes. See the [archived P0 hardening notes](archive/11-health-todo.md).

| Issue | Detail | Source |
|---|---|---|
| Manifest fields are read but not fully authored in WinForms | `CurrentProjectManifest` now drives `EngineContext` paths and project name; the editor mounts it via the shared serializer and opens its startup scene, but has no UI for quality tier/backend/preferences/content roots. | `Engine/Runtime/EngineContext.cs:56-58`, `:67-93`; `Editor/Services/EditorContextManager.cs:91-120`; `Editor/Form1.cs:338-360` |
| Unused local in project creation | `globalSystemsGo` is created but never added to the scene, so it is not serialized. | `ProjectDirectoryFactory.cs:103-106` |
| Stale checked-in scene | `HierarchyTest.scene` is old JSON with `id`/`Components`/`Children` keys, not the current `SceneDataDto` YAML schema. Valid current-format samples now also exist in `Engine.Tests/TestContent/Fonts/`; see the [archived verification assets](archive/11-health-todo.md). | `SavedGameProjectData/Content/Scenes/HierarchyTest.scene:1-35`, `Engine.Tests/TestContent/Fonts/README.md:7-18` |
| **Resolved (P1-1b):** No current-format content samples | Sanitized current-format `.scene`, map YAML, populated `.database`, short-name script, and populated manifest are checked in under `Engine.Tests/TestContent/Fonts/`. | `Engine.Tests/TestContent/Fonts/README.md:7-18` |
| Content builder skips `*.database` | Wildcards copy `*.yml`, `*.cs`, `*.scene`, `*.prefab`, `*.data` — but not `*.database`. | `Engine.Content/Builder/DynamicBuilder.cs:43-55` |
| Content path conventions conflict | Editor content root `Content/Bin/Content`, builder output `Content/Bin`, and `AssetManager` under `BinPath/Content/Assets` still disagree. Scene/script/database roots are manifest-aware, but built asset lookup is not fully unified. | `Editor/Form1.cs:335-336`, `:403`, `Engine/Utilities/AssetManager.cs:108-123`, `Engine/Runtime/ProjectLayout.cs:50-114` |
| `BuildContent.targets` has unreplaced placeholders | Contains `___SafeGameName___` and is not imported. | `Engine.Content/BuildContent.targets:6-10` |
| Desktop project has path typos | `ContentOutPut` vs `$(ContentOutput)`, and `-s Assets` with no such folder. | `Engine.Desktop/Engine.Desktop.csproj:33-40` |
| Hardcoded developer sandbox | `AssetPathProvider` ascends four directories from the binary and pins `SavedGameProjectData`. | `Engine/Utilities/AssetPathProvider.cs:20-38` |
| **Resolved (P0-9):** Editor solution metadata | `Editor/Editor.sln:6` now references `Engine.Editor.csproj` with the main solution's editor project GUID. | `Editor/Editor.sln` |
| **Resolved (P0-9):** Web solution GUID mismatch | `Engine.Web/Engine.Web.sln:6` now uses the same Web project GUID as `Tesseract2D.sln:14`. | `Engine.Web/Engine.Web.sln` |
| **Resolved (P3-1):** CI runs the headless xUnit suite | `scripts/build.ps1:23-50` builds `Engine.Core`, `Engine.Content`, `Editor`, and `Engine.Desktop`, then runs `Engine.Tests` with TRX output; `.github/workflows/ci.yml:7-29` runs it on `windows-latest` using root `global.json`. The current local suite has 107 facts, including manifest/path, null-normalization, rooted-path, invalid-startup, additive-scene, and duplicate-assembly-identity coverage (`Engine.Tests/ManifestSceneLoadingTests.cs:9-316`, `Engine.Tests/ProjectManifestSerializerTests.cs:9-200`, `Engine.Tests/HeadlessHostTests.cs:9-208`, `Engine.Tests/TypeResolverTests.cs:53-140`). Portable fixtures live in `Engine.Tests/TestContent/Fonts/README.md:1-27`; saved-project integration remains a separate manual check — see the [archived verification assets](archive/11-health-todo.md). | `scripts/build.ps1:23-50`, `.github/workflows/ci.yml:7-29`, `Engine.Tests/Engine.Tests.csproj`, `global.json` |
| Full solution build needs mobile workloads | `dotnet build Tesseract2D.sln` fails on Windows without .NET 9 iOS/Android workloads. Build individual projects. | `Engine.Ios/`, `Engine.Android/` project files |
| **Resolved:** Gameplay reload duplicated assemblies in the default load context | `ScriptCompiler` no longer reloads assemblies after a build, the launcher no longer preloads with `Assembly.LoadFrom`, and `ReloadProjectAssemblies()` only refreshes the cached list and resolver cache. `LoadGameplayAssembly` is the single load path: it swaps a collectible `AssemblyLoadContext` and marks it preferred in `TypeResolver`, which resolves matching assembly-qualified names from that context and collapses same-identity duplicates. Failed builds keep the current assembly; a failed startup build may byte-load the existing canonical DLL through the same manager. Genuinely distinct same-name types are still warned and skipped. | `Editor/Utilities/ScriptCompiler.cs:64-74`, `Editor/Tesseract2DLauncher.cs:118-134`, `Editor/Form1.cs:1000-1023`, `Editor/Utilities/ScriptAssenblyManager.cs:23-63`, `:66-80`, `Engine/Utilities/TypeResolver.cs:27-47`, `:157-177`, `:198-230` |

See [03-projects-and-serialization.md](03-projects-and-serialization.md) and [09-build-and-content.md](09-build-and-content.md).

## 5. Serialization

| Issue | Detail | Source |
|---|---|---|
| **Resolved (P1-6):** No versioning or strict failure | Scene/entity/map/database DTOs now declare `Version` (default `1`); future versions throw a path-bearing `SerializationVersionException`, stale versions warn, and opt-in strict mode fails on malformed IDs/types and unresolvable map tile rows. Default mode still recovers. Unknown fields remain ignored and there is no migration hook. | `Engine/Serialization/SerializationVersion.cs:12-22`, `Engine/Serialization/SerializationVersionException.cs:9`, `Engine/Serialization/SceneSerializer.cs:143`, `:151-162`; `Engine/Serialization/GameObjectSerializer.cs:28-59`; `Engine/Serialization/TileMapSerializer.cs:106-204`; `Engine/Serialization/DatabaseSerializer.cs:98`, `:100-110`, `:125-134`, `:153-158` |
| Unsupported values are silently dropped | `ExportValue` returns null for anything outside primitives/enums/Vector2/known `$ref`s/lists; component import swallows errors. | `ComponentSerializer.cs:72-139`, `:194-198` |
| **Resolved (P1-3):** Two type resolvers with different rules | `TypeResolver.FindType` is now the only serialized type resolver; scene manager/system names use it with `GameManager`/`GameSystem` constraints. Unknown, wrong-base, and ambiguous full/short names are warned and skipped by default; strict mode throws instead. | `Engine/Utilities/TypeResolver.cs:14-133`, `Engine/Serialization/SceneSerializer.cs:215-279` |
| **Resolved (P1-3):** `TypeResolver` cache can go stale | `TypeResolver.ClearCache()` drops cached `Type` references; `SetPreferredAssembly` clears the cache too. The editor calls these after gameplay assembly load, reload, and unload, and same-identity duplicates no longer create false ambiguity. | `Engine/Utilities/TypeResolver.cs:135-141`, `:148-155`, `Editor/Utilities/ScriptAssenblyManager.cs:44-45`, `:61`, `:72` |
| `[Ignore]` detection is by attribute name string | `ShouldIgnore` checks `attr.GetType().Name == "IgnoreAttribute"`; `[Browsable(false)]` and `[DatabaseIgnore]` do not affect serialization. | `ComponentSerializer.cs:17-27` |
| Private backing fields are not serialized | Serializer uses `BindingFlags.Public \| BindingFlags.Instance`, despite template comments saying otherwise. | `ComponentSerializer.cs:15`, `Editor/Templates/.cs/DataComponent.tmpl:36-38` |
| Component references match by short name only | Case-insensitive short `Name`, no namespace — collisions possible. | `ComponentSerializer.cs:266` |
| **Resolved (P0-5):** Unguarded GUID parsing | Scene, entity, parent, and database IDs now use `Guid.TryParse` with warnings and recovery values by default. Invalid scene/entity/database IDs get generated GUIDs; invalid parent IDs become `Guid.Empty`. Strict mode throws instead. Component references are paired to imported entities by index so recovered entity IDs still resolve. | `Engine/Serialization/SceneSerializer.cs:151-162`, `:312-330`; `Engine/Serialization/GameObjectSerializer.cs:32-54`; `Engine/Serialization/DatabaseSerializer.cs:100-110` |
| Active map index clamp asymmetry | Save clamps `ActiveMapIndex`; load assigns directly. | `Engine/Serialization/SceneSerializer.cs:101`, `:207` |
| Built-in systems are hardcoded out of YAML | Seven concrete types are excluded from serialized custom systems. | `SceneSerializer.cs:112-121` |
| **Resolved (P1-8):** Map tile-data rebind was incomplete | `SaveMap` now emits `TileIndexDataDictionary` with explicit `AssetID`s; `LoadMap` rebinds by `AssetID`/`DisplayName` and rebuilds the derived per-tile grid after the final grid assignment. | `Engine/Serialization/TileMapSerializer.cs:57-86`, `:145-200`; `Engine.Tests/MapRoundTripTests.cs:11-152` |
| `TileMapSerializer` calls `IgnoreFields()` | Serialization ignores fields, which can surprise field-based DTOs. | `TileMapSerializer.cs:47-50` |

## 6. Databases

| Issue | Detail | Source |
|---|---|---|
| Generic database references do not round-trip | `DatabaseReference` (type `Database`) is omitted; `DataReference` (type `DataComponent`) is written as a GameComponent `$ref` with empty owner ID and cannot resolve to a row. | `ComponentSerializer.cs:72-139`, `:255-272` |
| **Resolved (P2-2):** Runtime loading depended on editor path | `GameScene.Database` is injected or created locally; `GameScene.InitializeManagers` loads from `Context.DatabasePath` through an injected `DatabaseManager`, and `Map.ResolveDatabase` reads only `activeScene.Database`. | `Engine/ECS/GameScene.cs:62-83`, `:105-123`; `Engine/Gameplay/Map.cs:328-344`; `Engine/Serialization/SceneSerializer.cs:147`, `:169` |
| `DatabaseType` stored as short name | Still written as `Type.Name`, but viewer selection and row creation now route through `TypeResolver.FindType`, so short names and assembly-qualified names use the same preferred-assembly resolution. | `Editor/DatabaseViewer.cs:111-112`, `:351`; `Engine/Utilities/TypeResolver.cs:14-133` |
| Duplicate display names survive suffixing | YAML keys strip spaces and gain `_1`, `_2`, but `DisplayName` stays the same after load. | `DatabaseSerializer.cs:62-74` |
| `GetComponent(string)` is case-sensitive | Editor converters are generally case-insensitive — inconsistent. | `Engine/Collections/Database.cs:32-42` |
| `Clone()` is shallow | `MemberwiseClone()` on `DataComponent`. | `Engine/ECS/Components/DataComponent.cs:50-53` |
| Unresolved `DataType` drops the whole database | Logged and returns null. | `DatabaseSerializer.cs:125-134` |
| `[DatabaseIgnore]` is grid-only | It does not hide fields from serialization — `[Ignore]` does. | `Editor/DatabaseViewer.cs:225-230`, `ComponentSerializer.cs:17-27` |

See [04-databases.md](04-databases.md).

## 7. GameEvent

| Issue | Detail | Source |
|---|---|---|
| Editor uses short names, converter uses full names | Runtime accepts both, but metadata/DTO contracts should standardize. | `Editor/PropertyWrappers/GameEventPropertyDescriptor.cs:135`, `GameEventTypeConverter.cs:39`, `Engine/Runtime/GameEvent.cs:52-54` |
| Method filtering differs | Editor dropdowns use `DeclaredOnly`; runtime search does not. Inherited methods can invoke but not be picked. | `GameEventPropertyDescriptor.cs:157-160`, `GameEvent.cs:58-64` |
| Cached delegates can go stale | Cleared only on error, not when target references change. | `GameEvent.cs:33-45`, `:71-81` |
| Limited signature support | Only public instance zero-argument `void` methods; no args, return values, async, or event args. | `GameEvent.cs:28-76` |
| Errors are logged and swallowed | No exception surfaces to the caller. | `GameEvent.cs:39-43`, `:71-75` |

## 8. Editor and the engine/editor boundary

| Issue | Detail | Source |
|---|---|---|
| **Resolved (P2-1):** `EditorContextManager` lived in `Engine.Core` | The concrete bridge now lives in the editor assembly and forwards to `EngineContext.Current`; engine code uses injected `IEngineContext` and `SessionGlobals`, and the bridge now mounts the shared manifest. | `Editor/Services/EditorContextManager.cs:10-17`, `:91-120`; `Engine/Runtime/EngineContext.cs:13-43`, `:67-93`; `Engine/Runtime/SessionGlobals.cs:11-41`; `Engine/Engine_Manifest.txt:4` |
| **Resolved (P2-1/P2-2/P2-3):** Core read editor state | Database loading uses injected `DatabaseManager`, runtime-created ownership is explicit, map databases come from `GameScene.Database`, and asset paths use injected/default `IEngineContext`. Static bridges remain only for frozen WinForms callers. | `Engine/ECS/GameScene.cs:62-83`, `:153-172`; `Engine/Gameplay/Map.cs:328-344`; `Engine/Utilities/AssetManager.cs:60`, `:113` |
| Dirty tracking is inconsistent | Set from property edits, tile paint, map changes — but not from component add, most hierarchy edits, or gizmo drags. `SaveScene()` also writes `_needsToBeSaved = false` directly, bypassing the setter's title refresh. | `Editor/Form1.cs:78-92`, `:1110-1116`, `:642`, `EditorInputService.cs:634-640`, `Form1.cs:2108-2170`, `Form1.SceneHierarchy.cs:139-345` |
| **Resolved (P0-4):** Converter filenames now match their classes | `DatabaseReferenceDropdownConverter.cs` declares `DatabaseReferenceDropdownConverter` and `GameEventTypeConverter.cs` declares `GameEventTypeConverter`; their call sites in `FilteredPropertyWrapper` and `GameEventPropertyDescriptor` were updated. | `Editor/PropertyWrappers/DatabaseReferenceDropdownConverter.cs:14`, `GameEventTypeConverter.cs:13`, `Editor/FilteredPropertyWrapper.cs:110`, `Editor/PropertyWrappers/GameEventPropertyDescriptor.cs:33` |
| Two inspector build paths | `RebuildInspectorPanel` creates a new `FlowLayoutPanel`, while hierarchy `AfterSelect` rebuilds the designer's `InspectorFlowPanel`; selection can be cleared mid-flight by `ComponentCardFactory.ClearSelection()`. | `Editor/Form1.cs:832-925`, `:884-890`, `Editor/Form1.SceneHierarchy.cs:549-586` |
| Hot reload does not rehydrate live instances (policy chosen) | The host explicitly reports `ReloadRequired` after an assembly swap and clears it only after `scene.reload`. WinForms still just reloads the assembly and refreshes the UI; it is not wired to the new host event. Attached scenes without a file path refuse `scene.reload`. | `Engine/Runtime/GameHost.cs:249-252`, `:257-288`, `:455-462`; `Editor/Form1.cs:216-260` |
| `PropertyGrid` internals are reflected into | `ComponentCardFactory` reaches private fields (`gridView`, `edit`, `dropDownHolder`, `MoveSplitterTo`) — fragile across .NET versions. | `Editor/ComponentCardFactory.cs:201-338` |
| **Resolved:** Two assembly-loading paths | The launcher no longer loads gameplay DLLs. `ScriptAssemblyManager` is the only loader; `Form1` handles startup build, failed-build fallback, and hot-reload success through it. | `Editor/Tesseract2DLauncher.cs:118-134`, `Editor/Form1.cs:232-250`, `:981-1024`, `Editor/Utilities/ScriptAssenblyManager.cs:23-63` |
| Two inspector-build paths | Form-level and hierarchy-level card builders duplicate logic. | `Editor/Form1.cs:832-925`, `Editor/Form1.SceneHierarchy.cs:549-586` |
| Filename is misspelled | `ScriptAssenblyManager.cs` (missing `e`) — preserve it when referencing. | `Editor/Utilities/ScriptAssenblyManager.cs` |
| Theme is disabled | `ApplySynthwaveTheme` is commented out in the launcher. | `Editor/Tesseract2DLauncher.cs:24` |
| Stopping simulation reloads from disk | Stop reloads the saved `.scene` rather than restoring in-memory state; unsaved changes are lost. | `Editor/Form1.cs:2201-2283` |
| No editor API | No editor service of any kind exists. The chosen replacement is a .NET console host with a Photino message bridge and a native MonoGame viewport — not HTTP/WebSocket/SignalR. | repository scan; see [08-react-editor-boundary.md](08-react-editor-boundary.md) and [12-future-roadmap.md Phase 5](12-future-roadmap.md) |

See [07-editor-internals.md](07-editor-internals.md) for the editor mechanics and [01-architecture.md](01-architecture.md) for the boundary discussion.

## 9. Authoring and templates

| Issue | Detail | Source |
|---|---|---|
| Template comments drift from code | Private backing fields are claimed serializable; they are not. Template prose describes intent, not guaranteed behaviour. | `Editor/Templates/.cs/DataComponent.tmpl:36-38`, `ComponentSerializer.cs:15` |
| Template folder requires the dot | `CodeTemplateGenerator` builds `Editor/Templates/<language>/<type>.tmpl`; the real folder is `.cs`, so callers must pass `".cs"`. A miss writes empty content. | `Editor/Utilities/CodeTemplateGenerator.cs:18-35` |
| **Resolved (P0-3):** New System template wrote an empty file | The project-explorer menu now passes `SystemComponent`, matching `Editor/Templates/.cs/SystemComponent.tmpl` (`Editor/Form1.ProjectExplorer.cs:95`). A generated sample compiled with only the template's pre-existing nullability warning. | `Editor/Form1.ProjectExplorer.cs:95`, `Editor/Utilities/CodeTemplateGenerator.cs:20-35` |
| **Resolved (P3-2):** Script source vs. compile vs. watch paths disagreed | `ProjectPaths` defines the canonical script root and output fallback; `EngineContext.ScriptOutputPath` applies the manifest override when present. Generator, watcher, compiler, and the startup failed-build fallback consume that context path; the launcher no longer scans it for assemblies. | `Engine/Runtime/ProjectPaths.cs:12-43`; `Engine/Runtime/EngineContext.cs:83-86`; `Engine/Runtime/ProjectLayout.cs:95-114`; `Editor/Utilities/SolutionGenerator.cs:10-41`; `Editor/Form1.cs:173-199`, `:1011-1020`; `Editor/Utilities/ScriptCompiler.cs:21-77`; `Editor/Tesseract2DLauncher.cs:118-134` |
| `Engine.Gameplay` is a placeholder | Contains only `testSystem.cs`; not a real game. | `Engine.Gameplay/` |
| GISM is abandoned | Custom markup experiment, not in the solution. Ignore it. | `GISM/` |

See [06-authoring-guide.md](06-authoring-guide.md).

## See also

- [00-status-and-scope.md](00-status-and-scope.md) — maturity matrix
- [01-architecture.md](01-architecture.md) — stated vs. actual separation
- Every subsystem doc has its own shorter "Gotchas / Known Limitations" section
