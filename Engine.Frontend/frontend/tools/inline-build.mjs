import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const frontendRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const distRoot = path.join(frontendRoot, 'dist');
const outputPath = path.join(frontendRoot, '..', 'wwwroot', 'index.html');

const readDistFile = (href) => {
  const clean = href.replace(/^\.\//, '');
  const fullPath = path.join(distRoot, clean);
  if (!fs.existsSync(fullPath)) {
    throw new Error(`Built asset not found: ${fullPath}`);
  }
  return fs.readFileSync(fullPath, 'utf8');
};

let html = fs.readFileSync(path.join(distRoot, 'index.html'), 'utf8');

html = html.replace(/<link[^>]+rel="modulepreload"[^>]*>/g, '');

html = html.replace(/<link[^>]+rel="stylesheet"[^>]+href="([^"]+)"[^>]*>/g, (_, href) => {
  const css = readDistFile(href);
  return `<style>${css}</style>`;
});

html = html.replace(/<script[^>]+src="([^"]+)"[^>]*><\/script>/g, (_, src) => {
  const js = readDistFile(src).replace(/<\/script/gi, '<\\/script');
  return `<script type="module">${js}</script>`;
});

fs.mkdirSync(path.dirname(outputPath), { recursive: true });
fs.writeFileSync(outputPath, html, 'utf8');
console.log(`Wrote ${path.relative(path.join(frontendRoot, '..'), outputPath)}`);
