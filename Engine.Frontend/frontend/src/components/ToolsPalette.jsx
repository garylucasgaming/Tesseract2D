import { useEffect, useMemo, useRef, useState } from 'react';

// Fixed category grouping order; unknown categories follow alphabetically.
const CATEGORY_ORDER = ['Content', 'Graph', 'Systems', 'Debugging', 'Utilities', 'General'];

function categoryOf(tool) {
  return tool.category || 'General';
}

// Popover under the ALL TOOLS chip. Lists every registered tool (including
// Preferences and Build — they are excluded from the pinned strip only), each
// row showing a dot when the tool window is open.
export default function ToolsPalette({ tools, openTool, closeTool, onClose, onPin, anchorRef, origin }) {
  const [query, setQuery] = useState('');
  const [selected, setSelected] = useState(0);
  const [pinMenu, setPinMenu] = useState(null);
  const inputRef = useRef(null);
  const rootRef = useRef(null);

  useEffect(() => {
    inputRef.current?.focus();
  }, []);

  useEffect(() => {
    const handlePointerDown = (event) => {
      // The ALL TOOLS chip counts as inside so clicking it while open closes
      // the palette instead of close-then-reopen toggling.
      if (rootRef.current?.contains(event.target) || anchorRef?.current?.contains(event.target)) {
        if (pinMenu && !event.target.closest('.tools-pin-menu')) setPinMenu(null);
        return;
      }
      onClose();
    };
    document.addEventListener('pointerdown', handlePointerDown);
    return () => document.removeEventListener('pointerdown', handlePointerDown);
  }, [onClose, anchorRef, pinMenu]);

  useEffect(() => {
    if (!pinMenu) return undefined;
    const handleKeyDown = (event) => {
      if (event.key === 'Escape') setPinMenu(null);
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => document.removeEventListener('keydown', handleKeyDown);
  }, [pinMenu]);

  const groups = useMemo(() => {
    const needle = query.trim().toLowerCase();
    const matches = !needle
      ? tools
      : tools.filter((tool) => [tool.title, tool.id, categoryOf(tool)]
        .some((value) => typeof value === 'string' && value.toLowerCase().includes(needle)));
    const byCategory = new Map();
    for (const tool of matches) {
      const category = categoryOf(tool);
      if (!byCategory.has(category)) byCategory.set(category, []);
      byCategory.get(category).push(tool);
    }
    const ordered = CATEGORY_ORDER
      .filter((category) => byCategory.has(category))
      .concat([...byCategory.keys()]
        .filter((category) => !CATEGORY_ORDER.includes(category))
        .sort());
    return ordered.map((category) => ({ category, items: byCategory.get(category) }));
  }, [tools, query]);

  const rows = useMemo(
    () => groups.flatMap((group) => group.items),
    [groups],
  );
  const selectedIndex = rows.length === 0 ? -1 : Math.min(selected, rows.length - 1);

  function toggleTool(tool) {
    if (tool.isOpen) {
      closeTool(tool.id);
      return;
    }
    // Opening a tool dismisses the palette; closing keeps it open so the row
    // dot updates are still visible.
    openTool(tool.id);
    onClose();
  }

  function handleKeyDown(event) {
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      setSelected(Math.min(selectedIndex + 1, rows.length - 1));
      return;
    }
    if (event.key === 'ArrowUp') {
      event.preventDefault();
      setSelected(Math.max(selectedIndex - 1, 0));
      return;
    }
    if (event.key === 'Enter') {
      event.preventDefault();
      if (selectedIndex >= 0) toggleTool(rows[selectedIndex]);
      return;
    }
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      onClose();
    }
  }

  let rowIndex = -1;

  return (
    <div
      className="tools-palette"
      role="dialog"
      aria-label="All tools"
      ref={rootRef}
      style={{ left: origin.left, top: origin.top + 6 }}
    >
      <input
        ref={inputRef}
        type="text"
        className="tools-palette-search"
        placeholder="Search tools"
        aria-label="Search tools"
        value={query}
        onChange={(event) => {
          setQuery(event.target.value);
          setSelected(0);
        }}
        onKeyDown={handleKeyDown}
      />
      <div className="tools-palette-list">
        {rows.length === 0 && (
          <div className="tools-palette-empty">{`No tools match "${query}"`}</div>
        )}
        {groups.map((group) => (
          <div className="tools-palette-group" key={group.category}>
            <div className="tools-palette-category micro-label">{group.category.toUpperCase()}</div>
            {group.items.map((tool) => {
              rowIndex += 1;
              const index = rowIndex;
              return (
                <button
                  type="button"
                  key={tool.id}
                  className={`tools-palette-row${index === selectedIndex ? ' is-selected' : ''}`}
                  aria-label={`${tool.title || tool.id}${tool.isOpen ? ' (open, click to close)' : ''}`}
                  onMouseEnter={() => setSelected(index)}
                  onClick={() => toggleTool(tool)}
                  onContextMenu={(event) => {
                    event.preventDefault();
                    setPinMenu({
                      id: tool.id,
                      title: tool.title || tool.id,
                      x: event.clientX,
                      y: event.clientY,
                    });
                  }}
                >
                  <span className="tools-palette-title">{tool.title || tool.id}</span>
                  {tool.isOpen && <span className="tools-open-dot" aria-hidden="true" />}
                </button>
              );
            })}
          </div>
        ))}
      </div>
      <div className="tools-palette-hint">Enter open · Esc close</div>
      {pinMenu && (
        <div
          className="tools-pin-menu hierarchy-context-menu"
          role="menu"
          style={{ left: pinMenu.x, top: pinMenu.y }}
        >
          <button type="button" role="menuitem" onClick={() => {
            onPin(pinMenu.id);
            setPinMenu(null);
          }}>
            Pin {pinMenu.title}
          </button>
        </div>
      )}
    </div>
  );
}
