/** A single sign-on account nobody has connected to a journal account yet (from the /sso page). */
export interface ConnectSso { provider: string; account: string | null }

/** What the sign-in pages (login, register, setup) hand on to each other in the location's state. */
export interface SignInState { from?: string; notice?: string; connect?: ConnectSso }

/** "Authelia account (alice)" */
export const ssoAccount = (c: ConnectSso) => `${c.provider} account${c.account ? ` (${c.account})` : ''}`;

/** Where to go once signed in: to ask about connecting the single sign-on account they came with, or on to the page they wanted. */
export function afterSignIn(state: SignInState | null | undefined): { to: string; state?: SignInState } {
  const from = state?.from ?? '/';
  return state?.connect ? { to: '/sso/connect', state: { from, connect: state.connect } } : { to: from };
}
