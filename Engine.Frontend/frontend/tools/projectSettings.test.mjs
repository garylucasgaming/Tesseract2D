import test from 'node:test';
import assert from 'node:assert/strict';
import {
  CATEGORY_BIT_COUNT,
  PLATFORMS,
  categoryNameList,
  categoryNamePayload,
  draftFromPayload,
  platformList,
  platformSet,
  savePayloadFromDraft,
} from '../src/projectSettings.js';

test('draftFromPayload maps the projection onto editable draft fields', () => {
  const draft = draftFromPayload({
    projectName: 'Demo',
    startupScene: 'Main',
    lastUsedScene: 'Content/Assets/Scenes/Level1.scene',
    registeredScenes: ['a', 'b'],
    targetPlatforms: ['Desktop', 'Android'],
    rendering: { graphicsBackend: 'DesktopGL', targetWidth: 1280, targetHeight: 720 },
    editor: { gridSizeX: 2, gridSizeY: 1, showGrid: true, gizmoMode: 'Transform' },
    audioMixer: '',
    audioSoftwareMixing: false,
    content: {
      contentRoot: 'Content',
      targetPlatform: 'Desktop',
    },
  });

  assert.equal(draft.projectName, 'Demo');
  assert.equal(draft.startupScene, 'Main');
  assert.equal(draft.targetWidth, '1280');
  assert.equal(draft.gridSizeX, '2');
  assert.equal(draft.showGrid, true);
  assert.equal(draft.gizmoMode, 'Transform');
  assert.equal(draft.audioSoftwareMixing, false);
  assert.equal(draft.showCursorInPlay, true);
  assert.equal(draft.contentRoot, 'Content');
  assert.equal(draft.scriptOutputRoot, '');
  assert.equal(draft.contentTargetPlatform, 'Desktop');
  assert.deepEqual([...draft.targetPlatforms].sort(), ['Android', 'Desktop']);
});

test('draftFromPayload tolerates missing or malformed payloads', () => {  for (const payload of [undefined, null, 'nope', {}]) {
    const draft = draftFromPayload(payload);
    assert.equal(draft.projectName, '');
    assert.equal(draft.targetWidth, '');
    assert.equal(draft.showGrid, true);
    assert.equal(draft.audioSoftwareMixing, false);
    assert.equal(draft.targetPlatforms.size, 0);
  }
});

test('savePayloadFromDraft drops read-only fields and edits only the exposed set', () => {
  const draft = draftFromPayload({
    projectName: 'Demo',
    lastUsedScene: 'Content/Assets/Scenes/Level1.scene',
    registeredScenes: ['Content/Assets/Scenes/Level1.scene'],
    rendering: { targetWidth: 800, targetHeight: 600 },
  });
  draft.lastUsedScene = 'sneaky';
  draft.registeredScenes = ['sneaky'];

  const payload = savePayloadFromDraft(draft);

  assert.equal(payload.projectName, 'Demo');
  assert.equal(payload.lastUsedScene, undefined);
  assert.equal(payload.registeredScenes, undefined);
  assert.deepEqual(payload.rendering, {
    graphicsBackend: '',
    targetWidth: 800,
    targetHeight: 600,
    showCursorInPlay: true,
  });
  assert.ok('showGrid' in payload.editor);
});

test('showCursorInPlay round-trips: explicit false is sent, missing stays true', () => {
  const captured = draftFromPayload({
    rendering: { showCursorInPlay: false },
  });
  assert.equal(captured.showCursorInPlay, false);
  assert.equal(savePayloadFromDraft(captured).rendering.showCursorInPlay, false);

  const missing = draftFromPayload({ rendering: {} });
  assert.equal(missing.showCursorInPlay, true);
  assert.equal(savePayloadFromDraft(missing).rendering.showCursorInPlay, true);
});

test('savePayloadFromDraft keeps blank and invalid numbers out of the payload', () => {
  const draft = draftFromPayload(null);
  draft.targetWidth = '';
  draft.targetHeight = 'abc';
  draft.gridSizeX = '12';
  draft.gridSizeY = '  ';

  const payload = savePayloadFromDraft(draft);

  assert.equal(payload.rendering.targetWidth, null);
  assert.equal(payload.rendering.targetHeight, null);
  assert.equal(payload.editor.gridSizeX, 12);
  assert.equal(payload.editor.gridSizeY, null);
});

test('platformList keeps only known platforms in declaration order', () => {
  assert.deepEqual(
    platformList(['Web', 'Desktop', 'Node', 'android']),
    ['Desktop', 'Android', 'Web'],
  );
  assert.deepEqual(platformList(undefined), []);
  assert.deepEqual(platformList(['Node']), []);
});

test('platformSet is case-insensitive and defaults to nothing', () => {
  const set = platformSet(['DESKTOP', 'web']);
  assert.deepEqual([...set], ['Desktop', 'Web']);
  assert.equal(platformSet(null).size, 0);
});

test('PLATFORMS stays in sync with the backend-known set', () => {
  assert.deepEqual(PLATFORMS, ['Desktop', 'Android', 'iOS', 'Web']);
});

test('categoryNameList pads missing physics names to 31 empty entries', () => {
  const draft = draftFromPayload({
    physics: { categoryNames: ['Player', '', 'Enemy'] },
  });

  assert.equal(CATEGORY_BIT_COUNT, 31);
  assert.equal(draft.categoryNames.length, 31);
  assert.equal(draft.categoryNames[0], 'Player');
  assert.equal(draft.categoryNames[1], '');
  assert.equal(draft.categoryNames[2], 'Enemy');
  for (let index = 3; index < 31; index += 1) {
    assert.equal(draft.categoryNames[index], '');
  }
});

test('categoryNameList tolerates missing or malformed payloads', () => {
  for (const payload of [undefined, null, 'nope', {}, { physics: {} }]) {
    const draft = draftFromPayload(payload);
    assert.equal(draft.categoryNames.length, 31);
    assert.equal(draft.categoryNames.every((name) => name === ''), true);
  }
});

test('savePayloadFromDraft sends exactly 31 trimmed category names', () => {
  const draft = draftFromPayload({
    physics: { categoryNames: [' Player ', 'Enemy'] },
  });
  draft.categoryNames[4] = '  ';

  const payload = savePayloadFromDraft(draft);

  assert.deepEqual(payload.physics, {
    categoryNames: [
      'Player',
      'Enemy',
      '', '', '',
      ...Array.from({ length: 26 }, () => ''),
    ],
  });
});

