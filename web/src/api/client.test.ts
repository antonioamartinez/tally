import { describe, expect, it, vi } from "vitest";
import { fakeFetch, json, problem } from "../test/fakeApi";
import { ApiError, createApiClient } from "./client";

describe("createApiClient", () => {
    it("sends the bearer token and JSON body", async () => {
        const fetch = fakeFetch({ "POST /api/claims": () => json({ id: "c1" }, 201) });
        const api = createApiClient({ getToken: () => "abc", fetch });

        await api.submitClaim({
            description: "Taxi",
            category: "Travel",
            amount: 12.5,
            currency: "USD",
            incurredOn: "2026-11-18",
        });

        const [, init] = fetch.mock.calls[0] ?? [];
        expect(init?.headers).toMatchObject({
            authorization: "Bearer abc",
            "content-type": "application/json",
        });
        expect(JSON.parse(init?.body as string)).toMatchObject({ category: "Travel", amount: 12.5 });
    });

    it("omits the authorization header when signed out", async () => {
        const fetch = fakeFetch({ "POST /api/auth/token": () => json({ accessToken: "x" }) });
        const api = createApiClient({ getToken: () => null, fetch });

        await api.signIn("a@b.c", "pw");

        const [, init] = fetch.mock.calls[0] ?? [];
        expect(init?.headers).not.toHaveProperty("authorization");
    });

    it("puts paging and filters in the query string", async () => {
        const fetch = fakeFetch({
            "GET /api/claims": () => json({ items: [], page: 2, pageSize: 10, totalCount: 0 }),
        });
        const api = createApiClient({ getToken: () => "abc", fetch });

        await api.listMyClaims({ status: "Approved", page: 2, pageSize: 10 });

        expect(fetch.mock.calls[0]?.[0] as string).toBe("/api/claims?status=Approved&page=2&pageSize=10");
    });

    it("turns problem details into an ApiError with the stable code", async () => {
        const fetch = fakeFetch({
            "POST /api/claims/c1/approve": () =>
                problem(409, "The claim was changed by someone else.", "claim.concurrent_update"),
        });
        const api = createApiClient({ getToken: () => "abc", fetch });

        const error = await api.approveClaim("c1").catch((e: unknown) => e);

        expect(error).toBeInstanceOf(ApiError);
        expect(error).toMatchObject({
            status: 409,
            code: "claim.concurrent_update",
            message: "The claim was changed by someone else.",
        });
    });

    it("keeps field-level validation errors", async () => {
        const fetch = fakeFetch({
            "POST /api/claims": () =>
                problem(400, "One or more validation errors occurred.", undefined, {
                    Amount: ["Too large."],
                }),
        });
        const api = createApiClient({ getToken: () => "abc", fetch });

        const error = await api
            .submitClaim({
                description: "x",
                category: "Other",
                amount: 1e9,
                currency: "USD",
                incurredOn: "2026-11-18",
            })
            .catch((e: unknown) => e);

        expect((error as ApiError).fieldErrors).toEqual({ Amount: ["Too large."] });
    });

    it("refreshes the session on a 401 and sends the request once more", async () => {
        let token = "expired";
        let calls = 0;
        const fetch = fakeFetch({
            "GET /api/auth/me": (init) => {
                calls++;
                const auth = (init.headers as Record<string, string>).authorization;
                return auth === "Bearer fresh" ? json({ id: "u1" }) : new Response(null, { status: 401 });
            },
        });
        const onUnauthorized = vi.fn();
        const refreshSession = vi.fn(() => {
            token = "fresh";
            return Promise.resolve(true);
        });
        const api = createApiClient({ getToken: () => token, onUnauthorized, refreshSession, fetch });

        await expect(api.me()).resolves.toMatchObject({ id: "u1" });
        expect(refreshSession).toHaveBeenCalledOnce();
        expect(calls).toBe(2);
        expect(onUnauthorized).not.toHaveBeenCalled();
    });

    it("signs out when the refresh fails, without trying again", async () => {
        const onUnauthorized = vi.fn();
        const refreshSession = vi.fn(() => Promise.resolve(false));
        const fetch = fakeFetch({ "GET /api/auth/me": () => new Response(null, { status: 401 }) });
        const api = createApiClient({ getToken: () => "expired", onUnauthorized, refreshSession, fetch });

        await expect(api.me()).rejects.toMatchObject({ status: 401 });
        expect(refreshSession).toHaveBeenCalledOnce();
        expect(fetch).toHaveBeenCalledOnce();
        expect(onUnauthorized).toHaveBeenCalledOnce();
    });

    it("reports a 401 so the app can sign out", async () => {
        const onUnauthorized = vi.fn();
        const fetch = fakeFetch({ "GET /api/auth/me": () => new Response(null, { status: 401 }) });
        const api = createApiClient({ getToken: () => "expired", onUnauthorized, fetch });

        await expect(api.me()).rejects.toMatchObject({ status: 401 });
        expect(onUnauthorized).toHaveBeenCalledOnce();
    });
});
