/* ==========================================================================
   Growth Enzyme WeighPOS — Desktop Loopback HTTP Client Helper
   Shared fetch/timeout/error-mapping helper for standalone browser sessions
   talking to the running WPF desktop loopback server (127.0.0.1:5174).
   Holds optional bearer token strictly in module memory (never web storage).
   ========================================================================== */

export const DEFAULT_DESKTOP_API_BASE_URL = 'http://127.0.0.1:5174'

const CREDENTIAL_AUTH_PATHS = new Set([
  '/api/auth/login',
  '/api/auth/verify-pin',
  '/api/auth/reset-owner-password',
  '/api/auth/bootstrap-owner',
])

let inMemoryBearerToken: string | null = null
const unauthorizedListeners = new Set<() => void>()

export function setDesktopBearerToken(token: string | null): void {
  inMemoryBearerToken = token && token.trim().length > 0 ? token.trim() : null
}

export function getDesktopBearerToken(): string | null {
  return inMemoryBearerToken
}

export function clearDesktopBearerToken(): void {
  inMemoryBearerToken = null
}

export function subscribeDesktopUnauthorized(listener: () => void): () => void {
  unauthorizedListeners.add(listener)
  return () => {
    unauthorizedListeners.delete(listener)
  }
}

export interface DesktopHttpOptions {
  baseUrl?: string
  fetchFn?: typeof fetch
  timeoutMs?: number
}

export class DesktopHttpDomainError extends Error {
  readonly status: number

  constructor(message: string, status: number) {
    super(message)
    this.name = 'DesktopHttpDomainError'
    this.status = status
  }
}

export function normalizeDesktopBaseUrl(baseUrl?: string): string {
  return (baseUrl ?? DEFAULT_DESKTOP_API_BASE_URL).trim().replace(/\/+$/, '')
}

export async function fetchDesktopApiJson<T>(
  baseUrl: string,
  path: string,
  init: RequestInit,
  options: { fetchFn: typeof fetch; timeoutMs: number }
): Promise<{ status: number; data: T }> {
  if (!import.meta.env.DEV) {
    throw new Error('The desktop loopback API is available only in the Vite development preview.')
  }

  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), options.timeoutMs)

  const headers = new Headers(init.headers)
  if (inMemoryBearerToken && !headers.has('Authorization')) {
    headers.set('Authorization', `Bearer ${inMemoryBearerToken}`)
  }

  let response: Response
  try {
    response = await options.fetchFn(`${baseUrl}${path}`, {
      ...init,
      headers,
      signal: controller.signal,
    })
  } catch (err) {
    const reason =
      err instanceof Error && err.name === 'AbortError'
        ? `timed out after ${options.timeoutMs}ms`
        : err instanceof Error
          ? err.message
          : 'network error'
    throw new Error(
      `Desktop SQLite API unavailable at ${baseUrl} (${reason}). Ensure SmartWeighing Desktop is running.`
    )
  } finally {
    clearTimeout(timer)
  }

  let parsed: unknown = null
  try {
    parsed = await response.json()
  } catch {
    parsed = null
  }

  if (!response.ok) {
    const serverError =
      parsed &&
      typeof parsed === 'object' &&
      'error' in parsed &&
      typeof (parsed as { error?: unknown }).error === 'string'
        ? (parsed as { error: string }).error
        : `HTTP ${response.status}`

    const cleanPath = path.split('?')[0]
    if (response.status === 401 && !CREDENTIAL_AUTH_PATHS.has(cleanPath)) {
      inMemoryBearerToken = null
      for (const listener of [...unauthorizedListeners]) {
        try {
          listener()
        } catch {
          // Listener failure must not mask HTTP 401 handling.
        }
      }
    }

    if (response.status >= 400 && response.status < 500) {
      throw new DesktopHttpDomainError(serverError, response.status)
    }
    throw new Error(`Desktop SQLite API error (${response.status}): ${serverError}`)
  }

  return { status: response.status, data: parsed as T }
}
