import {
  closeWindow,
  minimizeWindow,
  toggleMaximizeWindow,
  useWindowMaximized,
} from '../windowControls.js';

/**
 * In-app replacement for the native title-bar buttons. Rendered inside each
 * window header; the header itself is the drag surface.
 */
export default function WindowControls({ className = '' }) {
  const maximized = useWindowMaximized();
  const classes = ['window-controls', className].filter(Boolean).join(' ');

  return (
    <div className={classes} data-window-no-drag>
      <button
        type="button"
        className="window-control"
        aria-label="Minimize window"
        title="Minimize"
        onClick={minimizeWindow}
      >
        <span className="window-control-glyph glyph-minimize" aria-hidden="true" />
      </button>
      <button
        type="button"
        className="window-control window-control-maximize"
        aria-label={maximized ? 'Restore window' : 'Maximize window'}
        title={maximized ? 'Restore' : 'Maximize'}
        onClick={toggleMaximizeWindow}
      >
        <span
          className={`window-control-glyph ${maximized ? 'glyph-restore' : 'glyph-maximize'}`}
          aria-hidden="true"
        />
      </button>
      <button
        type="button"
        className="window-control window-control-close"
        aria-label="Close window"
        title="Close"
        onClick={closeWindow}
      >
        <span className="window-control-glyph glyph-close" aria-hidden="true" />
      </button>
    </div>
  );
}
