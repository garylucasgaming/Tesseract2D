import { startEdgeResize } from '../windowControls.js';

const EDGES = ['n', 's', 'e', 'w', 'ne', 'nw', 'se', 'sw'];

/**
 * Thin edge grips that stand in for the thick frame a chromeless window does
 * not have. Each grip starts a native resize session in C#.
 */
export default function WindowResizeGrips() {
  return (
    <div className="window-resize-layer" aria-hidden="true">
      {EDGES.map((edge) => (
        <span
          key={edge}
          className={`window-resize-grip edge-${edge}`}
          onPointerDown={(event) => startEdgeResize(event, edge)}
        />
      ))}
    </div>
  );
}
