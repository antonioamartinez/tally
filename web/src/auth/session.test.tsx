import { act, renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it } from "vitest";
import { employee, fakeFetch, json, problem, tokenResponse } from "../test/fakeApi";
import { SessionProvider, useSession } from "./session";

describe("SessionProvider", () => {
    it("shares one refresh between requests that fail together and keeps the user signed in", async () => {
        const refreshed: string[] = [];
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(employee),
            "POST /api/auth/refresh": (init) => {
                refreshed.push((JSON.parse(init.body as string) as { refreshToken: string }).refreshToken);
                return json({ ...tokenResponse, accessToken: "n3w", refreshToken: "r0tated" });
            },
            "GET /api/claims": (init) =>
                (init.headers as Record<string, string>).authorization === "Bearer n3w"
                    ? json({ items: [], page: 1, pageSize: 20, totalCount: 0 })
                    : new Response(null, { status: 401 }),
        });
        const wrapper = ({ children }: { children: ReactNode }) => (
            <SessionProvider fetchImpl={fetch}>{children}</SessionProvider>
        );
        const { result } = renderHook(() => useSession(), { wrapper });

        await act(() => result.current.signIn("employee@tally.local", "tally-demo-password"));
        await act(() => Promise.all([result.current.api.listMyClaims(), result.current.api.listMyClaims()]));

        expect(refreshed).toEqual([tokenResponse.refreshToken]);
        expect(result.current.user).toEqual(employee);
    });

    it("keeps the session when the refresh is rate limited, and ends it when the refresh is refused", async () => {
        const refreshed: string[] = [];
        let refreshStatus = 429;
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(employee),
            "POST /api/auth/refresh": (init) => {
                refreshed.push((JSON.parse(init.body as string) as { refreshToken: string }).refreshToken);
                return refreshStatus === 429
                    ? problem(429, "Too many requests")
                    : problem(401, "Unauthorized", "auth.refresh_token_invalid");
            },
            "GET /api/claims": () => new Response(null, { status: 401 }),
        });
        const wrapper = ({ children }: { children: ReactNode }) => (
            <SessionProvider fetchImpl={fetch}>{children}</SessionProvider>
        );
        const { result } = renderHook(() => useSession(), { wrapper });
        await act(() => result.current.signIn("employee@tally.local", "tally-demo-password"));

        await act(() => expect(result.current.api.listMyClaims()).rejects.toMatchObject({ status: 429 }));
        expect(result.current.user).toEqual(employee);

        refreshStatus = 401;
        await act(() => expect(result.current.api.listMyClaims()).rejects.toMatchObject({ status: 401 }));
        // The second refresh still had the refresh token, so the 429 didn't drop it.
        expect(refreshed).toEqual([tokenResponse.refreshToken, tokenResponse.refreshToken]);
        expect(result.current.user).toBeNull();
    });

    it("revokes the refresh token on the server when the user signs out", async () => {
        const signedOut: { refreshToken: string; authorization: string | undefined }[] = [];
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(employee),
            "POST /api/auth/sign-out": (init) => {
                signedOut.push({
                    refreshToken: (JSON.parse(init.body as string) as { refreshToken: string }).refreshToken,
                    authorization: (init.headers as Record<string, string>).authorization,
                });
                return new Response(null, { status: 204 });
            },
        });
        const wrapper = ({ children }: { children: ReactNode }) => (
            <SessionProvider fetchImpl={fetch}>{children}</SessionProvider>
        );
        const { result } = renderHook(() => useSession(), { wrapper });
        await act(() => result.current.signIn("employee@tally.local", "tally-demo-password"));

        await act(async () => {
            result.current.signOut();
            await new Promise((resolve) => setTimeout(resolve, 0));
        });

        expect(result.current.user).toBeNull();
        expect(signedOut).toEqual([{ refreshToken: tokenResponse.refreshToken, authorization: undefined }]);
    });

    it("signs out locally even when the sign-out request fails", async () => {
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(employee),
            "POST /api/auth/sign-out": () => Promise.reject(new TypeError("Failed to fetch")),
        });
        const wrapper = ({ children }: { children: ReactNode }) => (
            <SessionProvider fetchImpl={fetch}>{children}</SessionProvider>
        );
        const { result } = renderHook(() => useSession(), { wrapper });
        await act(() => result.current.signIn("employee@tally.local", "tally-demo-password"));

        // Let the failed request settle, so an unhandled rejection would fail the test.
        await act(async () => {
            result.current.signOut();
            await new Promise((resolve) => setTimeout(resolve, 0));
        });

        expect(result.current.user).toBeNull();
        expect(fetch).toHaveBeenCalledWith("/api/auth/sign-out", expect.anything());
    });
});
