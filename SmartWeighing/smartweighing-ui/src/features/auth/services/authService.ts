import {
  clearDesktopBearerToken,
  DEFAULT_DESKTOP_API_BASE_URL,
  DesktopHttpDomainError,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
  setDesktopBearerToken,
  type DesktopHttpOptions,
} from '../../../shell/desktopApi'
import { invalidateDesktopProductCache } from '../../../shell/products/mock-data'
import { callDotnet, isDesktop } from '../../../webview'
import type {
  AuthenticatedUser,
  AuthService,
  AuthStatusResult,
  BootstrapOwnerInput,
  BootstrapOwnerResponse,
  LoginResponse,
  RecoveryResetInput,
  RecoveryResetResponse,
} from '../types'

interface RawAuthBridgePayload {
  needsBootstrap?: boolean
  authenticated?: boolean
  hasPin?: boolean
  pinLoginAvailable?: boolean
  user?: AuthenticatedUser | null
  permissions?: string[]
  recoveryKey?: string
  accessToken?: string
  expiresAtUtc?: string
}

export interface CreateAuthServiceOptions extends DesktopHttpOptions {
  isDesktopFn?: () => boolean
  callDotnetFn?: typeof callDotnet
}

const DOMAIN_ERROR_CODE_RE = /^[A-Z][A-Z0-9_]{2,39}$/

export function formatAuthError(err: unknown): string {
  const raw = err instanceof Error ? err.message : String(err ?? 'Authentication failed')
  const colonIdx = raw.indexOf(':')
  if (colonIdx > 0) {
    const code = raw.slice(0, colonIdx).trim()
    const detail = raw.slice(colonIdx + 1).trim()
    if (DOMAIN_ERROR_CODE_RE.test(code)) {
      switch (code) {
        case 'ACCOUNT_LOCKED':
          return detail || 'This account is temporarily locked due to repeated failed attempts.'
        case 'USER_INACTIVE':
          return 'This account has been deactivated. Contact an Owner or Manager.'
        case 'INVALID_CREDENTIALS':
          return 'Invalid username or credentials.'
        case 'INVALID_RECOVERY_KEY':
          return detail || 'The recovery key is invalid or has already been used.'
        case 'BOOTSTRAP_ALREADY_COMPLETED':
          return 'An initial Owner account already exists. Refresh to sign in.'
        case 'AUTH_REQUIRED':
        case 'INVALID_TOKEN':
          return 'Your session is missing, expired, or has been signed out. Sign in to continue.'
        case 'FORBIDDEN_PERMISSION':
        case 'OWNER_ROLE_REQUIRED':
          return detail || 'You do not have permission for this action.'
        case 'INVALID_USERNAME':
        case 'INVALID_DISPLAY_NAME':
        case 'INVALID_PASSWORD':
        case 'INVALID_PIN':
          return detail || raw
        default:
          return detail || raw
      }
    }
  }
  return raw
}

export function createAuthService(options: CreateAuthServiceOptions = {}): AuthService {
  const checkDesktop = options.isDesktopFn ?? isDesktop
  const invokeDotnet = options.callDotnetFn ?? callDotnet
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl ?? DEFAULT_DESKTOP_API_BASE_URL)
  const fetchFn = options.fetchFn ?? fetch
  const statusTimeoutMs = options.timeoutMs ?? 2500
  const mutationTimeoutMs = Math.max(options.timeoutMs ?? 8000, 5000)

  return {
    getStatus: async (): Promise<AuthStatusResult> => {
      if (checkDesktop()) {
        try {
          const res = await invokeDotnet<RawAuthBridgePayload>('auth.status', {})
          return {
            transport: 'desktop-webview',
            needsBootstrap: Boolean(res.needsBootstrap),
            authenticated: Boolean(res.authenticated && res.user),
            hasPin: Boolean(res.hasPin ?? res.user?.hasPin),
            pinLoginAvailable: Boolean(res.pinLoginAvailable),
            user: res.authenticated && res.user ? res.user : null,
            permissions: Array.isArray(res.permissions) ? res.permissions : [],
            apiError: null,
          }
        } catch (err) {
          return {
            transport: 'desktop-webview',
            needsBootstrap: false,
            authenticated: false,
            hasPin: false,
            pinLoginAvailable: false,
            user: null,
            permissions: [],
            apiError: formatAuthError(err),
          }
        }
      }

      try {
        const { data } = await fetchDesktopApiJson<RawAuthBridgePayload>(
          baseUrl,
          '/api/auth/status',
          { method: 'GET', headers: { Accept: 'application/json' } },
          { fetchFn, timeoutMs: statusTimeoutMs }
        )
        return {
          transport: 'browser-http',
          needsBootstrap: Boolean(data.needsBootstrap),
          authenticated: Boolean(data.authenticated && data.user),
          hasPin: Boolean(data.hasPin ?? data.user?.hasPin),
          pinLoginAvailable: Boolean(data.pinLoginAvailable),
          user: data.authenticated && data.user ? data.user : null,
          permissions: Array.isArray(data.permissions) ? data.permissions : [],
          apiError: null,
        }
      } catch (err) {
        if (err instanceof DesktopHttpDomainError) {
          return {
            transport: 'browser-http',
            needsBootstrap: false,
            authenticated: false,
            hasPin: false,
            pinLoginAvailable: false,
            user: null,
            permissions: [],
            apiError: formatAuthError(err),
          }
        }
        clearDesktopBearerToken()
        return {
          transport: 'desktop-unavailable',
          needsBootstrap: false,
          authenticated: false,
          hasPin: false,
          pinLoginAvailable: false,
          user: null,
          permissions: [],
          apiError:
            err instanceof Error
              ? err.message
              : `Desktop SQLite API unavailable at ${baseUrl}.`,
        }
      }
    },

    bootstrapOwner: async (input: BootstrapOwnerInput): Promise<BootstrapOwnerResponse> => {
      try {
        if (checkDesktop()) {
          const res = await invokeDotnet<RawAuthBridgePayload>('auth.bootstrapOwner', {
            username: input.username,
            displayName: input.displayName,
            password: input.password,
          })
          clearDesktopBearerToken()
          invalidateDesktopProductCache()
          return {
            authenticated: Boolean(res.authenticated),
            user: res.user!,
            permissions: Array.isArray(res.permissions) ? res.permissions : [],
            recoveryKey: res.recoveryKey ?? '',
            expiresAtUtc: res.expiresAtUtc,
          }
        }

        const { data } = await fetchDesktopApiJson<RawAuthBridgePayload>(
          baseUrl,
          '/api/auth/bootstrap-owner',
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
            body: JSON.stringify({
              username: input.username,
              displayName: input.displayName,
              password: input.password,
            }),
          },
          { fetchFn, timeoutMs: mutationTimeoutMs }
        )
        setDesktopBearerToken(data.accessToken ?? null)
        invalidateDesktopProductCache()
        return {
          authenticated: Boolean(data.authenticated),
          user: data.user!,
          permissions: Array.isArray(data.permissions) ? data.permissions : [],
          recoveryKey: data.recoveryKey ?? '',
          expiresAtUtc: data.expiresAtUtc,
        }
      } catch (err) {
        throw new Error(formatAuthError(err))
      }
    },

    loginWithPassword: async (username: string, password: string): Promise<LoginResponse> => {
      try {
        if (checkDesktop()) {
          const res = await invokeDotnet<RawAuthBridgePayload>('auth.login', {
            username,
            password,
          })
          clearDesktopBearerToken()
          invalidateDesktopProductCache()
          return {
            authenticated: Boolean(res.authenticated),
            user: res.user!,
            permissions: Array.isArray(res.permissions) ? res.permissions : [],
            expiresAtUtc: res.expiresAtUtc,
          }
        }

        const { data } = await fetchDesktopApiJson<RawAuthBridgePayload>(
          baseUrl,
          '/api/auth/login',
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
            body: JSON.stringify({ username, password }),
          },
          { fetchFn, timeoutMs: mutationTimeoutMs }
        )
        setDesktopBearerToken(data.accessToken ?? null)
        invalidateDesktopProductCache()
        return {
          authenticated: Boolean(data.authenticated),
          user: data.user!,
          permissions: Array.isArray(data.permissions) ? data.permissions : [],
          expiresAtUtc: data.expiresAtUtc,
        }
      } catch (err) {
        throw new Error(formatAuthError(err))
      }
    },

    loginWithPin: async (username: string, pin: string): Promise<LoginResponse> => {
      try {
        if (checkDesktop()) {
          const res = await invokeDotnet<RawAuthBridgePayload>('auth.verifyPin', {
            username,
            pin,
          })
          clearDesktopBearerToken()
          invalidateDesktopProductCache()
          return {
            authenticated: Boolean(res.authenticated),
            user: res.user!,
            permissions: Array.isArray(res.permissions) ? res.permissions : [],
            expiresAtUtc: res.expiresAtUtc,
          }
        }

        const { data } = await fetchDesktopApiJson<RawAuthBridgePayload>(
          baseUrl,
          '/api/auth/verify-pin',
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
            body: JSON.stringify({ username, pin }),
          },
          { fetchFn, timeoutMs: mutationTimeoutMs }
        )
        setDesktopBearerToken(data.accessToken ?? null)
        invalidateDesktopProductCache()
        return {
          authenticated: Boolean(data.authenticated),
          user: data.user!,
          permissions: Array.isArray(data.permissions) ? data.permissions : [],
          expiresAtUtc: data.expiresAtUtc,
        }
      } catch (err) {
        throw new Error(formatAuthError(err))
      }
    },

    resetOwnerPassword: async (input: RecoveryResetInput): Promise<RecoveryResetResponse> => {
      try {
        if (checkDesktop()) {
          const res = await invokeDotnet<RecoveryResetResponse>('auth.resetOwnerPassword', {
            username: input.username,
            recoveryKey: input.recoveryKey,
            newPassword: input.newPassword,
          })
          clearDesktopBearerToken()
          return res
        }

        const { data } = await fetchDesktopApiJson<RecoveryResetResponse>(
          baseUrl,
          '/api/auth/reset-owner-password',
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
            body: JSON.stringify({
              username: input.username,
              recoveryKey: input.recoveryKey,
              newPassword: input.newPassword,
            }),
          },
          { fetchFn, timeoutMs: mutationTimeoutMs }
        )
        clearDesktopBearerToken()
        return data
      } catch (err) {
        throw new Error(formatAuthError(err))
      }
    },

    logout: async (): Promise<void> => {
      try {
        if (checkDesktop()) {
          await invokeDotnet('auth.logout', {})
        } else {
          await fetchDesktopApiJson(
            baseUrl,
            '/api/auth/logout',
            {
              method: 'POST',
              headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
              body: '{}',
            },
            { fetchFn, timeoutMs: mutationTimeoutMs }
          )
        }
      } catch {
        // Session may already be expired/revoked on host; still clear local state cleanly.
      } finally {
        clearDesktopBearerToken()
        invalidateDesktopProductCache()
      }
    },
  }
}

export const defaultAuthService = createAuthService()
