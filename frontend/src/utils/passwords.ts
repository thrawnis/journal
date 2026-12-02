export const USERNAME = /^[A-Za-z0-9._-]{3,32}$/;
export const MIN_PASSWORD = 12;

export function passwordProblem(pw: string, confirm: string, userName = ''): string | null {
  if (pw.length < MIN_PASSWORD) return `Use at least ${MIN_PASSWORD} characters. A few random words make a strong, memorable password.`;
  if (userName && pw.toLowerCase().includes(userName.toLowerCase())) return "Don't include your username in your password.";
  if (/^(.)\1+$/.test(pw)) return 'That password is too easy to guess.';
  if (confirm !== pw) return "The passwords don't match.";
  return null;
}
