import { vi } from "vitest";

type Handler = (init: RequestInit, url: URL) => Response | Promise<Response>;

export function json(body: unknown, status = 200): Response {
    return new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json" } });
}

export function problem(
    status: number,
    title: string,
    code?: string,
    errors?: Record<string, string[]>,
): Response {
    return new Response(JSON.stringify({ status, title, code, errors }), {
        status,
        headers: { "content-type": "application/problem+json" },
    });
}

/** A fetch stand-in keyed by "METHOD /path". Unmatched requests fail the test loudly. */
export function fakeFetch(routes: Record<string, Handler>) {
    return vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
        const href = typeof input === "string" ? input : input instanceof URL ? input.href : input.url;
        const url = new URL(href, "http://test");
        const key = `${init.method ?? "GET"} ${url.pathname}`;
        const handler = routes[key];
        if (!handler) throw new Error(`Unexpected request: ${key}`);
        return handler(init, url);
    });
}

export const employee = {
    id: "u1",
    email: "employee@tally.local",
    displayName: "Erin Employee",
    role: "Employee",
};
export const approver = {
    id: "u2",
    email: "approver@tally.local",
    displayName: "Avery Approver",
    role: "Approver",
};

export function claim(overrides: Record<string, unknown> = {}) {
    return {
        id: "c1",
        description: "Taxi to the airport",
        category: "Travel",
        amount: 38.5,
        currency: "USD",
        incurredOn: "2026-11-18",
        status: "Submitted",
        submitterId: "u1",
        submitterName: "Erin Employee",
        submittedAtUtc: "2026-11-18T10:00:00Z",
        reviewerId: null,
        reviewedAtUtc: null,
        reviewNote: null,
        ...overrides,
    };
}

export const tokenResponse = {
    accessToken: "t0ken",
    expiresAtUtc: "2030-01-01T00:00:00Z",
    refreshToken: "r3fresh",
    refreshTokenExpiresAtUtc: "2030-01-08T00:00:00Z",
    tokenType: "Bearer",
};
