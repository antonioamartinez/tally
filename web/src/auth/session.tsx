import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from "react";
import { createApiClient, type ApiClient } from "../api/client";
import type { UserResponse } from "../api/types";

interface Session {
    api: ApiClient;
    user: UserResponse | null;
    signIn: (email: string, password: string) => Promise<void>;
    signOut: () => void;
}

const SessionContext = createContext<Session | null>(null);

/** Where the bearer token lives: a plain closure, never localStorage or sessionStorage. */
function createTokenStore() {
    let token: string | null = null;
    return {
        get: () => token,
        set: (value: string | null) => {
            token = value;
        },
    };
}

/**
 * Holds the bearer token in memory only. A reload signs the user out, which is the price of
 * keeping the token out of browser storage, where any injected script could read it.
 */
export function SessionProvider({ children, fetchImpl }: { children: ReactNode; fetchImpl?: typeof fetch }) {
    const [tokens] = useState(createTokenStore);
    const [user, setUser] = useState<UserResponse | null>(null);

    const signOut = useCallback(() => {
        tokens.set(null);
        setUser(null);
    }, [tokens]);

    const api = useMemo(
        () =>
            createApiClient({
                getToken: tokens.get,
                onUnauthorized: signOut,
                ...(fetchImpl ? { fetch: fetchImpl } : {}),
            }),
        [tokens, fetchImpl, signOut],
    );

    const signIn = useCallback(
        async (email: string, password: string) => {
            const issued = await api.signIn(email, password);
            tokens.set(issued.accessToken);
            try {
                setUser(await api.me());
            } catch (error) {
                tokens.set(null);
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
