export type AuthTransportMode = 'desktop-webview' | 'browser-http' | 'desktop-unavailable'

export interface AuthenticatedUser {
  id: string
  username: string
  displayName: string
  roles: string[]
  terminalId?: string | null
  hasPin?: boolean
}

export interface AuthStatusResult {
  transport: AuthTransportMode
  needsBootstrap: boolean
  authenticated: boolean
  hasPin?: boolean
  pinLoginAvailable?: boolean
  user: AuthenticatedUser | null
  permissions: string[]
  apiError?: string | null
}

export interface BootstrapOwnerInput {
  username: string
  displayName: string
  password: string
}

export interface BootstrapOwnerResponse {
  authenticated: boolean
  user: AuthenticatedUser
  permissions: string[]
  recoveryKey: string
  expiresAtUtc?: string
}

export interface LoginResponse {
  authenticated: boolean
  user: AuthenticatedUser
  permissions: string[]
  pinLoginAvailable?: boolean
  expiresAtUtc?: string
}

export interface RecoveryResetInput {
  username: string
  recoveryKey: string
  newPassword: string
}

export interface RecoveryResetResponse {
  ok: boolean
  code: string
  message: string
  newRecoveryKey?: string
}

export interface AuthService {
  getStatus: () => Promise<AuthStatusResult>
  bootstrapOwner: (input: BootstrapOwnerInput) => Promise<BootstrapOwnerResponse>
  loginWithPassword: (username: string, password: string) => Promise<LoginResponse>
  loginWithPin: (username: string, pin: string) => Promise<LoginResponse>
  resetOwnerPassword: (input: RecoveryResetInput) => Promise<RecoveryResetResponse>
  logout: () => Promise<void>
}
