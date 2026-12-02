import axios, { type AxiosError, type InternalAxiosRequestConfig } from 'axios';
import type { Tokens } from './types';

let accessToken: string | null = null;
let expiresAt = 0;
const tokenListeners = new Set<(t: Tokens | null) => void>();

export const getAccessToken = () => accessToken;
export const tokenExpiresAt = () => expiresAt;

/** Keeps the access token in memory only (never in storage), so other scripts and other tabs can't read it. */
export function setTokens(t: Tokens | null) {
  accessToken = t?.accessToken ?? null;
  expiresAt = t ? Date.parse(t.expiresAt) : 0;
  tokenListeners.forEach(l => l(t));
}
export function onTokens(l: (t: Tokens | null) => void) { tokenListeners.add(l); return () => { tokenListeners.delete(l); }; }

export const baseURL = import.meta.env.VITE_API_URL ?? '/api';

// withCredentials lets the httpOnly refresh cookie and the sign-in step cookie travel.
const api = axios.create({ baseURL, withCredentials: true, timeout: 120_000 });

api.interceptors.request.use(cfg => {
  if (accessToken) cfg.headers.Authorization = `Bearer ${accessToken}`;
  return cfg;
});

// Single flight: many 401s at once share one refresh.
let refreshing: Promise<Tokens> | null = null;
export function refreshTokens(): Promise<Tokens> {
  refreshing ??= axios.post<Tokens>(`${baseURL}/auth/refresh`, {}, { withCredentials: true })
    .then(r => { setTokens(r.data); return r.data; })
    .finally(() => { refreshing = null; });
  return refreshing;
}

let onSignedOut: () => void = () => {};
export function setSignedOutHandler(f: () => void) { onSignedOut = f; }

api.interceptors.response.use(undefined, async (error: AxiosError) => {
  const original = error.config as (InternalAxiosRequestConfig & { _retried?: boolean }) | undefined;
  const isAuthCall = original?.url?.startsWith('/auth/') ?? false;
  if (error.response?.status === 401 && original && !original._retried && !isAuthCall) {
    original._retried = true;
    try {
      const t = await refreshTokens();
      original.headers.Authorization = `Bearer ${t.accessToken}`;
      return api(original);
    } catch {
      setTokens(null);
      onSignedOut();
    }
  }
  return Promise.reject(error);
});

/** The server's message for a failed call, or the fallback. */
export function errorMessage(err: unknown, fallback = 'Something went wrong. Please try again.'): string {
  const e = err as { response?: { status?: number; data?: unknown }; code?: string; message?: string };
  const data = e?.response?.data as { message?: string; title?: string; errors?: Record<string, string[]> } | undefined;
  if (data?.message) return data.message;
  if (data?.errors) { const first = Object.values(data.errors)[0]?.[0]; if (first) return first; }
  if (!e?.response && (e?.code === 'ERR_NETWORK' || e?.code === 'ECONNABORTED')) return "Can't reach the server. Check your connection.";
  if (e?.response?.status === 429) return 'Too many requests. Please wait a moment and try again.';
  return fallback;
}

export const statusOf = (err: unknown): number | undefined => (err as { response?: { status?: number } })?.response?.status;

export default api;
