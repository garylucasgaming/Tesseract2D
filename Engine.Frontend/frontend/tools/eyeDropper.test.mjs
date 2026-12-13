import test from 'node:test';
import assert from 'node:assert/strict';
import {
  CAPTURE_PREVIEW_MAX_WIDTH,
  captureFromPayload,
  colorFromSamplePayload,
  contentRect,
  hasNativeEyeDropper,
  nativeEyeDropperAvailable,
  normalizedFromPoint,
  previewDataUri,
  sampleInputFromPoint,
} from '../src/eyeDropper.js';

test('native eyeDropper gating accepts only the function API', () => {
  assert.equal(hasNativeEyeDropper({ EyeDropper: function EyeDropper() {} }), true);
  assert.equal(hasNativeEyeDropper({ EyeDropper: 'nope' }), false);
  assert.equal(hasNativeEyeDropper({}), false);
  assert.equal(hasNativeEyeDropper(null), false);
  assert.equal(hasNativeEyeDropper(undefined), false);
  // Node has no window, so the component-level check always prefers the
  // fallback here — the real gate is the WebView's window object.
  assert.equal(nativeEyeDropperAvailable(), false);
});

test('captureFromPayload keeps well-formed captures and rejects malformed ones', () => {
  const capture = captureFromPayload({
    captureId: 'abc123',
    previewPngBase64: 'AAAA',
    width: 1920,
    height: 1080,
  });
  assert.deepEqual(capture, {
    captureId: 'abc123',
    previewPngBase64: 'AAAA',
    width: 1920,
    height: 1080,
  });

  for (const payload of [
    undefined,
    null,
    'nope',
    {},
    { captureId: '', previewPngBase64: 'AAAA', width: 10, height: 10 },
    { captureId: 'abc', previewPngBase64: 42, width: 10, height: 10 },
    { captureId: 'abc', previewPngBase64: 'AAAA', width: 0, height: 10 },
    { captureId: 'abc', previewPngBase64: 'AAAA', width: 10, height: -3 },
    { captureId: 'abc', previewPngBase64: 'AAAA', width: 10.5, height: 10 },
  ]) {
    assert.equal(captureFromPayload(payload), null, JSON.stringify(payload) ?? String(payload));
  }
});

test('previewDataUri builds the img source from the base64 preview', () => {
  assert.equal(
    previewDataUri({ captureId: 'a', previewPngBase64: 'AAAA', width: 1, height: 1 }),
    'data:image/png;base64,AAAA',
  );
  assert.equal(previewDataUri(null), '');
});

test('contentRect letterboxes the image inside a mismatched element box', () => {
  // Element 200x100, square image → content 100x100, horizontally centered.
  assert.deepEqual(
    contentRect({ left: 0, top: 0, width: 200, height: 100 }, 100, 100),
    { left: 50, top: 0, width: 100, height: 100 },
  );

  // Element 100x200 → vertically centered instead.
  assert.deepEqual(
    contentRect({ left: 10, top: 10, width: 100, height: 200 }, 100, 100),
    { left: 10, top: 60, width: 100, height: 100 },
  );

  // Aspect-exact boxes (the modal's normal case) stay untouched.
  assert.deepEqual(
    contentRect({ left: 5, top: 7, width: 480, height: 270 }, 960, 540),
    { left: 5, top: 7, width: 480, height: 270 },
  );
});

test('contentRect rejects empty or malformed inputs', () => {
  for (const args of [
    [null, 100, 100],
    [{ left: 0, top: 0, width: 0, height: 0 }, 100, 100],
    [{ left: 0, top: 0, width: 100, height: 100 }, 0, 100],
    [{ left: 0, top: 0, width: 100, height: 100 }, 100, -1],
  ]) {
    assert.equal(contentRect(...args), null);
  }
});

test('normalizedFromPoint maps clicks onto 0..1 snapshot fractions', () => {
  const content = { left: 100, top: 50, width: 200, height: 100 };
  assert.deepEqual(normalizedFromPoint(content, 200, 100), { nx: 0.5, ny: 0.5 });
  assert.deepEqual(normalizedFromPoint(content, 100, 50), { nx: 0, ny: 0 });
  assert.deepEqual(normalizedFromPoint(content, 300, 150), { nx: 1, ny: 1 });
  // Clicks on the letterbox bands clamp to the edge of the content.
  assert.deepEqual(normalizedFromPoint(content, 40, 20), { nx: 0, ny: 0 });
  assert.deepEqual(normalizedFromPoint(content, 400, 200), { nx: 1, ny: 1 });
  assert.equal(normalizedFromPoint(null, 0, 0), null);
  assert.equal(normalizedFromPoint({ left: 0, top: 0, width: 0, height: 0 }, 1, 1), null);
});

test('sampleInputFromPoint builds the eyedropper.sampleAt payload', () => {
  const capture = { captureId: 'abc', previewPngBase64: 'AAAA', width: 960, height: 540 };
  const input = sampleInputFromPoint(
    capture,
    { left: 0, top: 0, width: 480, height: 270 },
    960,
    540,
    120,
    67.5,
  );
  // Half the preview width/height → the same normalized fraction on the
  // full-resolution snapshot the backend samples.
  assert.deepEqual(input, { captureId: 'abc', nx: 0.25, ny: 0.25 });

  assert.equal(
    sampleInputFromPoint(null, { left: 0, top: 0, width: 10, height: 10 }, 10, 10, 1, 1),
    null,
  );
  assert.equal(
    sampleInputFromPoint(capture, null, 10, 10, 1, 1),
    null,
  );
});

test('colorFromSamplePayload keeps only strict #RRGGBB colors', () => {
  assert.equal(colorFromSamplePayload({ color: '#A0B0C0' }), '#A0B0C0');
  assert.equal(colorFromSamplePayload({ color: '#a0b0c0' }), '#a0b0c0');
  assert.equal(colorFromSamplePayload({ color: '#A0B0C' }), null);
  assert.equal(colorFromSamplePayload({ color: 'A0B0C0' }), null);
  assert.equal(colorFromSamplePayload({ color: '#A0B0C01' }), null);
  assert.equal(colorFromSamplePayload(undefined), null);
  assert.equal(colorFromSamplePayload({}), null);
});

test('the mirrored preview cap matches the backend constant', () => {
  assert.equal(CAPTURE_PREVIEW_MAX_WIDTH, 960);
});
