// Pure model helpers for the Project Settings tool. The component edits a
// local draft of the `project.manifest.get` projection and saves it back
// through `project.manifest.save`; the backend applies only the editable
// fields (load-modify-save of the full manifest), so read-only fields must
// never leave this draft.

// Build platforms the tool can toggle; mirrors ProjectManifestCommands.KnownPlatforms.
export const PLATFORMS = ['Desktop', 'Android', 'Web'];

// Read-only fields shown by the tool but never sent on save (backend-owned).
export const READ_ONLY_FIELDS = ['lastUsedScene', 'registeredScenes'];

// Build the editable draft (strings for numeric inputs, booleans for toggles)
// from the project.manifest.get payload. Missing members fall back to ''.
export function draftFromPayload(payload) {
  const source = payload && typeof payload === 'object' ? payload : {};
  const rendering = source.rendering ?? {};
  const editor = source.editor ?? {};
  const content = source.content ?? {};
  return {
    projectName: stringField(source.projectName),
    startupScene: stringField(source.startupScene),
    targetPlatforms: platformSet(source.targetPlatforms),
    graphicsBackend: stringField(rendering.graphicsBackend),
    targetWidth: stringField(rendering.targetWidth),
    targetHeight: stringField(rendering.targetHeight),
    showCursorInPlay: rendering.showCursorInPlay !== false,
    gridSizeX: stringField(editor.gridSizeX),
    gridSizeY: stringField(editor.gridSizeY),
    showGrid: editor.showGrid !== false,
    gizmoMode: stringField(editor.gizmoMode),
    audioMixer: stringField(source.audioMixer),
    audioSoftwareMixing: source.audioSoftwareMixing === true,
    categoryNames: categoryNameList(source.physics?.categoryNames),
    contentRoot: stringField(content.contentRoot),
    assetsRoot: stringField(content.assetsRoot),
    scriptSourceRoot: stringField(content.scriptSourceRoot),
    scriptOutputRoot: stringField(content.scriptOutputRoot),
    scenesRoot: stringField(content.scenesRoot),
    databasesRoot: stringField(content.databasesRoot),
    contentTargetPlatform: stringField(content.targetPlatform),
  };
}

// Build the `project` save payload from the draft. Read-only fields are
// dropped; numeric fields become integers, and blank/invalid numbers are
// omitted so the backend keeps the authored value.
export function savePayloadFromDraft(draft) {
  const source = draft && typeof draft === 'object' ? draft : {};
  const payload = {
    projectName: stringField(source.projectName),
    startupScene: stringField(source.startupScene),
    targetPlatforms: platformList(source.targetPlatforms),
    rendering: {
      graphicsBackend: stringField(source.graphicsBackend),
      targetWidth: optionalInt(source.targetWidth),
      targetHeight: optionalInt(source.targetHeight),
      showCursorInPlay: source.showCursorInPlay === true,
    },
    editor: {
      gridSizeX: optionalInt(source.gridSizeX),
      gridSizeY: optionalInt(source.gridSizeY),
      showGrid: source.showGrid === true,
      gizmoMode: stringField(source.gizmoMode),
    },
    audioMixer: stringField(source.audioMixer),
    audioSoftwareMixing: source.audioSoftwareMixing === true,
    physics: {
      // All 31 bits are sent (empty string = unnamed → CatN fallback) so a
      // cleared name removes the saved entry instead of keeping it.
      categoryNames: categoryNamePayload(source.categoryNames),
    },
    content: {
      contentRoot: stringField(source.contentRoot),
      assetsRoot: stringField(source.assetsRoot),
      scriptSourceRoot: stringField(source.scriptSourceRoot),
      scriptOutputRoot: stringField(source.scriptOutputRoot),
      scenesRoot: stringField(source.scenesRoot),
      databasesRoot: stringField(source.databasesRoot),
      targetPlatform: stringField(source.contentTargetPlatform),
    },
  };

  for (const field of READ_ONLY_FIELDS) {
    delete payload[field];
  }

  return payload;
}

// Keep only the known platforms, canonical casing, in declaration order.
export function platformList(value) {
  const set = platformSet(value);
  return PLATFORMS.filter((platform) => set.has(platform));
}

// Draft-side representation of the enabled platforms: a Set of known ids.
export function platformSet(value) {
  const source = Array.isArray(value) ? value : [];
  const requested = new Set(
    source.filter((item) => typeof item === 'string')
      .map((item) => item.trim().toLowerCase()),
  );
  return new Set(PLATFORMS.filter((platform) => requested.has(platform.toLowerCase())));
}

function stringField(value) {
  if (typeof value === 'string') return value;
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  return '';
}

// Blank or non-integer input → null, which tells the backend to keep the
// authored value (mirrors project.rendering.set's nullable-field behavior).
function optionalInt(value) {
  if (typeof value === 'number') {
    return Number.isInteger(value) ? value : null;
  }

  const text = stringField(value).trim();
  if (!text) return null;
  const parsed = Number(text);
  return Number.isInteger(parsed) ? parsed : null;
}

// Number of collision category bits the Aether.Physics2D Category enum exposes
// (Cat1..Cat31). Mirrors PhysicsSettingsDto; extra entries are dropped on save.
export const CATEGORY_BIT_COUNT = 31;

// Draft-side category names: exactly 31 editable strings ('' = unnamed, the
// inspector then shows the enum member name as fallback).
export function categoryNameList(value) {
  const source = Array.isArray(value) ? value : [];
  const names = [];
  for (let index = 0; index < CATEGORY_BIT_COUNT; index += 1) {
    names.push(stringField(source[index]));
  }
  return names;
}

// Save-side payload: trimmed strings, blanks kept as '' so the backend clears
// (Normalize maps empty entries to null → CatN fallback in the inspector).
export function categoryNamePayload(value) {
  const source = Array.isArray(value) ? value : [];
  const names = [];
  for (let index = 0; index < CATEGORY_BIT_COUNT; index += 1) {
    names.push(stringField(source[index]).trim());
  }
  return names;
}
