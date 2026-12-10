import { useState, type FormEvent, type ReactNode } from 'react'
import { Badge, Button, Input } from '../../design-system/components'
import { IconScale } from '../../shell/icons'
import { useAuth } from './AuthContext'
import './auth.css'

const ROLE_DISPLAY: Record<string, string> = {
  owner: 'Owner',
  manager: 'Manager',
  cashier: 'Cashier',
  weighing_operator: 'Weighing operator',
  inventory_clerk: 'Inventory clerk',
  auditor: 'Auditor',
}

export function formatRoleLabel(roles: readonly string[]): string {
  if (!roles.length) return 'No role'
  return roles.map((r) => ROLE_DISPLAY[r] ?? r).join(', ')
}

const AuthFrame = ({
  title,
  subtitle,
  transportBadge,
  children,
}: {
  title: string
  subtitle: string
  transportBadge: string
  children: ReactNode
}) => (
  <div className="auth-viewport">
    <main className="auth-frame" aria-label={title}>
      <header className="auth-header">
        <div className="auth-brand-row">
          <div className="auth-brand">
            <span className="auth-brand__mark" aria-hidden>
              <IconScale />
            </span>
            <span className="auth-brand__name">WeighPOS</span>
          </div>
          <Badge variant="neutral">{transportBadge}</Badge>
        </div>
        <h1 className="auth-title">{title}</h1>
        <p className="auth-subtitle">{subtitle}</p>
      </header>
      {children}
    </main>
  </div>
)

const OwnerSetupScreen = ({ transportBadge }: { transportBadge: string }) => {
  const { bootstrapOwner, pendingRecoveryKey, acknowledgeRecoveryKey } = useAuth()
  const [username, setUsername] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [ackChecked, setAckChecked] = useState(false)
  const [copied, setCopied] = useState(false)
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState<string | null>(null)

  if (pendingRecoveryKey) {
    const handleCopy = async () => {
      try {
        await navigator.clipboard.writeText(pendingRecoveryKey)
        setCopied(true)
      } catch {
        setCopied(false)
      }
    }

    return (
      <AuthFrame
        title="Save Owner recovery key"
        subtitle="This one-time recovery key is shown once and stored only as a cryptographic hash. You need it to reset the Owner password without losing store data."
        transportBadge={transportBadge}
      >
        <div className="auth-recovery-slip">
          <span className="auth-recovery-slip__label">One-time Owner recovery key</span>
          <pre className="auth-recovery-slip__code" data-testid="owner-recovery-key">
            {pendingRecoveryKey}
          </pre>
          <div className="auth-recovery-slip__actions">
            <span className="auth-meta">Record on paper or an offline password vault</span>
            <Button type="button" variant="secondary" size="sm" onClick={() => void handleCopy()}>
              {copied ? 'Copied' : 'Copy key'}
            </Button>
          </div>
        </div>

        <label className="auth-checkbox-row">
          <input
            type="checkbox"
            checked={ackChecked}
            onChange={(e) => setAckChecked(e.target.checked)}
          />
          <span>I have recorded this one-time recovery key in a safe place</span>
        </label>

        <Button
          type="button"
          variant="primary"
          size="md"
          disabled={!ackChecked}
          onClick={acknowledgeRecoveryKey}
        >
          Continue to WeighPOS
        </Button>
      </AuthFrame>
    )
  }

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)

    if (password.length < 8) {
      setError('Password must be at least 8 characters.')
      return
    }
    if (password !== confirmPassword) {
      setError('Passwords do not match.')
      return
    }

    setSubmitting(true)
    try {
      await bootstrapOwner({
        username: username.trim(),
        displayName: displayName.trim(),
        password,
      })
      setPassword('')
      setConfirmPassword('')
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not create Owner account')
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <AuthFrame
      title="Set up store Owner"
      subtitle="No user accounts exist in SQLite yet. Create the primary Owner account to secure this terminal."
      transportBadge={transportBadge}
    >
      {error && (
        <div className="auth-alert auth-alert--error" role="alert">
          {error}
        </div>
      )}

      <form className="auth-form" onSubmit={(e) => void handleSubmit(e)}>
        <Input
          label="Owner username"
          autoComplete="username"
          placeholder="e.g. owner"
          value={username}
          onChange={(e) => setUsername(e.target.value)}
          required
        />
        <Input
          label="Display name"
          placeholder="e.g. Store Owner"
          value={displayName}
          onChange={(e) => setDisplayName(e.target.value)}
          required
        />
        <Input
          label="Password"
          type="password"
          autoComplete="new-password"
          placeholder="At least 8 characters"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          required
        />
        <Input
          label="Confirm password"
          type="password"
          autoComplete="new-password"
          value={confirmPassword}
          onChange={(e) => setConfirmPassword(e.target.value)}
          required
        />
        <Button type="submit" variant="primary" size="md" isLoading={submitting}>
          Create Owner account
        </Button>
      </form>
    </AuthFrame>
  )
}

const RecoveryResetScreen = ({
  transportBadge,
  onBackToLogin,
}: {
  transportBadge: string
  onBackToLogin: () => void
}) => {
  const { resetOwnerPassword } = useAuth()
  const [username, setUsername] = useState('')
  const [recoveryKey, setRecoveryKey] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [rotatedKey, setRotatedKey] = useState<string | null>(null)
  const [ackChecked, setAckChecked] = useState(false)
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState<string | null>(null)

  if (rotatedKey) {
    return (
      <AuthFrame
        title="Save new Owner recovery key"
        subtitle="Your Owner password has been reset and your previous recovery key is invalidated. Record the replacement key before signing in."
        transportBadge={transportBadge}
      >
        <div className="auth-recovery-slip">
          <span className="auth-recovery-slip__label">Replacement one-time recovery key</span>
          <pre className="auth-recovery-slip__code" data-testid="rotated-recovery-key">
            {rotatedKey}
          </pre>
        </div>

        <label className="auth-checkbox-row">
          <input
            type="checkbox"
            checked={ackChecked}
            onChange={(e) => setAckChecked(e.target.checked)}
          />
          <span>I have recorded the replacement recovery key</span>
        </label>

        <Button
          type="button"
          variant="primary"
          size="md"
          disabled={!ackChecked}
          onClick={() => {
            setRotatedKey(null)
            onBackToLogin()
          }}
        >
          Return to sign in
        </Button>
      </AuthFrame>
    )
  }

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    if (newPassword.length < 8) {
      setError('New password must be at least 8 characters.')
      return
    }
    if (newPassword !== confirmPassword) {
      setError('Passwords do not match.')
      return
    }

    setSubmitting(true)
    try {
      const res = await resetOwnerPassword({
        username: username.trim(),
        recoveryKey: recoveryKey.trim(),
        newPassword,
      })
      setRecoveryKey('')
      setNewPassword('')
      setConfirmPassword('')
      if (res.newRecoveryKey) {
        setRotatedKey(res.newRecoveryKey)
      } else {
        onBackToLogin()
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Recovery failed')
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <AuthFrame
      title="Reset Owner password"
      subtitle="Enter the Owner username and one-time recovery key. Resetting rotates the recovery key and clears active sessions."
      transportBadge={transportBadge}
    >
      {error && (
        <div className="auth-alert auth-alert--error" role="alert">
          {error}
        </div>
      )}

      <form className="auth-form" onSubmit={(e) => void handleSubmit(e)}>
        <Input
          label="Owner username"
          autoComplete="username"
          value={username}
          onChange={(e) => setUsername(e.target.value)}
          required
        />
        <Input
          label="One-time recovery key"
          placeholder="GWPOS-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX"
          value={recoveryKey}
          onChange={(e) => setRecoveryKey(e.target.value)}
          required
        />
        <Input
          label="New password"
          type="password"
          autoComplete="new-password"
          value={newPassword}
          onChange={(e) => setNewPassword(e.target.value)}
          required
        />
        <Input
          label="Confirm new password"
          type="password"
          autoComplete="new-password"
          value={confirmPassword}
          onChange={(e) => setConfirmPassword(e.target.value)}
          required
        />
        <Button type="submit" variant="primary" size="md" isLoading={submitting}>
          Reset Owner password
        </Button>
      </form>

      <div className="auth-footer">
        <button
          type="button"
          className="auth-text-link"
          onClick={() => {
            setRecoveryKey('')
            setNewPassword('')
            setConfirmPassword('')
            onBackToLogin()
          }}
        >
          Back to sign in
        </button>
      </div>
    </AuthFrame>
  )
}

const LoginScreen = ({
  transportBadge,
  onOpenRecovery,
}: {
  transportBadge: string
  onOpenRecovery: () => void
}) => {
  const { loginWithPassword, loginWithPin, sessionNotice, pinLoginAvailable } = useAuth()
  const [mode, setMode] = useState<'password' | 'pin'>('password')
  const effectiveMode = pinLoginAvailable ? mode : 'password'
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [pin, setPin] = useState('')
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    setSubmitting(true)
    try {
      if (effectiveMode === 'password') {
        await loginWithPassword(username.trim(), password)
        setPassword('')
      } else {
        await loginWithPin(username.trim(), pin.trim())
        setPin('')
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Sign in failed')
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <AuthFrame
      title="Sign in to terminal"
      subtitle="Authenticate with an active store operator account to access SQLite inventory and billing."
      transportBadge={transportBadge}
    >
      {sessionNotice && !error && (
        <div className="auth-alert auth-alert--info" role="status">
          {sessionNotice}
        </div>
      )}

      {error && (
        <div className="auth-alert auth-alert--error" role="alert">
          {error}
        </div>
      )}

      {pinLoginAvailable && (
        <div className="auth-segmented" role="tablist" aria-label="Sign-in method">
          <button
            type="button"
            role="tab"
            aria-selected={effectiveMode === 'password'}
            className={`auth-segmented__tab ${effectiveMode === 'password' ? 'auth-segmented__tab--active' : ''}`}
            onClick={() => {
              setMode('password')
              setPin('')
              setError(null)
            }}
          >
            Password
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={effectiveMode === 'pin'}
            className={`auth-segmented__tab ${effectiveMode === 'pin' ? 'auth-segmented__tab--active' : ''}`}
            onClick={() => {
              setMode('pin')
              setPassword('')
              setError(null)
            }}
          >
            Quick PIN
          </button>
        </div>
      )}

      <form className="auth-form" onSubmit={(e) => void handleSubmit(e)}>
        <Input
          label="Username"
          autoComplete="username"
          value={username}
          onChange={(e) => setUsername(e.target.value)}
          required
        />
        {effectiveMode === 'password' ? (
          <Input
            label="Password"
            type="password"
            autoComplete="current-password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
          />
        ) : (
          <Input
            label="Operator PIN"
            type="password"
            inputMode="numeric"
            placeholder="4–8 digit PIN"
            value={pin}
            onChange={(e) => setPin(e.target.value)}
            required
          />
        )}
        <Button type="submit" variant="primary" size="md" isLoading={submitting}>
          Sign in
        </Button>
      </form>

      <div className="auth-footer">
        <button
          type="button"
          className="auth-text-link"
          onClick={() => {
            setPassword('')
            setPin('')
            onOpenRecovery()
          }}
        >
          Recover Owner password
        </button>
      </div>
    </AuthFrame>
  )
}

export const AuthGate = ({ children }: { children: ReactNode }) => {
  const {
    loading,
    transport,
    needsBootstrap,
    authenticated,
    user,
    connectionError,
    pendingRecoveryKey,
    refreshStatus,
  } = useAuth()
  const [recoveryMode, setRecoveryMode] = useState(false)

  const transportBadge =
    transport === 'desktop-webview'
      ? 'Desktop SQLite'
      : transport === 'browser-http'
        ? 'Desktop HTTP API'
        : 'Desktop required'

  if (loading) {
    return (
      <AuthFrame
        title="Checking terminal session"
        subtitle="Verifying authentication status against the desktop SQLite host."
        transportBadge={transportBadge}
      >
        <div className="auth-alert auth-alert--info" role="status" aria-busy="true">
          Connecting to desktop authentication service…
        </div>
      </AuthFrame>
    )
  }

  if (transport === 'desktop-unavailable') {
    return (
      <AuthFrame
        title="Desktop host required"
        subtitle="Start SmartWeighing Desktop so operator sign-in and SQLite persistence can be verified natively."
        transportBadge={transportBadge}
      >
        {connectionError && (
          <div className="auth-alert auth-alert--error" role="alert">
            {connectionError}
          </div>
        )}
        <Button type="button" variant="primary" size="md" onClick={() => void refreshStatus()}>
          Reconnect desktop
        </Button>
      </AuthFrame>
    )
  }

  if (connectionError && !authenticated) {
    return (
      <AuthFrame
        title={
          transport === 'desktop-webview'
            ? 'Desktop authentication error'
            : 'Desktop API authentication error'
        }
        subtitle="The desktop SQLite host responded with an unexpected status error."
        transportBadge={transportBadge}
      >
        <div className="auth-alert auth-alert--error" role="alert">
          {connectionError}
        </div>
        <Button type="button" variant="primary" size="md" onClick={() => void refreshStatus()}>
          Retry sign-in check
        </Button>
      </AuthFrame>
    )
  }

  if (needsBootstrap || pendingRecoveryKey) {
    return <OwnerSetupScreen transportBadge={transportBadge} />
  }

  if (!authenticated || !user) {
    if (recoveryMode) {
      return (
        <RecoveryResetScreen
          transportBadge={transportBadge}
          onBackToLogin={() => setRecoveryMode(false)}
        />
      )
    }

    return (
      <LoginScreen
        transportBadge={transportBadge}
        onOpenRecovery={() => setRecoveryMode(true)}
      />
    )
  }

  return <>{children}</>
}
