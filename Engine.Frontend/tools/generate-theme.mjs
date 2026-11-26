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
  '  --t2d-glow-cyan: 0 0 12px rgba(36, 230, 255, 0.45);',
  '  --t2d-glow-magenta: 0 0 14px rgba(217, 56, 255, 0.35);',
  '  --t2d-glow-pink: 0 0 12px rgba(255, 46, 158, 0.35);',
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
fs.mkdirSync(path.dirname(cssPath), { recursive: true });
fs.mkdirSync(path.dirname(csharpPath), { recursive: true });
fs.writeFileSync(cssPath, cssLines.join('\n'), 'utf8');
fs.writeFileSync(csharpPath, csharpLines.join('\n'), 'utf8');
console.log(`Wrote ${path.relative(root, cssPath)} and ${path.relative(root, csharpPath)}`);
