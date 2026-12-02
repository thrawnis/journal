import { beforeEach, describe, expect, it, vi } from 'vitest';
import axios, { AxiosError, type AxiosAdapter, type InternalAxiosRequestConfig } from 'axios';
import api, { errorMessage, getAccessToken, setSignedOutHandler, setTokens } from '../api/client';

const tokens = (t: string) => ({ accessToken: t, expiresAt: '2030-01-01T00:00:00Z', role: 'User', userName: 'alice' });

function respond(config: InternalAxiosRequestConfig, status: number, data: unknown) {
  const res = { data, status, statusText: '', headers: {}, config };
  if (status >= 400) return Promise.reject(new AxiosError('fail', String(status), config, null, res));
  return Promise.resolve(res);
}

describe('API client', () => {
  beforeEach(() => { setTokens(null); vi.restoreAllMocks(); });

  it('sends the access token and refreshes once when it has expired', async () => {
    setTokens(tokens('old'));
    const seen: (string | undefined)[] = [];
    api.defaults.adapter = (async (config: InternalAxiosRequestConfig) => {
      seen.push(config.headers.Authorization as string | undefined);
      return respond(config, config.headers.Authorization === 'Bearer new' ? 200 : 401, { ok: true });
    }) as AxiosAdapter;
    const refresh = vi.spyOn(axios, 'post').mockResolvedValue({ data: tokens('new') });
    const [a, b] = await Promise.all([api.get('/entries'), api.get('/tags')]);
    expect(a.status).toBe(200);
    expect(b.status).toBe(200);
    expect(refresh).toHaveBeenCalledTimes(1);   // single flight
    expect(getAccessToken()).toBe('new');
    expect(seen.filter(s => s === 'Bearer old')).toHaveLength(2);
  });

  it('signs out when the refresh fails', async () => {
    setTokens(tokens('old'));
    api.defaults.adapter = (async (config: InternalAxiosRequestConfig) => respond(config, 401, {})) as AxiosAdapter;
    vi.spyOn(axios, 'post').mockRejectedValue(new Error('401'));
    const out = vi.fn();
    setSignedOutHandler(out);
    await expect(api.get('/entries')).rejects.toBeTruthy();
    expect(out).toHaveBeenCalled();
    expect(getAccessToken()).toBeNull();
  });

  it('does not try to refresh for sign-in calls', async () => {
    api.defaults.adapter = (async (config: InternalAxiosRequestConfig) => respond(config, 401, { message: 'Wrong username or password.' })) as AxiosAdapter;
    const refresh = vi.spyOn(axios, 'post');
    await expect(api.post('/auth/login', {})).rejects.toBeTruthy();
    expect(refresh).not.toHaveBeenCalled();
  });

  it('turns errors into messages people can read', () => {
    expect(errorMessage({ response: { status: 409, data: { message: 'A tag named "x" already exists.' } } })).toBe('A tag named "x" already exists.');
    expect(errorMessage({ response: { status: 400, data: { errors: { Name: ['Name is required.'] } } } })).toBe('Name is required.');
    expect(errorMessage({ code: 'ERR_NETWORK' })).toMatch(/Can't reach the server/);
    expect(errorMessage({ response: { status: 429, data: {} } })).toMatch(/Too many/);
    expect(errorMessage({ response: { status: 500, data: {} } }, 'Fallback')).toBe('Fallback');
  });
});
