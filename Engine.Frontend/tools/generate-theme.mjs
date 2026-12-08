import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const themePath = path.join(root, 'theme', 'theme.json');
const theme = JSON.parse(fs.readFileSync(themePath, 'utf8'));

const primitives = Object.fromEntries(
  Object.entries(theme.primitives).map(([key, value]) => [key, String(value).toLowerCase()]),
);

function pascal(key) {
  return key.replace(/([a-z0-9])([A-Z])/g, '$1$2').replace(/(^[a-z])|([\s_-]+([a-z]))/g, (_, first, __, letter) => (first ?? letter).toUpperCase());
}

function kebab(key) {
  return key
    .replace(/([a-z0-9])([A-Z])/g, '$1-$2')
    .replace(/-?Px$/, '')
    .toLowerCase();
}

function csharpNumber(value) {
  return Number.isInteger(value) ? String(value) : `${value}f`;
}

function rgba(hex, alpha) {
  const value = hex.replace('#', '');
  const r = parseInt(value.slice(0, 2), 16);
  const g = parseInt(value.slice(2, 4), 16);
  const b = parseInt(value.slice(4, 6), 16);
  return `rgba(${r}, ${g}, ${b}, ${alpha})`;
}

// Default hex per theme token. Semantic aliases resolve to their primitive hex;
// viewport tokens carry the runtime alpha suffixes from theme/FrontendThemeState.cs.
const themeDefaults = {
  ...primitives,
  ...Object.fromEntries(Object.entries(theme.semantic).map(([key, primitive]) => [key, primitives[primitive]])),
  gridMinor: `${primitives.cyan}18`,
  gridMajor: `${primitives.cyan}18`,
  axisX: `${primitives.violet}48`,
  axisY: `${primitives.pink}38`,
};

const cssLines = [':root {'];
for (const [key, hex] of Object.entries(primitives)) {
  cssLines.push(`  --t2d-${kebab(key)}: ${hex};`);
}
cssLines.push('', '  /* Semantic aliases */');
for (const [key, primitive] of Object.entries(theme.semantic)) {
  cssLines.push(`  --t2d-${kebab(key)}: var(--t2d-${kebab(primitive)});`);
}
cssLines.push(
  '  --t2d-surface: linear-gradient(135deg, var(--t2d-surface-start), var(--t2d-surface-end));',
  '  --t2d-meter-gradient: linear-gradient(90deg, var(--t2d-meter-purple), var(--t2d-meter-magenta), var(--t2d-meter-red), var(--t2d-meter-hot));',
  `  --t2d-glow-cyan: 0 0 16px ${rgba(primitives.cyan, 0.55)};`,
  `  --t2d-glow-magenta: 0 0 18px ${rgba(primitives.violet, 0.5)};`,
  `  --t2d-glow-pink: 0 0 16px ${rgba(primitives.pink, 0.45)};`,
  `  --t2d-bloom-cyan: 0 0 3px ${rgba(primitives.cyan, 0.85)}, 0 0 12px ${rgba(primitives.cyan, 0.55)}, 0 0 28px ${rgba(primitives.cyan, 0.3)}, 0 0 56px ${rgba(primitives.cyan, 0.14)};`,
  `  --t2d-bloom-magenta: 0 0 3px ${rgba(primitives.violet, 0.85)}, 0 0 12px ${rgba(primitives.violet, 0.55)}, 0 0 28px ${rgba(primitives.violet, 0.3)}, 0 0 56px ${rgba(primitives.violet, 0.14)};`,
  `  --t2d-bloom-pink: 0 0 3px ${rgba(primitives.pink, 0.85)}, 0 0 12px ${rgba(primitives.pink, 0.55)}, 0 0 28px ${rgba(primitives.pink, 0.3)}, 0 0 56px ${rgba(primitives.pink, 0.14)};`,
  '',
  '  /* Component tokens */',
);
for (const [key, value] of Object.entries(theme.component)) {
  cssLines.push(`  --t2d-${kebab(key)}: ${value}px;`);
}
cssLines.push('}', '');

const csharpLines = [
  '// Generated from theme/theme.json by tools/generate-theme.mjs. Do not edit by hand.',
  'using Microsoft.Xna.Framework;',
  '',
  'namespace Engine.Frontend.Theme;',
  '',
  'public static class EditorTheme',
  '{',
];
for (const [key, hex] of Object.entries(primitives)) {
  csharpLines.push(`    public const string ${pascal(key)}Hex = "${hex.toUpperCase()}";`);
}
csharpLines.push('');
for (const [key] of Object.entries(primitives)) {
  csharpLines.push(`    public static readonly Color ${pascal(key)} = FromHex(${pascal(key)}Hex);`);
}
csharpLines.push('', '    /* Semantic aliases */');
for (const [key, primitive] of Object.entries(theme.semantic)) {
  csharpLines.push(`    public static readonly Color ${pascal(key)} = ${pascal(primitive)};`);
}
csharpLines.push(
  '    public static readonly Color[] MeterGradient =',
  '    [',
  '        MeterPurple,',
  '        MeterMagenta,',
  '        MeterRed,',
  '        MeterHot,',
  '    ];',
  '',
  '    /* Component tokens */',
);
for (const [key, value] of Object.entries(theme.component)) {
  const name = pascal(key.replace(/Px$/, ''));
  csharpLines.push(`    public const ${Number.isInteger(value) ? 'int' : 'float'} ${name} = ${csharpNumber(value)};`);
}
csharpLines.push(
  '',
  '    public static Color WithAlpha(Color color, byte alpha) => new(color.R, color.G, color.B, alpha);',
  '',
  '    private static Color FromHex(string hex)',
  '    {',
  '        if (hex.Length != 7 || hex[0] != \'#\')',
  '            throw new ArgumentException($"Expected #RRGGBB, got \'{hex}\'.", nameof(hex));',
  '',
  '        return new Color(',
  '            Convert.ToByte(hex[1..3], 16),',
  '            Convert.ToByte(hex[3..5], 16),',
  '            Convert.ToByte(hex[5..7], 16));',
  '    }',
  '}',
  '',
);

const cssPath = path.join(root, 'frontend', 'src', 'generated', 'theme.css');
const csharpPath = path.join(root, 'theme', 'EditorTheme.cs');
const defaultsPath = path.join(root, 'frontend', 'src', 'generated', 'themeDefaults.js');
fs.mkdirSync(path.dirname(cssPath), { recursive: true });
fs.mkdirSync(path.dirname(csharpPath), { recursive: true });
fs.mkdirSync(path.dirname(defaultsPath), { recursive: true });
fs.writeFileSync(cssPath, cssLines.join('\n'), 'utf8');
fs.writeFileSync(csharpPath, csharpLines.join('\n'), 'utf8');

const defaultsLines = [
  '// Generated from theme/theme.json by tools/generate-theme.mjs. Do not edit by hand.',
  '',
  '/** Default hex (optionally #RRGGBBAA) for every theme token. */',
  'export const themeDefaults = {',
];
for (const [token, hex] of Object.entries(themeDefaults)) {
  defaultsLines.push(`  ${token}: '${hex}',`);
}
defaultsLines.push('};', '');
fs.writeFileSync(defaultsPath, defaultsLines.join('\n'), 'utf8');
console.log(
  `Wrote ${path.relative(root, cssPath)}, ${path.relative(root, csharpPath)} and ${path.relative(root, defaultsPath)}`,
);
