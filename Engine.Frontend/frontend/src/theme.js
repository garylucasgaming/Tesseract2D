const PRIMITIVE_TOKENS = [
  'void', 'ambient', 'panel0', 'panel1', 'cyan', 'violet', 'pink', 'text', 'muted',
  'meterPurple', 'meterMagenta', 'meterRed', 'meterHot',
];

const SEMANTIC_TOKENS = [
  'ambientGlow', 'surfaceStart', 'surfaceEnd', 'borderActive', 'borderPanel',
  'accent', 'textPrimary', 'textMuted', 'waveform',
];

const VIEWPORT_TOKENS = ['canvas', 'gridMinor', 'gridMajor', 'axisX', 'axisY'];

export const THEME_GROUPS = [
  { title: 'Primitives', tokens: PRIMITIVE_TOKENS },
  { title: 'Semantic aliases', tokens: SEMANTIC_TOKENS },
  { title: 'Viewport', tokens: VIEWPORT_TOKENS },
];

export const THEME_TOKENS = THEME_GROUPS.flatMap((group) => group.tokens);
const KNOWN_TOKENS = new Set(THEME_TOKENS);
const HEX_PATTERN = /^#[0-9a-f]{6}([0-9a-f]{2})?$/i;

export function cssVarName(token) {
  return `--t2d-${token.replace(/([a-z0-9])([A-Z])/g, '$1-$2').toLowerCase()}`;
}

export function normalizeHex(value) {
  return typeof value === 'string' && HEX_PATTERN.test(value)
    ? value.toUpperCase()
    : null;
}

export function readThemeOverrides(source) {
  const result = {};
  if (!source || typeof source !== 'object') return result;

  for (const [token, value] of Object.entries(source)) {
    const normalized = normalizeHex(value);
    if (KNOWN_TOKENS.has(token) && normalized) result[token] = normalized;
  }
  return result;
}

export function applyThemeOverrides(overrides) {
  const root = document.documentElement;
  for (const token of THEME_TOKENS) root.style.removeProperty(cssVarName(token));
  for (const [token, value] of Object.entries(overrides)) {
    root.style.setProperty(cssVarName(token), value);
  }
}

export function themePayloadObject(value) {
  if (value && typeof value === 'object') return value;
  if (typeof value !== 'string') return null;
  try {
    const parsed = JSON.parse(value);
    return parsed && typeof parsed === 'object' ? parsed : null;
  } catch {
    return null;
  }
}
