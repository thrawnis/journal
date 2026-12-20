import { ssoApi, type SsoFinish } from '../api/auth';

// The finish call is one-time (the server forgets the sign-in once asked), so
// every effect run for the same visit to this page (React's StrictMode, a
// remount, a re-run) shares the first call.
let pending: { visit: string; result: Promise<SsoFinish> } | null = null;
export const finishOnce = (visit: string) => {
  if (pending?.visit !== visit) pending = { visit, result: ssoApi.finish() };
  return pending.result;
};
/** For tests, whose routers all start with the same location key. */
export const forgetSsoFinish = () => { pending = null; };
