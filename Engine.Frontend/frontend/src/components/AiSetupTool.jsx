import { useCallback, useEffect, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';

function failureMessage(failure, fallback) {
  const message = typeof failure === 'string' ? failure : failure?.message;
  return message || fallback;
}

export default function AiSetupTool() {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState(null);
  // One setup per mount: the tool auto-runs when the window opens, and the
  // guard keeps React's double-invoked effects from dispatching twice.
  const autoRanRef = useRef(false);

  const run = useCallback(async () => {
    setBusy(true);
    setError('');
    setResult(null);
    try {
      setResult(
        (await sendCommand('ai.setup', {})) || {
          success: false,
          doctor: { ran: false, ok: false, message: 'No response from the editor backend.' },
          nextSteps: '',
        },
      );
    } catch (failure) {
      setError(failureMessage(failure, 'AI tools setup failed.'));
    } finally {
      setBusy(false);
    }
  }, []);

  useEffect(() => {
    if (autoRanRef.current) return;
    autoRanRef.current = true;
    void run();
  }, [run]);

  return (
    <section className="panel build-tool ai-setup-tool" aria-label="AI Setup tool">
      <span className="micro-label cyan">AI TOOLS SETUP</span>
      <span className="muted">
        Installs and wires the MCP/CLI helpers for the open project, then runs the doctor.
      </span>

      <button
        type="button"
        className="build-run"
        aria-label={result ? 'Re-run AI setup' : 'Run AI setup'}
        disabled={busy}
        onClick={() => void run()}
      >
        {busy ? 'SETTING UP…' : result ? 'Re-run Setup' : 'Run Setup'}
      </button>

      {error && <p className="inspector-error" role="alert">{error}</p>}

      {result && (
        <div className="build-result" role="status" aria-label="AI setup result">
          <span className="micro-label">{result.success ? 'SETUP COMPLETE' : 'SETUP FAILED'}</span>
          <span className="build-meta">
            {result.success
              ? 'AI integration files were written for this project.'
              : result.doctor?.message || 'AI tools setup failed.'}
          </span>
          <span className="build-meta">
            CLI: {result.cliSource || 'unknown'} — {result.cliInstalledPath || 'not found'}
            {result.cliOnPath ? ' (on PATH)' : ' (not on PATH)'}
          </span>
          {result.doctor && (
            <span className="build-meta">
              Doctor: {result.doctor.ran ? (result.doctor.ok ? 'passed' : 'failed') : 'not run'}
              {result.doctor.message ? ` — ${result.doctor.message}` : ''}
            </span>
          )}
          {Array.isArray(result.filesWritten) && result.filesWritten.length > 0 && (
            <div>
              {result.filesWritten.map((file) => (
                <code className="build-exe" key={file}>{file}</code>
              ))}
            </div>
          )}
          {result.nextSteps && (
            <span className="build-meta">Next steps: {result.nextSteps}</span>
          )}
        </div>
      )}
    </section>
  );
}
