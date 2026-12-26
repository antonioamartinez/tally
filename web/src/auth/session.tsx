import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from "react";
import { ApiError, createApiClient, type ApiClient } from "../api/client";
import type { UserResponse } from "../api/types";

interface Session {
    api: ApiClient;
    user: UserResponse | null;
    signIn: (email: string, password: string) => Promise<void>;
    signOut: () => void;
}

const SessionContext = createContext<Session | null>(null);

/** Where the tokens live: a plain closure, never localStorage or sessionStorage. */
function createTokenStore() {
    let access: string | null = null;
    let refresh: string | null = null;
    return {
        get: () => access,
        getRefresh: () => refresh,
        set: (accessToken: string | null, refreshToken: string | null) => {
            access = accessToken;
            refresh = refreshToken;
        },
    };
}

/**
 * Holds the bearer token and refresh token in memory only. A reload signs the user out, which
 * is the price of keeping the tokens out of browser storage, where any injected script could
 * read them. While the page stays open, an expired access token is swapped for a new one with
 * the refresh token.
 */
export function SessionProvider({ children, fetchImpl }: { children: ReactNode; fetchImpl?: typeof fetch }) {
    const [tokens] = useState(createTokenStore);
    const [user, setUser] = useState<UserResponse | null>(null);

    const clearSession = useCallback(() => {
        tokens.set(null, null);
        setUser(null);
    }, [tokens]);

    const api = useMemo(() => {
        // Refresh tokens work once, so requests that fail together share one refresh.
        let refreshing: Promise<boolean> | null = null;
        const client = createApiClient({
            getToken: tokens.get,
            onUnauthorized: clearSession,
            refreshSession: () => {
                const refreshToken = tokens.getRefresh();
                if (!refreshToken) return Promise.resolve(false);
                refreshing ??= client
                    .refresh(refreshToken)
                    .then(
                        (issued) => {
                            tokens.set(issued.accessToken, issued.refreshToken);
                            return true;
                        },
                        (error: unknown) => {
                            // Only a 401 means the refresh token is no good. A rate limit, a server
                            // error or a dropped connection fails the request but keeps the tokens.
                            if (error instanceof ApiError && error.status === 401) return false;
                            throw error;
                        },
                    )
                    .finally(() => {
                        refreshing = null;
                    });
                return refreshing;
            },
            ...(fetchImpl ? { fetch: fetchImpl } : {}),
        });
        return client;
    }, [tokens, fetchImpl, clearSession]);

    // The tokens are dropped first, so the page signs out at once even if the server can't be
    // reached. The server then revokes every token from this sign-in, so a copy of the refresh
    // token stops working too.
    const signOut = useCallback(() => {
        const refreshToken = tokens.getRefresh();
        clearSession();
        if (refreshToken) void api.signOut(refreshToken).catch(() => undefined);
    }, [api, tokens, clearSession]);

    const signIn = useCallback(
        async (email: string, password: string) => {
            const issued = await api.signIn(email, password);
            tokens.set(issued.accessToken, issued.refreshToken);
            try {
                setUser(await api.me());
            } catch (error) {
                tokens.set(null, null);
                throw error;
            }
        },
        [api, tokens],
    );

    const value = useMemo(() => ({ api, user, signIn, signOut }), [api, user, signIn, signOut]);
    return <SessionContext value={value}>{children}</SessionContext>;
}

export function useSession(): Session {
    const session = useContext(SessionContext);
    if (!session) throw new Error("useSession must be used inside SessionProvider");
    return session;
}
