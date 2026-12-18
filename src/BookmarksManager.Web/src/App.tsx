import { useEffect } from 'react'
import { Navigate, Route, Routes, useLocation, useNavigate } from 'react-router'
import { getApiKey, setUnauthorizedHandler } from './api'
import { AddPage } from './pages/AddPage'
import { HomePage } from './pages/HomePage'
import { LoginPage } from './pages/LoginPage'
import { SetupPage } from './pages/SetupPage'

/** Sends the user to /login (and back here after login) when there is no API key. */
function RequireKey({ children }: { children: React.ReactNode }) {
  const location = useLocation()
  if (!getApiKey()) {
    const back = location.pathname + location.search
    return <Navigate to={`/login?next=${encodeURIComponent(back)}`} replace />
  }
  return <>{children}</>
}

export function App() {
  const navigate = useNavigate()
  const location = useLocation()

  useEffect(() => {
    setUnauthorizedHandler(() => {
      const back = location.pathname + location.search
      navigate(`/login?next=${encodeURIComponent(back)}`, { replace: true })
    })
  }, [navigate, location])

  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/" element={<RequireKey><HomePage /></RequireKey>} />
      <Route path="/add" element={<RequireKey><AddPage /></RequireKey>} />
      <Route path="/setup" element={<RequireKey><SetupPage /></RequireKey>} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  )
}
