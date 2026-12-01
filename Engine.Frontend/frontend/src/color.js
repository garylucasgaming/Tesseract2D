const HEX_PATTERN = /^#?([0-9a-f]{6}|[0-9a-f]{8})$/i;

function clamp(value, min, max) {
  return Math.min(max, Math.max(min, value));
}

export function normalizeHexInput(value) {
  if (typeof value !== 'string') return null;
  const trimmed = value.trim();
  const match = HEX_PATTERN.exec(trimmed);
  if (!match) return null;
  const hex = match[1].toLowerCase();
  return `#${hex.toUpperCase()}`;
}

export function hexToHsv(value) {
  const normalized = normalizeHexInput(value);
  if (!normalized) return null;

  const hex = normalized.slice(1);
  const r = parseInt(hex.slice(0, 2), 16) / 255;
  const g = parseInt(hex.slice(2, 4), 16) / 255;
  const b = parseInt(hex.slice(4, 6), 16) / 255;
  const a = hex.length === 8 ? parseInt(hex.slice(6, 8), 16) / 255 : 1;

  const max = Math.max(r, g, b);
  const min = Math.min(r, g, b);
  const delta = max - min;

  let h = 0;
  if (delta !== 0) {
    if (max === r) h = ((g - b) / delta) % 6;
    else if (max === g) h = (b - r) / delta + 2;
    else h = (r - g) / delta + 4;
    h *= 60;
    if (h < 0) h += 360;
  }

  const s = max === 0 ? 0 : delta / max;
  return { h, s, v: max, a };
}

export function hsvToHex(h, s, v, alpha) {
  const hue = ((Number(h) % 360) + 360) % 360;
  const sat = clamp(Number(s), 0, 1);
  const val = clamp(Number(v), 0, 1);

  const c = val * sat;
  const x = c * (1 - Math.abs(((hue / 60) % 2) - 1));
  const m = val - c;

  let r = 0;
  let g = 0;
  let b = 0;
  if (hue < 60) [r, g, b] = [c, x, 0];
  else if (hue < 120) [r, g, b] = [x, c, 0];
  else if (hue < 180) [r, g, b] = [0, c, x];
  else if (hue < 240) [r, g, b] = [0, x, c];
  else if (hue < 300) [r, g, b] = [x, 0, c];
  else [r, g, b] = [c, 0, x];

  const toHex = (channel) => Math.round(clamp(channel + m, 0, 1) * 255).toString(16).padStart(2, '0').toUpperCase();
  const base = `#${toHex(r)}${toHex(g)}${toHex(b)}`;
  if (alpha === undefined || alpha === null) return base;
  const a = Math.round(clamp(Number(alpha), 0, 1) * 255).toString(16).padStart(2, '0').toUpperCase();
  return `${base}${a}`;
}
