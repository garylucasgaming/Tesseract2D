const pendingCommands = new Map();
const eventHandlers = new Set();
const messageHandlers = new Set();
// Host→web chunk reassembly (see Engine.Frontend/Shell/WebMessageFraming.cs):
// oversized messages arrive as ordered "web-message-chunk" envelopes instead of
// one huge post that can fault the native WebView2 bridge.
const chunkBuckets = new Map();
const MAX_CHUNK_BUCKETS = 8;
const MAX_CHUNK_SLICES = 4096;
let sequence = 0;
let receiverRegistered = false;

function collectChunk(envelope) {
  const id = typeof envelope.id === 'string' ? envelope.id : '';
  const count = envelope.n;
  const index = envelope.i;
  const part = envelope.part;
  if (!id || !Number.isInteger(count) || count < 1 || count > MAX_CHUNK_SLICES
      || !Number.isInteger(index) || index < 0 || index >= count
      || typeof part !== 'string') {
    return null;
  }

  let bucket = chunkBuckets.get(id);
  if (!bucket || bucket.parts.length !== count) {
    bucket = { parts: new Array(count), received: 0 };
    chunkBuckets.set(id, bucket);
    // Cap memory against a peer that never finishes a bucket.
    while (chunkBuckets.size > MAX_CHUNK_BUCKETS) {
      chunkBuckets.delete(chunkBuckets.keys().next().value);
    }
  }

  if (!bucket.parts[index]) {
    bucket.parts[index] = part;
    bucket.received += 1;
  }

  if (bucket.received < count) return null;
  chunkBuckets.delete(id);
  return bucket.parts.join('');
}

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

  // Chunked host message: buffer slices until the bucket is complete, then
  // feed the reconstructed original JSON through the normal path below.
  // Version-tolerant: chunks with an unknown framing version are ignored, and
  // anything malformed falls out of collectChunk as a safe null.
  if (envelope?.type === 'web-message-chunk') {
    if (envelope.v === 1) {
      const joined = collectChunk(envelope);
      if (joined !== null) handleIncoming(joined);
    }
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
