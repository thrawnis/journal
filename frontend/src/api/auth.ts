import api from './client';
import type { MfaStatus, SessionInfo, Tokens } from './types';

export interface MfaMethods { passkey: boolean; totp: boolean; recovery: boolean }
export type LoginResult =
  | Tokens
  | { requiresMfa: true; userId: string; methods: MfaMethods }
  | { requiresMfaSetup: true; userId: string };
export interface Enrolled { tokens: Tokens; recoveryCodes: string[] }
type Json = Record<string, unknown>;

export const authApi = {
  /** origin: the address this page is open at, so the server can say whether passkeys work here. */
  config: (origin?: string) => api.get<{ registrationOpen: boolean; passkeysAvailable?: boolean; passkeyProblem?: string | null; sso?: { name: string } | null }>(
    '/auth/config', { params: origin ? { origin } : undefined }).then(r => r.data),
  register: (userName: string, password: string, timeZoneId: string) =>
    api.post<{ userId: string; requiresMfaSetup: true }>('/auth/register', { userName, password, timeZoneId }).then(r => r.data),
  login: (userName: string, password: string, rememberMe: boolean) =>
    api.post<LoginResult>('/auth/login', { userName, password, rememberMe }).then(r => r.data),

  totpSetup: (userId: string) => api.post<{ sharedKey: string; authenticatorUri: string }>('/auth/mfa/totp/setup', { userId }).then(r => r.data),
  totpEnroll: (userId: string, code: string) => api.post<Enrolled>('/auth/mfa/totp/enroll', { userId, code }).then(r => r.data),
  totpVerify: (userId: string, code: string) => api.post<Tokens>('/auth/mfa/totp/verify', { userId, code }).then(r => r.data),
  recoveryVerify: (userId: string, code: string) => api.post<Tokens>('/auth/mfa/recovery/verify', { userId, code }).then(r => r.data),

  passkeyRegisterBegin: (userId: string) => api.post<Json>('/auth/passkey/register/begin', { userId }).then(r => r.data),
  passkeyRegisterComplete: (userId: string, attestationResponseJson: string, deviceName: string) =>
    api.post<Enrolled>('/auth/passkey/register/complete', { userId, attestationResponseJson, deviceName }).then(r => r.data),
  passkeyLoginBegin: (userId: string) => api.post<Json>('/auth/passkey/login/begin', { userId }).then(r => r.data),
  passkeyLoginComplete: (userId: string, assertionResponseJson: string) =>
    api.post<Tokens>('/auth/passkey/login/complete', { userId, assertionResponseJson }).then(r => r.data),
  passkeySigninBegin: (rememberMe: boolean) => api.post<Json>('/auth/passkey/signin/begin', { rememberMe }).then(r => r.data),
  passkeySigninComplete: (assertionResponseJson: string) =>
    api.post<Tokens>('/auth/passkey/signin/complete', { assertionResponseJson }).then(r => r.data),

  logout: () => api.post('/auth/logout'),
  logoutAll: () => api.post('/auth/logout-all'),
  sessions: () => api.get<SessionInfo[]>('/auth/sessions').then(r => r.data),
  endSession: (id: string) => api.delete(`/auth/sessions/${encodeURIComponent(id)}`),
  changePassword: (currentPassword: string, newPassword: string) =>
    api.post<{ message: string }>('/auth/change-password', { currentPassword, newPassword }).then(r => r.data),

  confirmWithPassword: (password: string) => api.post<{ reauthToken: string }>('/auth/confirm-identity', { password }).then(r => r.data.reauthToken),
  confirmWithTotp: (totpCode: string) => api.post<{ reauthToken: string }>('/auth/confirm-identity', { totpCode }).then(r => r.data.reauthToken),
  confirmPasskeyBegin: () => api.post<Json>('/auth/confirm-identity/passkey').then(r => r.data),
  confirmWithPasskey: (assertionResponseJson: string) =>
    api.post<{ reauthToken: string }>('/auth/confirm-identity', { assertionResponseJson }).then(r => r.data.reauthToken),

  // App lock. The lock screen has no access token: these use the sign-in cookie.
  active: () => api.post('/auth/active'),
  unlockMethods: () => api.post<{ userName: string; passkey: boolean; totp: boolean }>('/auth/unlock/methods').then(r => r.data),
  unlockPasskeyBegin: () => api.post<Json>('/auth/unlock/passkey').then(r => r.data),
  unlock: (credential: { password?: string; totpCode?: string; assertionResponseJson?: string }) =>
    api.post<Tokens>('/auth/unlock', credential).then(r => r.data),
  unlockSignOut: () => api.post('/auth/unlock/sign-out'),
  setAppLock: (minutes: number, reauthToken: string) =>
    api.put<{ appLockMinutes: number }>('/auth/app-lock', { minutes, reauthToken }).then(r => r.data.appLockMinutes),

  mfaStatus: () => api.get<MfaStatus>('/auth/mfa/status').then(r => r.data),
  passkeyAddBegin: (reauthToken: string) => api.post<Json>('/auth/passkeys/add/begin', { reauthToken }).then(r => r.data),
  passkeyAddComplete: (attestationResponseJson: string, deviceName: string) =>
    api.post<{ id: number }>('/auth/passkeys/add/complete', { attestationResponseJson, deviceName }).then(r => r.data),
  passkeyRename: (id: number, name: string) => api.put(`/auth/passkeys/${id}`, { name }),
  passkeyRemove: (id: number, reauthToken: string) => api.post(`/auth/passkeys/${id}/remove`, { reauthToken }),
  totpResetSetup: (reauthToken: string) =>
    api.post<{ sharedKey: string; authenticatorUri: string }>('/auth/mfa/totp/reset-setup', { reauthToken }).then(r => r.data),
  totpResetEnroll: (code: string) => api.post('/auth/mfa/totp/reset-enroll', { code }),
  totpRemove: (reauthToken: string) => api.post('/auth/mfa/totp/remove', { reauthToken }),
  regenerateRecoveryCodes: (reauthToken: string) =>
    api.post<{ recoveryCodes: string[] }>('/auth/mfa/recovery/regenerate', { reauthToken }).then(r => r.data.recoveryCodes),
};

export interface SsoLink { id: number; name: string | null; createdAt: string; lastUsedAt: string | null }
export type SsoFinish = { mode: 'signin'; tokens: Tokens } | { mode: 'link' }
  /** No journal account is connected to that provider account: the person chooses what to do. */
  | { mode: 'unlinked'; provider: string; account: string | null };

/**
 * Single sign-on through an OpenID Connect provider (e.g. Authelia). begin/link
 * return the provider's address to open; the provider sends the browser back to
 * /api/auth/sso/callback, which forwards to the /sso page, which calls finish.
 */
export const ssoApi = {
  get: () => api.get<{ configured: boolean; name: string; links: SsoLink[] }>('/auth/sso').then(r => r.data),
  begin: (rememberMe: boolean) => api.post<{ url: string }>('/auth/sso/begin', { rememberMe }).then(r => r.data.url),
  link: (reauthToken: string) => api.post<{ url: string }>('/auth/sso/link', { reauthToken }).then(r => r.data.url),
  finish: () => api.post<SsoFinish>('/auth/sso/finish').then(r => r.data),
  /** Connects the provider account from an unlinked sign-in to the journal account signed in to since. */
  linkPending: () => api.post('/auth/sso/pending/link'),
  forgetPending: () => api.post('/auth/sso/pending/forget'),
  remove: (id: number, reauthToken: string) => api.post(`/auth/sso/${id}/remove`, { reauthToken }),
};

/** Leaves the app for the sign-in provider (a function so tests can replace it). */
export const goTo = { url: (url: string) => { window.location.assign(url); } };
