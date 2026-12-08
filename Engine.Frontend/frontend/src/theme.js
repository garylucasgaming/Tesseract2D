import { sendCommand } from './bridge.js';

const PRIMITIVE_TOKENS = [
  'void', 'ambient', 'panel0', 'panel1', 'cyan', 'violet', 'pink', 'green', 'amber',
  'text', 'muted', 'meterPurple', 'meterMagenta', 'meterRed', 'meterHot',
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

export const THEME_FX_KEYS = ['glow', 'bloom', 'viewportAmbientGlow'];

// Box-shadow tokens generated in generated/theme.css (from theme/theme.json);
// --glow-magenta in styles.css aliases --t2d-glow-pink, so one list covers both.
const FX_GLOW_TOKENS = ['--t2d-glow-cyan', '--t2d-glow-magenta', '--t2d-glow-pink'];
const FX_BLOOM_TOKENS = ['--t2d-bloom-cyan', '--t2d-bloom-magenta', '--t2d-bloom-pink'];

export function readThemeFx(source) {
  const result = { glow: true, bloom: true, viewportAmbientGlow: true };
  if (!source || typeof source !== 'object') return result;
  for (const key of THEME_FX_KEYS) {
    if (typeof source[key] === 'boolean') result[key] = source[key];
  }
  return result;
}

export function applyThemeFx(fx) {
  const root = document.documentElement;
  const flags = readThemeFx(fx);
  // Off sets the tokens to `none` (box-shadows resolve to no shadow); on removes
  // the inline override so the generated/theme.css values win again.
  const applyGroup = (enabled, tokens) => {
    for (const token of tokens) {
      if (enabled) root.style.removeProperty(token);
      else root.style.setProperty(token, 'none');
    }
  };
  applyGroup(flags.glow, FX_GLOW_TOKENS);
  applyGroup(flags.bloom, FX_BLOOM_TOKENS);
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

// ---------------------------------------------------------------------------
// User CSS injection.
//
// Custom editor CSS lives app-data side (see theme.usercss.* commands) and is
// injected as a <style id="t2d-user-css"> element appended AFTER the bundled
// styles so it wins the cascade. It styles React tool windows/chrome only: the
// native viewport stays themed through the --t2d-* tokens. Broken css syntax
// fails gracefully — the browser drops invalid rules, we never parse it.
export const USER_CSS_ELEMENT_ID = 't2d-user-css';

export function applyUserCss(css, enabled) {
  let element = document.getElementById(USER_CSS_ELEMENT_ID);
  if (!element) {
    element = document.createElement('style');
    element.id = USER_CSS_ELEMENT_ID;
    document.head.appendChild(element);
  }
  element.textContent = enabled === true && typeof css === 'string' ? css : '';
}

export function readUserCssPayload(payload) {
  if (!payload || typeof payload !== 'object') return null;
  if (!Object.prototype.hasOwnProperty.call(payload, 'userCss')) return null;
  return {
    css: typeof payload.userCss === 'string' ? payload.userCss : '',
    enabled: payload.userCssEnabled === true,
  };
}

// Loads the persisted css state once (editor shell and tool windows call this
// on mount) using the same payload shape the usercss commands emit; failures
// resolve to null so windows still open unstyled.
export async function loadUserCss() {
  try {
    const payload = readUserCssPayload(await sendCommand('theme.usercss.get'));
    if (!payload) return null;
    applyUserCss(payload.css, payload.enabled);
    return payload;
  } catch {
    return null;
  }
}
