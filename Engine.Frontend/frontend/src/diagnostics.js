import { sendCommand } from './bridge.js';

// Forward frontend-side errors into the backend log (Console tool + session
// file sink). A webview cannot open a dialog or crash the process itself, but
// an uncaught error previously vanished completely — no boundary, no handler,
// no trace. Rate-limited so a per-frame error flood stays one line per second.
let lastKey = null;
let lastAt = 0;

function report(kind, detail) {
  const key = `${kind}:${detail}`;
  const now = Date.now();
  if (key === lastKey && now - lastAt < 1000) return;
  lastKey = key;
  lastAt = now;

  sendCommand('log.client.append', {
    severity: 'error',
    source: 'frontend',
    message: `[${kind}] ${detail}`,
  }).catch(() => {
    // The bridge may already be gone while the window closes.
  });
}

function describeError(error) {
  if (error instanceof Error) return error.stack || error.message;
  return String(error ?? 'unknown');
}

export function installDiagnostics() {
  if (typeof window === 'undefined') return;

  window.addEventListener('error', (event) => {
    const where = event.filename || 'unknown';
    const detail = event.error
      ? describeError(event.error)
      : event.message || 'unknown error';
    report('error', `${detail} (${where}:${event.lineno ?? 0})`);
  });

  window.addEventListener('unhandledrejection', (event) => {
    report('rejection', describeError(event.reason));
  });
}
