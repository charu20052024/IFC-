import AppShell from './shell/AppShell'
import { AuthProvider } from './features/auth/AuthContext'
import { AuthGate } from './features/auth/AuthScreens'

function App() {
  return (
    <AuthProvider>
      <AuthGate>
        <AppShell />
      </AuthGate>
    </AuthProvider>
  )
}

export default App
