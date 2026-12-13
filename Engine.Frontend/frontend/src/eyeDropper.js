// Pure helpers for the theme ColorPicker's EyeDropper fallback. When the
// WebView does not provide the native `window.EyeDropper` API, the picker
// opens a screenshot modal backed by the preferences tool's `eyedropper.*`
// commands instead: one `eyedropper.capture` snapshot, then clicks answered by
// `eyedropper.sampleAt` with normalized coordinates — scale-free fractions
// that mean the same point on the downscaled preview and on the
// full-resolution snapshot the backend samples. No global input hooks; the
// native API stays preferred whenever the WebView exposes it.

// Backend preview cap (EyeDropperCaptureService.PreviewMaxWidth), mirrored so
// the modal CSS can size the preview without guessing.
export const CAPTURE_PREVIEW_MAX_WIDTH = 960;

// The native path is preferred whenever the scope exposes the API as a
// function; anything else (undefined, wrong type) means "use the fallback".
export function hasNativeEyeDropper(scope) {
  return typeof scope === 'object' && scope !== null && typeof scope.EyeDropper === 'function';
}

export function nativeEyeDropperAvailable() {
  return typeof window !== 'undefined' && hasNativeEyeDropper(window);
}

// Validate the eyedropper.capture payload into the modal's capture record;
// anything malformed returns null so the modal can show a structured error.
export function captureFromPayload(payload) {
  const source = payload && typeof payload === 'object' ? payload : {};
  const captureId = typeof source.captureId === 'string' ? source.captureId : '';
  const previewPngBase64 = typeof source.previewPngBase64 === 'string' ? source.previewPngBase64 : '';
  const width = positiveInt(source.width);
  const height = positiveInt(source.height);
  if (!captureId || !previewPngBase64 || width === 0 || height === 0) return null;
  return { captureId, previewPngBase64, width, height };
}

export function previewDataUri(capture) {
  return capture ? `data:image/png;base64,${capture.previewPngBase64}` : '';
}

// object-fit: contain math — the displayed content box inside an element box
// that may be wider or taller than the image's aspect ratio. The ColorPicker's
// CSS keeps the preview aspect-exact, so the content box normally equals the
// element box; this seam keeps the click math correct even if CSS changes.
export function contentRect(rect, naturalWidth, naturalHeight) {
  if (!rect || naturalWidth <= 0 || naturalHeight <= 0) return null;
  const scale = Math.min(rect.width / naturalWidth, rect.height / naturalHeight);
  if (!Number.isFinite(scale) || scale <= 0) return null;
  const width = naturalWidth * scale;
  const height = naturalHeight * scale;
  return {
    left: rect.left + (rect.width - width) / 2,
    top: rect.top + (rect.height - height) / 2,
    width,
    height,
  };
}

// Click point inside a content box → normalized snapshot coordinates, clamped
// to [0, 1] so a click on the border still samples the edge pixel.
export function normalizedFromPoint(content, clientX, clientY) {
  if (!content || content.width <= 0 || content.height <= 0) return null;
  return {
    nx: clamp01((clientX - content.left) / content.width),
    ny: clamp01((clientY - content.top) / content.height),
  };
}

// Ready-to-send eyedropper.sampleAt input from a capture record and a click on
// the preview element; null when the click does not land on the image.
export function sampleInputFromPoint(capture, rect, naturalWidth, naturalHeight, clientX, clientY) {
  const content = contentRect(rect, naturalWidth, naturalHeight);
  const point = normalizedFromPoint(content, clientX, clientY);
  if (!point || !capture) return null;
  return { captureId: capture.captureId, nx: point.nx, ny: point.ny };
}

// Extract the "#RRGGBB" color from the eyedropper.sampleAt payload; the
// ColorPicker's own normalizeHexInput takes it from here.
export function colorFromSamplePayload(payload) {
  const color = payload && typeof payload === 'object' ? payload.color : null;
  return typeof color === 'string' && /^#[0-9a-fA-F]{6}$/.test(color) ? color : null;
}

function clamp01(value) {
  if (!Number.isFinite(value)) return 0;
  return Math.min(1, Math.max(0, value));
}

function positiveInt(value) {
  return Number.isInteger(value) && value > 0 ? value : 0;
}
