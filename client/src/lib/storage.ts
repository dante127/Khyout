import type { TokenPair } from './api/types';

const TOKEN_KEY = 'khyout.auth.tokens';

function safeParse(raw: string | null): TokenPair | null {
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw) as Partial<TokenPair>;
    if (typeof parsed?.accessToken === 'string') {
      return {
        accessToken: parsed.accessToken,
        accessTokenExpiresAt: parsed.accessTokenExpiresAt ?? '',
        refreshTokenExpiresAt: parsed.refreshTokenExpiresAt ?? '',
      };
    }
    return null;
  } catch {
    return null;
  }
}

export const tokenStore = {
  get(): TokenPair | null {
    try {
      const raw = window.localStorage.getItem(TOKEN_KEY);
      // Sessions stored before the refresh token moved to a cookie can't be renewed; drop them.
      if (raw?.includes('"refreshToken"')) {
        window.localStorage.removeItem(TOKEN_KEY);
        return null;
      }
      return safeParse(raw);
    } catch {
      return null;
    }
  },

  set(tokens: TokenPair): void {
    try {
      window.localStorage.setItem(TOKEN_KEY, JSON.stringify(tokens));
    } catch {
      /* storage unavailable (private mode, quota) — session stays in memory only */
    }
  },

  clear(): void {
    try {
      window.localStorage.removeItem(TOKEN_KEY);
    } catch {
      /* ignore */
    }
  },

  isAuthenticated(): boolean {
    return this.get() !== null;
  },
};
