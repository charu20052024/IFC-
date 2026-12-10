interface ChromeWebView {
  postMessage(message: string): void
  addEventListener(event: string, listener: (event: MessageEvent) => void): void
}

interface Chrome {
  webview?: ChromeWebView
}

function getChrome(): Chrome | undefined {
  return (window as unknown as { chrome?: Chrome }).chrome
}

type MessageHandler = (payload: unknown) => void;

const handlers = new Map<string, Set<MessageHandler>>();
let listening = false;

interface PendingCall {
  resolve: (value: unknown) => void
  reject: (error: Error) => void
  timer: ReturnType<typeof setTimeout>
}

const pending = new Map<string, PendingCall>();
const bridgeUnauthorizedListeners = new Set<() => void>();

export function subscribeBridgeUnauthorized(listener: () => void): () => void {
  bridgeUnauthorizedListeners.add(listener);
  return () => {
    bridgeUnauthorizedListeners.delete(listener);
  };
}

function isWebViewAvailable(): boolean {
  return getChrome()?.webview != null;
}

export function isDesktop(): boolean {
  return isWebViewAvailable();
}

export function sendToDotnet(type: string, payload: unknown): void {
  const webview = getChrome()?.webview;
  if (!webview) return;
  const message = JSON.stringify({ type, payload });
  try {
    webview.postMessage(message);
  } catch {
    // Not running inside WebView2; ignore.
  }
}

function dispatch(type: string, payload: unknown): void {
  const set = handlers.get(type);
  if (!set) return;
  for (const handler of [...set]) {
    try {
      handler(payload);
    } catch {
      // One bad subscriber must not break the rest.
    }
  }
}

function ensureListening(): void {
  if (!isWebViewAvailable() || listening) return;
  getChrome()!.webview!.addEventListener('message', (event: MessageEvent) => {
    try {
      const msg = JSON.parse(event.data as string) as { type: string; payload: unknown };
      if (msg.type === 'bridge.result') {
        const p = msg.payload as {
          requestId?: string
          ok?: boolean
          data?: unknown
          error?: string
        }
        if (!p?.requestId) return
        const entry = pending.get(p.requestId)
        if (!entry) return
        pending.delete(p.requestId)
        clearTimeout(entry.timer)
        if (p.ok) entry.resolve(p.data)
        else entry.reject(new Error(p.error || 'Bridge call failed'))
        return
      }
      dispatch(msg.type, msg.payload);
    } catch {
      // Malformed message; ignore.
    }
  });
  listening = true;
}

export function subscribeToDotnet(type: string, handler: MessageHandler): () => void {
  let set = handlers.get(type);
  if (!set) {
    set = new Set();
    handlers.set(type, set);
  }
  set.add(handler);

  ensureListening();

  return () => {
    const s = handlers.get(type);
    if (!s) return
    s.delete(handler)
    if (s.size === 0) handlers.delete(type)
  };
}

/** Request/response call into the WPF host (product.* methods). */
export function callDotnet<T>(
  type: string,
  payload: unknown = {},
  timeoutMs = 8000
): Promise<T> {
  if (!isDesktop()) {
    return Promise.reject(new Error('NOT_DESKTOP'))
  }
  ensureListening();
  const requestId = `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => {
      pending.delete(requestId)
      reject(new Error(`Timeout waiting for ${type}`))
    }, timeoutMs)
    pending.set(requestId, {
      resolve: resolve as (value: unknown) => void,
      reject: (err: Error) => {
        if (
          !type.startsWith('auth.') &&
          (err.message.startsWith('AUTH_REQUIRED:') || err.message.startsWith('INVALID_TOKEN:'))
        ) {
          for (const listener of [...bridgeUnauthorizedListeners]) {
            try {
              listener()
            } catch {
              // Ignore listener errors.
            }
          }
        }
        reject(err)
      },
      timer,
    })
    sendToDotnet(type, { ...(payload as object), requestId })
  })
}
