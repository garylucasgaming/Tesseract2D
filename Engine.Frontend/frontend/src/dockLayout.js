// Pure dock layout model: each edge (left/right/bottom) owns ordered groups
// (split panes). A group holds tabs; active selects the visible tool. Sizes are
// edge pixel thickness; group weights split the edge's remaining space.
export const DOCK_EDGES = ['left', 'right', 'bottom'];

// Dock drop-zone geometry: a drop lands on an edge only when the pointer is
// inside the outer strip of the reference rect (outer 15% per axis). Bottom is
// checked first so bottom-left/bottom-right corners resolve to bottom.
// Everywhere else — including the center of the rect — releases the dragged
// tool as floating. MIRROR of WindowControl.ComputeDockEdge in
// Engine.Frontend/Shell/WindowControl.cs: the strip ratios must stay in
// lockstep when editing either side (C# ↔ dockLayout.js).
const DOCK_ZONE_STRIP_RATIO = 0.15;

// Pure zone predicate shared by the tab-drag hit test and the zone overlay in
// EditorShell. Coordinates are client-space; rect comes from
// getBoundingClientRect(). A missing/empty rect (or a point outside it) floats.
export function dockZoneForPoint(x, y, rect) {
  const width = rect?.width || 0;
  const height = rect?.height || 0;
  if (!(width > 0) || !(height > 0)) return { mode: 'float', edge: null };

  const xRatio = (x - rect.left) / width;
  const yRatio = (y - rect.top) / height;
  if (xRatio < 0 || xRatio >= 1 || yRatio < 0 || yRatio >= 1) {
    return { mode: 'float', edge: null };
  }
  if (yRatio >= 1 - DOCK_ZONE_STRIP_RATIO) return { mode: 'edge', edge: 'bottom' };
  if (xRatio <= DOCK_ZONE_STRIP_RATIO) return { mode: 'edge', edge: 'left' };
  if (xRatio >= 1 - DOCK_ZONE_STRIP_RATIO) return { mode: 'edge', edge: 'right' };
  return { mode: 'float', edge: null };
}

const DEFAULT_SIZES = { left: 300, right: 340, bottom: 230 };

let groupSequence = 0;

export function newDockGroupId() {
  groupSequence += 1;
  return `dock-group-${groupSequence}`;
}

export function edgeForTool(tool) {
  return tool?.dock === 'left' || tool?.dock === 'bottom' ? tool.dock : 'right';
}

export function createDockLayout() {
  return {
    left: { size: DEFAULT_SIZES.left, groups: [] },
    right: { size: DEFAULT_SIZES.right, groups: [] },
    bottom: { size: DEFAULT_SIZES.bottom, groups: [] },
  };
}

function cloneLayout(layout) {
  const next = createDockLayout();
  for (const edge of DOCK_EDGES) {
    const source = layout?.[edge];
    next[edge] = {
      size: Number.isFinite(source?.size) && source.size > 0 ? source.size : DEFAULT_SIZES[edge],
      groups: Array.isArray(source?.groups)
        ? source.groups.map((group) => ({
            id: typeof group.id === 'string' && group.id ? group.id : newDockGroupId(),
            tools: Array.isArray(group.tools) ? [...group.tools] : [],
            active: typeof group.active === 'string' ? group.active : '',
            weight: Number.isFinite(group.weight) && group.weight > 0 ? group.weight : 1,
          }))
        : [],
    };
  }
  return next;
}

export function normalizeDockLayout(raw) {
  const layout = createDockLayout();
  if (!raw || typeof raw !== 'object') return layout;

  for (const edge of DOCK_EDGES) {
    const source = raw[edge];
    if (!source || typeof source !== 'object') continue;
    const size = Number(source.size);
    layout[edge].size = Number.isFinite(size) ? Math.min(900, Math.max(140, Math.round(size))) : DEFAULT_SIZES[edge];
    if (!Array.isArray(source.groups)) continue;

    const seenTools = new Set();
    for (const rawGroup of source.groups) {
      if (!rawGroup || typeof rawGroup !== 'object' || !Array.isArray(rawGroup.tools)) continue;
      const tools = [];
      for (const id of rawGroup.tools) {
        if (typeof id !== 'string' || !id || seenTools.has(id)) continue;
        seenTools.add(id);
        tools.push(id);
      }
      if (tools.length === 0) continue;
      const weight = Number(rawGroup.weight);
      layout[edge].groups.push({
        id: typeof rawGroup.id === 'string' && rawGroup.id ? rawGroup.id : newDockGroupId(),
        tools,
        active: tools.includes(rawGroup.active) ? rawGroup.active : tools[0],
        weight: Number.isFinite(weight) && weight > 0 ? weight : 1,
      });
    }
  }

  return layout;
}

export function reconcileDockLayout(layout, tools) {
  const next = cloneLayout(layout);
  const dockedByEdge = { left: [], right: [], bottom: [] };

  for (const tool of Array.isArray(tools) ? tools : []) {
    if (!tool?.isOpen || !tool?.isDocked || typeof tool.id !== 'string') continue;
    dockedByEdge[edgeForTool(tool)].push(tool.id);
  }

  let changed = false;
  for (const edge of DOCK_EDGES) {
    const allowed = new Set(dockedByEdge[edge]);
    const filteredGroups = [];

    for (const group of next[edge].groups) {
      const tools = group.tools.filter((id) => allowed.has(id));
      if (tools.length === 0) {
        changed = true;
        continue;
      }
      if (tools.length !== group.tools.length) changed = true;
      const active = tools.includes(group.active) ? group.active : tools[0];
      if (active !== group.active) changed = true;
      filteredGroups.push({ ...group, tools, active });
    }

    const present = new Set(filteredGroups.flatMap((group) => group.tools));
    for (const id of dockedByEdge[edge]) {
      if (present.has(id)) continue;
      changed = true;
      if (filteredGroups.length === 0) {
        filteredGroups.push({ id: newDockGroupId(), tools: [id], active: id, weight: 1 });
      } else {
        const group = filteredGroups[0];
        group.tools = [...group.tools, id];
        if (!group.active) group.active = id;
      }
      present.add(id);
    }

    if (filteredGroups.length === 1 && filteredGroups[0].weight !== 1) {
      filteredGroups[0].weight = 1;
      changed = true;
    }

    if (changed || filteredGroups.length !== next[edge].groups.length) {
      next[edge].groups = filteredGroups;
    }
  }

  return changed ? next : layout;
}

function findTool(layout, toolId) {
  for (const edge of DOCK_EDGES) {
    const groups = layout[edge].groups;
    for (let groupIndex = 0; groupIndex < groups.length; groupIndex++) {
      if (groups[groupIndex].tools.includes(toolId)) {
        return { edge, groupIndex, group: groups[groupIndex] };
      }
    }
  }
  return null;
}

function removeToolEverywhere(layout, toolId) {
  for (const edge of DOCK_EDGES) {
    const groups = [];
    for (const group of layout[edge].groups) {
      if (!group.tools.includes(toolId)) {
        groups.push(group);
        continue;
      }
      const tools = group.tools.filter((id) => id !== toolId);
      if (tools.length === 0) continue;
      groups.push({
        ...group,
        tools,
        active: group.active === toolId ? tools[0] : group.active,
      });
    }
    layout[edge].groups = groups;
  }
}

// Post-move cleanup: strip emptied panes, heal dangling actives, and give a
// lone survivor a full weight so a collapsed split never leaves a phantom
// pane or an unbalanced remainder behind. Only call on a fresh clone.
function normalizeDockGroups(layout) {
  for (const edge of DOCK_EDGES) {
    const groups = layout[edge].groups.filter((group) => group.tools.length > 0);
    for (const group of groups) {
      if (!group.tools.includes(group.active)) group.active = group.tools[0];
    }
    if (groups.length === 1 && groups[0].weight !== 1) groups[0].weight = 1;
    layout[edge].groups = groups;
  }
}

export function setDockGroupActive(layout, edge, groupId, toolId) {
  const next = cloneLayout(layout);
  const group = next[edge]?.groups.find((candidate) => candidate.id === groupId);
  if (!group || !group.tools.includes(toolId)) return layout;
  group.active = toolId;
  return next;
}

export function moveDockTool(layout, toolId, target) {
  const next = moveDockToolInto(layout, toolId, target);
  if (next === layout) return layout;
  normalizeDockGroups(next);
  return next;
}

function moveDockToolInto(layout, toolId, target) {
  const next = cloneLayout(layout);
  const targetEdge = DOCK_EDGES.includes(target.edge) ? target.edge : 'right';
  const source = findTool(next, toolId);

  if (target.mode === 'tab' && target.groupId) {
    if (source && source.edge === targetEdge && source.group.id === target.groupId) {
      return setDockGroupActive(layout, targetEdge, target.groupId, toolId);
    }
    removeToolEverywhere(next, toolId);
    let targetGroup = next[targetEdge].groups.find((group) => group.id === target.groupId);
    if (!targetGroup) {
      targetGroup = { id: newDockGroupId(), tools: [], active: toolId, weight: 1 };
      next[targetEdge].groups.push(targetGroup);
    }
    if (!targetGroup.tools.includes(toolId)) targetGroup.tools.push(toolId);
    targetGroup.active = toolId;
    return next;
  }

  if ((target.mode === 'before' || target.mode === 'after') && target.groupId) {
    if (source && source.edge === targetEdge && source.group.id === target.groupId && source.group.tools.length === 1) {
      return layout;
    }
    removeToolEverywhere(next, toolId);
    const groups = next[targetEdge].groups;
    let index = groups.findIndex((group) => group.id === target.groupId);
    if (index < 0) index = groups.length - 1;
    if (index < 0) {
      groups.push({ id: newDockGroupId(), tools: [toolId], active: toolId, weight: 1 });
      return next;
    }
    const insertAt = target.mode === 'before' ? index : index + 1;
    // The new pane takes half of the target pane's space (same recipe as
    // splitDockGroup), so the split opens 50/50 instead of 2:1.
    const weight = groups[index].weight / 2 || 1;
    groups[index].weight = weight;
    groups.splice(insertAt, 0, { id: newDockGroupId(), tools: [toolId], active: toolId, weight });
    return next;
  }

  // Edge-level drop (onto the dock's open area, or outside any pane): tab into
  // the first group of the target edge so the tool actually moves. A tool
  // dragged out of a split pane and dropped on its own dock collapses the
  // emptied pane instead of leaving the split frozen in place. With no groups
  // on the edge yet, fall through to the create-first-group path below.
  if (target.mode === 'edge' && !target.groupId) {
    const first = next[targetEdge].groups[0];
    if (first) {
      return moveDockToolInto(layout, toolId, { edge: targetEdge, groupId: first.id, mode: 'tab' });
    }
  }

  removeToolEverywhere(next, toolId);
  let first = next[targetEdge].groups[0];
  if (!first) {
    first = { id: newDockGroupId(), tools: [], active: toolId, weight: 1 };
    next[targetEdge].groups.push(first);
  }
  if (!first.tools.includes(toolId)) first.tools.push(toolId);
  first.active = toolId;
  return next;
}

export function splitDockGroup(layout, edge, groupId) {
  const next = cloneLayout(layout);
  const groups = next[edge]?.groups;
  if (!groups) return layout;
  const index = groups.findIndex((group) => group.id === groupId);
  if (index < 0) return layout;
  const group = groups[index];
  if (group.tools.length < 2) return layout;

  const toolId = group.active || group.tools[0];
  group.tools = group.tools.filter((id) => id !== toolId);
  group.active = group.tools[0];
  const weight = group.weight / 2 || 1;
  group.weight = weight;
  groups.splice(index + 1, 0, {
    id: newDockGroupId(),
    tools: [toolId],
    active: toolId,
    weight,
  });
  return next;
}

export function activateDockTool(layout, toolId) {
  const next = cloneLayout(layout);
  for (const edge of DOCK_EDGES) {
    for (const group of next[edge].groups) {
      if (group.tools.includes(toolId)) {
        group.active = toolId;
        return next;
      }
    }
  }
  return layout;
}

export function resizeDockEdge(layout, edge, size) {
  if (!DOCK_EDGES.includes(edge)) return layout;
  const next = cloneLayout(layout);
  next[edge].size = Math.round(Math.max(140, Math.min(900, size)));
  return next;
}

export function resizeDockGroups(layout, edge, leftIndex, deltaPixels, totalPixels) {
  const next = cloneLayout(layout);
  const groups = next[edge]?.groups;
  if (!groups || leftIndex < 0 || leftIndex + 1 >= groups.length || totalPixels <= 1) return layout;

  const first = groups[leftIndex];
  const second = groups[leftIndex + 1];
  const totalWeight = first.weight + second.weight;
  const perPixel = totalWeight / totalPixels;
  const minimumWeight = 80 * perPixel;
  let firstWeight = first.weight + deltaPixels * perPixel;
  firstWeight = Math.max(minimumWeight, Math.min(totalWeight - minimumWeight, firstWeight));
  const secondWeight = totalWeight - firstWeight;
  if (Math.abs(firstWeight - first.weight) < 0.0001) return layout;
  first.weight = firstWeight;
  second.weight = secondWeight;
  return next;
}
