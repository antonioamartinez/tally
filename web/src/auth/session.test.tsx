import { act, renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it } from "vitest";
import { employee, fakeFetch, json, tokenResponse } from "../test/fakeApi";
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
});
