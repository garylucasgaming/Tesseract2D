import { useCallback, useMemo, useRef } from 'react';

// Shared corner minimap for the graph-node tools (SceneGraphTool, GraphEditorTool,
// AnimationTreeTool, DialogueEditorTool, ShaderFxTool, NoiseEditorTool — all forks
// of one pannable-node-canvas origin). Extracted verbatim from SceneGraphTool's
// Phase 5 minimap so every tool gets one canonical implementation.
//
// The host supplies its node rects, an optional list of comment-box rects, a
// per-node dot color, the canvas/view state, and a recenter callback; this
// component owns the world-bounds fitting, the dots, and the camera indicator.
// The indicator anchors on the viewport center, clamped into the mapped region
// with a minimum size: zooming out pushes the viewport's world corner far past
// the node bounds the map is built from, which used to slide the rect off the
// SVG viewBox and clip the camera away entirely; a deep zoom-in collapsed it to
// a sub-pixel dot. Overlap-sized rect floored at MINIMAP_VIEWPORT_MIN fixes both.

const MINIMAP_WIDTH = 176;
const MINIMAP_HEIGHT = 118;
const MINIMAP_PAD = 8;
// Floor for the viewport rect in minimap px: a deep zoom-in collapses the rect
// to a sub-pixel dot and a camera centered past the graph has no overlap with
// the mapped region at all — both used to render as an invisible camera.
const MINIMAP_VIEWPORT_MIN = 6;
// World px around the graph so edge dots never touch the rim.
const MINIMAP_WORLD_PAD = 240;

/**
 * @param {Map<string, {x:number,y:number,width:number,height:number}>} positions node rects keyed by node id
 * @param {Array<{id:string,x:number,y:number,width:number,height:number}>} [boxes] comment/group boxes drawn as outlines
 * @param {(nodeId: string) => (string|undefined)} colorFor dot fill; return falsy to skip a node
 * @param {{width:number,height:number}} canvasSize visible canvas size
 * @param {{x:number,y:number,zoom:number}} view camera state
 * @param {(worldX:number, worldY:number) => void} onCenterOn recenter the host canvas on a world point (zoom unchanged)
 */
export default function GraphMinimap({
  positions,
  boxes = [],
  colorFor,
  canvasSize,
  view,
  onCenterOn,
  label = 'Graph minimap',
  className = 'sg-minimap',
}) {
  // Bounds fit the node rects plus boxes into the corner box with world
  // padding; recomputed only when positions/boxes change.
  const minimap = useMemo(() => {
    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;
    for (const position of positions.values()) {
      if (!position) continue;
      minX = Math.min(minX, position.x);
      minY = Math.min(minY, position.y);
      maxX = Math.max(maxX, position.x + position.width);
      maxY = Math.max(maxY, position.y + position.height);
    }
    for (const box of boxes) {
      if (!box) continue;
      minX = Math.min(minX, box.x);
      minY = Math.min(minY, box.y);
      maxX = Math.max(maxX, box.x + box.width);
      maxY = Math.max(maxY, box.y + box.height);
    }
    if (!Number.isFinite(minX)) return null;
    const pad = MINIMAP_WORLD_PAD;
    const width = Math.max(1, maxX - minX + pad * 2);
    const height = Math.max(1, maxY - minY + pad * 2);
    const scale = Math.min(
      (MINIMAP_WIDTH - MINIMAP_PAD * 2) / width,
      (MINIMAP_HEIGHT - MINIMAP_PAD * 2) / height);
    return { minX, minY, scale };
  }, [positions, boxes]);

  const dots = useMemo(() => {
    if (!minimap) return [];
    const entries = [];
    for (const [nodeId, position] of positions.entries()) {
      if (!position) continue;
      const color = colorFor(nodeId);
      if (!color) continue;
      entries.push({
        key: nodeId,
        x: MINIMAP_PAD + (position.x + position.width / 2 - minimap.minX) * minimap.scale,
        y: MINIMAP_PAD + (position.y + position.height / 2 - minimap.minY) * minimap.scale,
        color,
      });
    }
    return entries;
  }, [minimap, positions, colorFor]);

  const viewport = useMemo(() => {
    if (!minimap) return null;
    const left = MINIMAP_PAD + (view.x - minimap.minX) * minimap.scale;
    const top = MINIMAP_PAD + (view.y - minimap.minY) * minimap.scale;
    const right = left + (canvasSize.width / view.zoom) * minimap.scale;
    const bottom = top + (canvasSize.height / view.zoom) * minimap.scale;
    const edgeX = MINIMAP_WIDTH - MINIMAP_PAD;
    const edgeY = MINIMAP_HEIGHT - MINIMAP_PAD;
    const width = Math.max(
      Math.min(right, edgeX) - Math.max(left, MINIMAP_PAD),
      MINIMAP_VIEWPORT_MIN);
    const height = Math.max(
      Math.min(bottom, edgeY) - Math.max(top, MINIMAP_PAD),
      MINIMAP_VIEWPORT_MIN);
    const centerX = Math.min(Math.max((left + right) / 2, MINIMAP_PAD + width / 2), edgeX - width / 2);
    const centerY = Math.min(Math.max((top + bottom) / 2, MINIMAP_PAD + height / 2), edgeY - height / 2);
    return {
      x: centerX - width / 2,
      y: centerY - height / 2,
      width,
      height,
    };
  }, [minimap, view.x, view.y, view.zoom, canvasSize.width, canvasSize.height]);

  const dragRef = useRef(false);

  const worldPoint = useCallback((event) => {
    if (!minimap) return null;
    const rect = event.currentTarget.getBoundingClientRect();
    if (!minimap.scale) return null;
    return {
      x: minimap.minX + (event.clientX - rect.left - MINIMAP_PAD) / minimap.scale,
      y: minimap.minY + (event.clientY - rect.top - MINIMAP_PAD) / minimap.scale,
    };
  }, [minimap]);

  const onPointerDown = useCallback((event) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    event.currentTarget.setPointerCapture(event.pointerId);
    dragRef.current = true;
    const point = worldPoint(event);
    if (point) onCenterOn(point.x, point.y);
  }, [worldPoint, onCenterOn]);

  const onPointerMove = useCallback((event) => {
    if (!dragRef.current) return;
    const point = worldPoint(event);
    if (point) onCenterOn(point.x, point.y);
  }, [worldPoint, onCenterOn]);

  const onPointerEnd = useCallback(() => {
    dragRef.current = false;
  }, []);

  if (!minimap) return null;
  return (
    <div
      className={className}
      role="img"
      aria-label={label}
      title="Click or drag to move the canvas view"
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={onPointerEnd}
      onPointerCancel={onPointerEnd}
      onWheel={(event) => {
        event.preventDefault();
        event.stopPropagation();
      }}
    >
      <svg width={MINIMAP_WIDTH} height={MINIMAP_HEIGHT} viewBox={`0 0 ${MINIMAP_WIDTH} ${MINIMAP_HEIGHT}`}>
        {boxes.map((box) => (
          <rect
            key={box.id}
            x={MINIMAP_PAD + (box.x - minimap.minX) * minimap.scale}
            y={MINIMAP_PAD + (box.y - minimap.minY) * minimap.scale}
            width={Math.max(2, box.width * minimap.scale)}
            height={Math.max(2, box.height * minimap.scale)}
            rx={1.5}
            style={{ fill: 'none', stroke: 'var(--t2d-amber)', strokeWidth: 0.8, opacity: 0.5, pointerEvents: 'none' }}
          />
        ))}
        {dots.map((dot) => (
          <circle
            key={dot.key}
            cx={dot.x}
            cy={dot.y}
            r={2}
            style={{ fill: dot.color, opacity: 0.75, pointerEvents: 'none' }}
          />
        ))}
        {viewport && (
          <rect
            x={viewport.x}
            y={viewport.y}
            width={viewport.width}
            height={viewport.height}
            rx={2}
            style={{
              fill: 'var(--t2d-cyan)',
              fillOpacity: 0.08,
              stroke: 'var(--t2d-cyan)',
              strokeWidth: 1,
              pointerEvents: 'none',
            }}
          />
        )}
      </svg>
    </div>
  );
}
