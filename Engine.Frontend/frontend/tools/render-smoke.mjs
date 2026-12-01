// Server-side render smoke for the editor shell. Vite compiles JSX through its
// SSR module loader; react-dom/server renders without a DOM, so no jsdom or
// browser is needed. This runs on every `npm.cmd run build`.
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer } from 'vite';

const frontendRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

const requiredMarkers = [
  'aria-label="Viewport tools"',
  '>Translate</button>',
  '>Scale</button>',
  '>Size</button>',
  '>Tile Paint</button>',
  'aria-label="Play simulation"',
  'aria-label="Pause simulation"',
  'aria-label="Stop simulation"',
  '>Play</button>',
  '>Pause</button>',
  '>Stop</button>',
  'MODE <strong>Editor</strong>',
];

const colorPickerMarkers = [
  'aria-label="cyan color picker"',
  'aria-label="cyan saturation and value"',
  'aria-label="cyan hue"',
  'aria-label="cyan hex value"',
  'aria-label="cyan eyedropper"',
  'color-picker-sv',
  'color-picker-hue',
];

function renderedButton(html, ariaLabel) {
  const pattern = new RegExp(`<button\\b[^>]*aria-label="${ariaLabel}"[^>]*>[^<]*</button>`);
  const match = html.match(pattern);
  if (!match) throw new Error(`Rendered button is missing: aria-label="${ariaLabel}"`);
  return match[0];
}

function assertButtonDisabled(html, ariaLabel, expectedDisabled) {
  const button = renderedButton(html, ariaLabel);
  const isDisabled = /\bdisabled\b/.test(button);
  if (isDisabled !== expectedDisabled) {
    throw new Error(
      `${ariaLabel} expected disabled=${expectedDisabled} in Editor mode, got ${button}`,
    );
  }
}

let server;
try {
  server = await createServer({
    root: frontendRoot,
    configFile: path.join(frontendRoot, 'vite.config.js'),
    server: { middlewareMode: true, hmr: false },
    appType: 'custom',
    logLevel: 'error',
  });

  const { default: EditorShell } = await server.ssrLoadModule('/src/components/EditorShell.jsx');
  const { default: ColorPicker } = await server.ssrLoadModule('/src/components/ColorPicker.jsx');
  const html = renderToStaticMarkup(createElement(EditorShell));
  const colorPickerHtml = renderToStaticMarkup(
    createElement(ColorPicker, { token: 'cyan', value: '#24E6FF', onChange: () => {} }),
  );

  for (const marker of requiredMarkers) {
    if (!html.includes(marker)) throw new Error(`Rendered HTML is missing: ${marker}`);
  }
  for (const marker of colorPickerMarkers) {
    if (!colorPickerHtml.includes(marker)) throw new Error(`Rendered ColorPicker HTML is missing: ${marker}`);
  }

  assertButtonDisabled(html, 'Play simulation', false);
  assertButtonDisabled(html, 'Pause simulation', true);
  assertButtonDisabled(html, 'Stop simulation', true);

  console.log(
    'RENDER SMOKE PASS: EditorShell SSR rendered Viewport tools, four modes, ' +
      'simulation controls, Editor-mode disabled states, and ColorPicker controls.',
  );
} catch (error) {
  console.error(`RENDER SMOKE FAIL: ${error?.stack ?? error}`);
  process.exitCode = 1;
} finally {
  if (server) await server.close();
}
