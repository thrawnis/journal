import { afterSignIn, type SignInState } from './utils/afterSignIn';
import DraftSync from './components/DraftSync';
import { lazy, Suspense, useEffect, type ReactNode } from 'react';
import { createBrowserRouter, Navigate, Outlet, RouterProvider, useLocation } from 'react-router-dom';
import { AuthProvider } from './contexts/AuthContext';
import { useAuth } from './contexts/auth';
import Layout from './components/Layout';
import DialogHost from './components/DialogHost';
import ReauthHost from './components/ReauthHost';
import Offline from './components/Offline';
import LockScreen from './components/LockScreen';
import Login from './pages/auth/Login';
import Feed from './pages/Feed';
import Day from './pages/Day';
import { installUnloadGuard } from './utils/unsaved';
import { tagStore } from './utils/tagStore';
import { templateStore } from './utils/templates';
import { moodStore } from './utils/moodStore';
import { applyAppearance } from './utils/appearance';

const Search = lazy(() => import('./pages/Search'));
const Ask = lazy(() => import('./pages/Ask'));
const SettingsHome = lazy(() => import('./pages/settings/Settings').then(m => ({ default: m.SettingsHome })));
const SettingsScreen = lazy(() => import('./pages/settings/Settings').then(m => ({ default: m.SettingsScreen })));
const WhatsNew = lazy(() => import('./pages/WhatsNew'));
const Import = lazy(() => import('./pages/Import'));
const Periods = lazy(() => import('./pages/Periods'));
const EntryPage = lazy(() => import('./pages/EntryPage'));
const TrashPage = lazy(() => import('./pages/Trash'));
const People = lazy(() => import('./pages/People'));
const Review = lazy(() => import('./pages/Review'));
const Admin = lazy(() => import('./pages/Admin'));
const Combine = lazy(() => import('./pages/Combine'));
const Book = lazy(() => import('./pages/Book'));
const SetupMfa = lazy(() => import('./pages/auth/SetupMfa'));
const Register = lazy(() => import('./pages/auth/Register'));
const RemindersOff = lazy(() => import('./pages/RemindersOff'));
const SsoConnect = lazy(() => import('./pages/auth/SsoConnect'));
const SsoReturn = lazy(() => import('./pages/auth/SsoReturn'));

function Splash() {
  return <div style={{ minHeight: '100dvh', display: 'flex', alignItems: 'center', justifyContent: 'center' }}><span className="spinner" aria-label="Loading" /></div>;
}

function RequireAuth({ children }: { children: ReactNode }) {
  const { status, retry } = useAuth();
  const location = useLocation();
  if (status === 'loading') return <Splash />;
  if (status === 'offline') return <Offline onRetry={retry} />;
  if (status === 'signedOut') return <Navigate to="/login" replace state={{ from: location.pathname + location.search + location.hash }} />;
  if (status === 'locked') return <LockScreen />;
  return <>{children}</>;
}

function SignedOutOnly({ children }: { children: ReactNode }) {
  const { status, retry } = useAuth();
  const next = afterSignIn(useLocation().state as SignInState | null);
  if (status === 'loading') return <Splash />;
  if (status === 'offline') return <Offline onRetry={retry} />;
  if (status === 'signedIn' || status === 'locked') return <Navigate to={next.to} replace state={next.state} />;
  return <>{children}</>;
}

function Root() {
  const { settings, status, locked } = useAuth();
  useEffect(() => { applyAppearance(settings?.theme, settings?.fontSize, settings?.pageWidth); }, [settings?.theme, settings?.fontSize, settings?.pageWidth]);
  useEffect(() => { if (status === 'signedOut') { tagStore.clear(); moodStore.clear(); templateStore.clear(); } }, [status]);
  return (
    <>
      {/* Locked: the page stays underneath as it was (so nothing being written is lost), out of reach until unlocked. */}
      <div inert={locked} aria-hidden={locked || undefined}>
        <Suspense fallback={<Splash />}><Outlet /></Suspense>
        {/* Where Modal draws dialogs: inside this element, so the lock covers and disables them too. */}
        <div id="dialogs" />
        <DialogHost />
        <ReauthHost />
        <DraftSync />
      </div>
      {locked && <LockScreen />}
    </>
  );
}

function NotFound() {
  return <div style={{ textAlign: 'center', padding: 40 }}><h1 style={{ fontSize: '1.4rem' }}>Not found</h1><a className="btn" href="/">Back to your journal</a></div>;
}

const router = createBrowserRouter([
  {
    element: <Root />,
    children: [
      { path: '/login', element: <SignedOutOnly><Login /></SignedOutOnly> },
      { path: '/register', element: <SignedOutOnly><Register /></SignedOutOnly> },
      { path: '/setup', element: <SignedOutOnly><SetupMfa /></SignedOutOnly> },
      // From a reminder email; works signed in or out.
      { path: '/reminders/off', element: <RemindersOff /> },
      // Back from single sign-on (signing in, or connecting it from Settings).
      { path: '/sso', element: <SsoReturn /> },
      { path: '/sso/connect', element: <RequireAuth><SsoConnect /></RequireAuth> },
      {
        element: <RequireAuth><Layout /></RequireAuth>,
        children: [
          { path: '/', element: <Feed /> },
          { path: '/day/:date', element: <Day /> },
          { path: '/search', element: <Search /> },
          { path: '/ask', element: <Ask /> },
          { path: '/settings', element: <SettingsHome /> },
          { path: '/settings/:screen', element: <SettingsScreen /> },
          { path: '/whats-new', element: <WhatsNew /> },
          { path: '/import', element: <Import /> },
          { path: '/periods', element: <Periods /> },
          { path: '/entry/:id', element: <EntryPage /> },
          { path: '/trash', element: <TrashPage /> },
          { path: '/people', element: <People /> },
          { path: '/review', element: <Review /> },
          { path: '/admin', element: <Admin /> },
          { path: '/book', element: <Book /> },
          { path: '/combine', element: <Combine /> },
        ],
      },
      { path: '*', element: <NotFound /> },
    ],
  },
]);

export default function App() {
  useEffect(installUnloadGuard, []);
  return (
    <AuthProvider>
      <RouterProvider router={router} />
    </AuthProvider>
  );
}
