/* ==========================================================================
   Growth Enzyme WeighPOS — Desktop Loopback HTTP Client Helper
   Shared fetch/timeout/error-mapping helper for standalone browser sessions
   talking to the running WPF desktop loopback server (127.0.0.1:5174).
   ========================================================================== */

export const DEFAULT_DESKTOP_API_BASE_URL = 'http://127.0.0.1:5174'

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
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), options.timeoutMs)

  let response: Response
  try {
    response = await options.fetchFn(`${baseUrl}${path}`, {
      ...init,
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

    if (response.status >= 400 && response.status < 500) {
      throw new DesktopHttpDomainError(serverError, response.status)
    }
    throw new Error(`Desktop SQLite API error (${response.status}): ${serverError}`)
  }

  return { status: response.status, data: parsed as T }
}
