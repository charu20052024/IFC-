import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react'
import {
  clearDesktopBearerToken,
  subscribeDesktopUnauthorized,
} from '../../shell/desktopApi'
import { invalidateDesktopProductCache } from '../../shell/products/mock-data'
import { isDesktop, subscribeBridgeUnauthorized } from '../../webview'
import { createAuthService, formatAuthError } from './services/authService'
import type {
  AuthenticatedUser,
  AuthService,
  AuthStatusResult,
  AuthTransportMode,
  BootstrapOwnerInput,
  RecoveryResetInput,
} from './types'

export interface AuthContextValue {
  loading: boolean
  transport: AuthTransportMode
  needsBootstrap: boolean
  authenticated: boolean
  pinLoginAvailable: boolean
  user: AuthenticatedUser | null
  permissions: string[]
  sessionNotice: string | null
  connectionError: string | null
  pendingRecoveryKey: string | null
  can: (permission: string) => boolean
  canAny: (permissions: readonly string[]) => boolean
  refreshStatus: () => Promise<void>
  bootstrapOwner: (input: BootstrapOwnerInput) => Promise<void>
  acknowledgeRecoveryKey: () => void
  loginWithPassword: (username: string, password: string) => Promise<void>
  loginWithPin: (username: string, pin: string) => Promise<void>
  resetOwnerPassword: (input: RecoveryResetInput) => Promise<{
    message: string
    newRecoveryKey?: string
  }>
  logout: () => Promise<void>
}

const AuthContext = createContext<AuthContextValue | null>(null)

export interface AuthProviderProps {
  children?: ReactNode
  authService?: AuthService
  initialStatus?: AuthStatusResult
}

export const AuthProvider = ({
  children,
  authService: providedService,
  initialStatus,
}: AuthProviderProps) => {
  const service = useMemo(
    () => providedService ?? createAuthService(),
    [providedService]
  )

  const [loading, setLoading] = useState(!initialStatus)
  const [transport, setTransport] = useState<AuthTransportMode>(
    initialStatus?.transport ?? (isDesktop() ? 'desktop-webview' : 'desktop-unavailable')
  )
  const [needsBootstrap, setNeedsBootstrap] = useState(
    initialStatus?.needsBootstrap ?? false
  )
  const [authenticated, setAuthenticated] = useState(
    initialStatus?.authenticated ?? false
  )
  const [pinLoginAvailable, setPinLoginAvailable] = useState(
    initialStatus?.pinLoginAvailable ?? false
  )
  const [user, setUser] = useState<AuthenticatedUser | null>(
    initialStatus?.user ?? null
  )
  const [permissions, setPermissions] = useState<string[]>(
    initialStatus?.permissions ?? []
  )
  const [connectionError, setConnectionError] = useState<string | null>(
    initialStatus?.apiError ?? null
  )
  const [sessionNotice, setSessionNotice] = useState<string | null>(null)
  const [pendingRecoveryKey, setPendingRecoveryKey] = useState<string | null>(null)

  const handleSessionLost = useCallback(() => {
    clearDesktopBearerToken()
    invalidateDesktopProductCache()
    setAuthenticated(false)
    setUser(null)
    setPermissions([])
    setPendingRecoveryKey(null)
    setSessionNotice('Your session expired or was signed out. Sign in to continue.')
  }, [])

  useEffect(() => {
    const unsubHttp = subscribeDesktopUnauthorized(handleSessionLost)
    const unsubBridge = subscribeBridgeUnauthorized(handleSessionLost)
    return () => {
      unsubHttp()
      unsubBridge()
    }
  }, [handleSessionLost])

  const refreshStatus = useCallback(async () => {
    setLoading(true)
    try {
      const next = await service.getStatus()
      setTransport(next.transport)
      setNeedsBootstrap(next.needsBootstrap)
      setAuthenticated(next.authenticated)
      setPinLoginAvailable(Boolean(next.pinLoginAvailable))
      setUser(next.user)
      setPermissions(next.permissions)
      setConnectionError(next.apiError ?? null)
    } catch (err) {
      setTransport(isDesktop() ? 'desktop-webview' : 'desktop-unavailable')
      setNeedsBootstrap(false)
      setAuthenticated(false)
      setPinLoginAvailable(false)
      setUser(null)
      setPermissions([])
      setConnectionError(formatAuthError(err))
    } finally {
      setLoading(false)
    }
  }, [service])

  useEffect(() => {
    if (initialStatus) return
    let active = true
    void (async () => {
      try {
        const next = await service.getStatus()
        if (!active) return
        setTransport(next.transport)
        setNeedsBootstrap(next.needsBootstrap)
        setAuthenticated(next.authenticated)
        setPinLoginAvailable(Boolean(next.pinLoginAvailable))
        setUser(next.user)
        setPermissions(next.permissions)
        setConnectionError(next.apiError ?? null)
      } catch (err) {
        if (!active) return
        setTransport(isDesktop() ? 'desktop-webview' : 'desktop-unavailable')
        setNeedsBootstrap(false)
        setAuthenticated(false)
        setPinLoginAvailable(false)
        setUser(null)
        setPermissions([])
        setConnectionError(formatAuthError(err))
      } finally {
        if (active) setLoading(false)
      }
    })()
    return () => {
      active = false
    }
  }, [initialStatus, service])

  const bootstrapOwner = useCallback(
    async (input: BootstrapOwnerInput) => {
      const res = await service.bootstrapOwner(input)
      setNeedsBootstrap(false)
      setAuthenticated(Boolean(res.authenticated && res.user))
      setUser(res.user)
      setPermissions(res.permissions)
      setPendingRecoveryKey(res.recoveryKey)
      setSessionNotice(null)
      setConnectionError(null)
    },
    [service]
  )

  const acknowledgeRecoveryKey = useCallback(() => {
    setPendingRecoveryKey(null)
  }, [])

  const loginWithPassword = useCallback(
    async (username: string, password: string) => {
      const res = await service.loginWithPassword(username, password)
      setNeedsBootstrap(false)
      setAuthenticated(Boolean(res.authenticated && res.user))
      setUser(res.user)
      setPermissions(res.permissions)
      setPendingRecoveryKey(null)
      setSessionNotice(null)
      setConnectionError(null)
    },
    [service]
  )

  const loginWithPin = useCallback(
    async (username: string, pin: string) => {
      const res = await service.loginWithPin(username, pin)
      setNeedsBootstrap(false)
      setAuthenticated(Boolean(res.authenticated && res.user))
      setUser(res.user)
      setPermissions(res.permissions)
      setPendingRecoveryKey(null)
      setSessionNotice(null)
      setConnectionError(null)
    },
    [service]
  )

  const resetOwnerPassword = useCallback(
    async (input: RecoveryResetInput) => {
      const res = await service.resetOwnerPassword(input)
      setAuthenticated(false)
      setUser(null)
      setPermissions([])
      setPendingRecoveryKey(null)
      setSessionNotice(
        'Owner password updated. Sign in with your new password and keep the new recovery key safe.'
      )
      return {
        message: res.message,
        newRecoveryKey: res.newRecoveryKey,
      }
    },
    [service]
  )

  const logout = useCallback(async () => {
    await service.logout()
    setAuthenticated(false)
    setUser(null)
    setPermissions([])
    setPendingRecoveryKey(null)
    setSessionNotice('Signed out cleanly.')
    try {
      const next = await service.getStatus()
      setPinLoginAvailable(Boolean(next.pinLoginAvailable))
      setNeedsBootstrap(next.needsBootstrap)
    } catch {
      // Keep prior pinLoginAvailable state if status check fails during sign-out.
    }
  }, [service])

  const permissionSet = useMemo(() => new Set(permissions), [permissions])

  const can = useCallback(
    (permission: string) => permissionSet.has(permission),
    [permissionSet]
  )

  const canAny = useCallback(
    (required: readonly string[]) => required.some((perm) => permissionSet.has(perm)),
    [permissionSet]
  )

  const value = useMemo<AuthContextValue>(
    () => ({
      loading,
      transport,
      needsBootstrap,
      authenticated,
      pinLoginAvailable,
      user,
      permissions,
      sessionNotice,
      connectionError,
      pendingRecoveryKey,
      can,
      canAny,
      refreshStatus,
      bootstrapOwner,
      acknowledgeRecoveryKey,
      loginWithPassword,
      loginWithPin,
      resetOwnerPassword,
      logout,
    }),
    [
      loading,
      transport,
      needsBootstrap,
      authenticated,
      pinLoginAvailable,
      user,
      permissions,
      sessionNotice,
      connectionError,
      pendingRecoveryKey,
      can,
      canAny,
      refreshStatus,
      bootstrapOwner,
      acknowledgeRecoveryKey,
      loginWithPassword,
      loginWithPin,
      resetOwnerPassword,
      logout,
    ]
  )

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext)
  if (!ctx) {
    throw new Error('useAuth must be used inside an AuthProvider')
  }
  return ctx
}

export function useOptionalAuth(): AuthContextValue | null {
  return useContext(AuthContext)
}
