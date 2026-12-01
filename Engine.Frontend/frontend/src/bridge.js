const pendingCommands = new Map();
const eventHandlers = new Set();
const messageHandlers = new Set();
let sequence = 0;
let receiverRegistered = false;

function getExternal() {
  return typeof window === 'undefined' ? undefined : window.external;
}

function ensureReceiver() {
  if (receiverRegistered) return;

  const host = getExternal();
  if (!host || typeof host.receiveMessage !== 'function') return;

  receiverRegistered = true;
  host.receiveMessage(handleIncoming);
}

function handleIncoming(raw) {
  let envelope;
  try {
    envelope = typeof raw === 'string' ? JSON.parse(raw) : raw;
  } catch {
    return;
  }

  for (const handler of [...messageHandlers]) {
    try {
      handler(envelope);
    } catch {
      // One view must not block command results or other views.
    }
  }

  if (envelope?.type === 'command-result') {
    const pending = pendingCommands.get(envelope.requestId);
    if (!pending) return;

    pendingCommands.delete(envelope.requestId);
    if (envelope.success) {
      pending.resolve(envelope.output ?? null);
      return;
    }

    const error = envelope.error ?? {};
    const rejection = new Error(error.message || `Command failed (${error.code || 'Unknown'})`);
    rejection.code = error.code;
    pending.reject(rejection);
    return;
  }

  if (envelope?.type === 'event') {
    for (const handler of [...eventHandlers]) {
      try {
        handler(envelope);
      } catch {
        // See above: isolate handler failures to the offending view.
      }
    }
  }
}

export function sendCommand(id, input = {}) {
  ensureReceiver();
  const requestId = `web-${Date.now().toString(36)}-${++sequence}`;

  return new Promise((resolve, reject) => {
    pendingCommands.set(requestId, { resolve, reject });
    const host = getExternal();
    if (!host || typeof host.sendMessage !== 'function') {
      pendingCommands.delete(requestId);
      reject(new Error('Photino message bridge is unavailable.'));
      return;
    }

    try {
      host.sendMessage(JSON.stringify({ type: 'command', requestId, id, input }));
    } catch (error) {
      pendingCommands.delete(requestId);
      reject(error);
    }
  });
}

export function subscribe(handler) {
  if (typeof handler !== 'function') return () => {};
  ensureReceiver();
  eventHandlers.add(handler);
  return () => eventHandlers.delete(handler);
}

export function subscribeMessages(handler) {
  if (typeof handler !== 'function') return () => {};
  ensureReceiver();
  messageHandlers.add(handler);
  return () => messageHandlers.delete(handler);
}

export function sendMessage(payload) {
  ensureReceiver();
  const host = getExternal();
  if (!host || typeof host.sendMessage !== 'function') return;

  try {
    host.sendMessage(typeof payload === 'string' ? payload : JSON.stringify(payload));
  } catch {
    // The native window may be closing while the page reports its viewport slot.
  }
}
