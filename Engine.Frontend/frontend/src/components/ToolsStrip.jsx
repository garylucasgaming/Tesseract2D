import { useEffect, useRef, useState } from 'react';
import ToolsPalette from './ToolsPalette.jsx';

// Right-click menu on a pinned chip. Unpinning persists immediately (see
// EditorShell's pin handlers); re-pinning happens from the ALL TOOLS palette.
export default function ToolsStrip({
  pinnedTools,
  allTools,
  openCount,
  paletteOpen,
  onTogglePalette,
  onClosePalette,
  openTool,
  closeTool,
  onPin,
  onUnpin,
}) {
  const [menu, setMenu] = useState(null);
  const anchorRef = useRef(null);
  const chipRef = useRef(null);
  const [paletteOrigin, setPaletteOrigin] = useState({ left: 0, top: 0 });

  // The palette is viewport-fixed (ancestors use overflow clipping as a strip
  // safety net, which would clip an absolutely positioned popover), so its
  // origin is captured from the chip's rect when it opens.
  function handleTogglePalette() {
    const rect = chipRef.current?.getBoundingClientRect();
    if (rect && rect.width > 0) {
      setPaletteOrigin({ left: rect.left, top: rect.bottom });
    }
    onTogglePalette();
  }

  useEffect(() => {
    if (!menu) return undefined;
    const handlePointerDown = (event) => {
      if (event.target.closest('.tools-pin-menu')) return;
      setMenu(null);
    };
    const handleKeyDown = (event) => {
      if (event.key === 'Escape') setMenu(null);
    };
    document.addEventListener('pointerdown', handlePointerDown);
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('pointerdown', handlePointerDown);
      document.removeEventListener('keydown', handleKeyDown);
    };
  }, [menu]);

  return (
    <div className="tool-buttons">
      {pinnedTools.map((tool) => (
        <span className="tool-chip" key={tool.id}>
          <button
            type="button"
            className={tool.isOpen ? 'is-open' : undefined}
            aria-pressed={Boolean(tool.isOpen)}
            aria-label={`${tool.title || tool.id}${tool.isOpen ? ' (open, click to close)' : ''}`}
            onClick={() => (tool.isOpen ? closeTool(tool.id) : openTool(tool.id))}
            onContextMenu={(event) => {
              event.preventDefault();
              setMenu({
                id: tool.id,
                title: tool.title || tool.id,
                x: event.clientX,
                y: event.clientY,
              });
            }}
          >
            {tool.title || tool.id}
          </button>
        </span>
      ))}
      <div className="tools-palette-anchor" ref={anchorRef}>
        <button
          type="button"
          className="tools-all-button"
          aria-haspopup="dialog"
          aria-expanded={Boolean(paletteOpen)}
          aria-label={`All tools${openCount > 0 ? `, ${openCount} open` : ''}`}
          data-testid="tools-palette-toggle"
          ref={chipRef}
          onClick={handleTogglePalette}
        >
          ALL TOOLS <span className="tools-all-caret" aria-hidden="true">▾</span>
          {openCount > 0 && (
            <span className="tools-open-badge" aria-hidden="true">{openCount}</span>
          )}
        </button>
        {paletteOpen && (
          <ToolsPalette
            tools={allTools}
            openTool={openTool}
            closeTool={closeTool}
            onClose={onClosePalette}
            onPin={onPin}
            anchorRef={anchorRef}
            origin={paletteOrigin}
          />
        )}
      </div>
      {menu && (
        <div
          className="tools-pin-menu hierarchy-context-menu"
          role="menu"
          style={{ left: menu.x, top: menu.y }}
        >
          <button type="button" role="menuitem" onClick={() => {
            onUnpin(menu.id);
            setMenu(null);
          }}>
            Unpin {menu.title}
          </button>
        </div>
      )}
    </div>
  );
}
