import type {
    ClaimResponse,
    ClaimStatus,
    PagedResponse,
    ProblemDetails,
    SubmitClaimRequest,
    TokenResponse,
    UserResponse,
} from "./types";

/**
 * A failed API call. `code` is the API's stable error code (for example
 * `claim.self_review` or `claim.concurrent_update`), so callers branch on it instead of
 * parsing messages.
 */
export class ApiError extends Error {
    readonly status: number;
    readonly code: string | undefined;
    readonly fieldErrors: Record<string, string[]>;

    constructor(status: number, problem: ProblemDetails) {
        super(problem.title ?? problem.detail ?? `Request failed with status ${status}`);
        this.name = "ApiError";
        this.status = status;
        this.code = problem.code;
        this.fieldErrors = problem.errors ?? {};
    }
}

export interface ApiClientOptions {
    /** Prefix for every path. Empty means same origin, which is how both dev and compose run. */
    baseUrl?: string;
    getToken: () => string | null;
    /** Called on a 401 that a refresh couldn't fix, so the app can drop its tokens and show sign-in. */
    onUnauthorized?: () => void;
    /**
     * Called on a 401 for a request that carried a token. Resolves true once a new access token
     * is in place, and the request is then sent once more. Resolves false when the refresh token
     * was refused, which signs the user out. Rejects when the refresh failed for another reason,
     * and the request then fails with that error without signing out.
     */
    refreshSession?: () => Promise<boolean>;
    fetch?: typeof fetch;
}

type Query = Record<string, string | number | undefined>;

export function createApiClient(options: ApiClientOptions) {
    const baseUrl = options.baseUrl ?? "";
    const doFetch = options.fetch ?? globalThis.fetch.bind(globalThis);

    async function request<T>(
        method: string,
        path: string,
        body?: unknown,
        query?: Query,
        canRefresh = true,
    ): Promise<T> {
        const url = new URL(baseUrl + path, "http://placeholder");
        for (const [key, value] of Object.entries(query ?? {})) {
            if (value !== undefined) url.searchParams.set(key, String(value));
        }

        const headers: Record<string, string> = { accept: "application/json" };
        const token = options.getToken();
        if (token) headers.authorization = `Bearer ${token}`;
        if (body !== undefined) headers["content-type"] = "application/json";

        const response = await doFetch(baseUrl === "" ? url.pathname + url.search : url.toString(), {
            method,
            headers,
            body: body === undefined ? null : JSON.stringify(body),
        });

        if (response.status === 401 && token && canRefresh && options.refreshSession) {
            // Another request may already have swapped in a new token while this one was out.
            const renewed = options.getToken() !== token || (await options.refreshSession());
            if (renewed) return request<T>(method, path, body, query, false);
        }

        if (response.status === 401) options.onUnauthorized?.();
        if (!response.ok) throw new ApiError(response.status, await readProblem(response));
        if (response.status === 204) return undefined as T;
        return (await response.json()) as T;
    }

    return {
        signIn: (email: string, password: string) =>
            request<TokenResponse>("POST", "/api/auth/token", { email, password }),
        refresh: (refreshToken: string) =>
            request<TokenResponse>("POST", "/api/auth/refresh", { refreshToken }, undefined, false),
        signOut: (refreshToken: string) =>
            request<undefined>("POST", "/api/auth/sign-out", { refreshToken }, undefined, false),
        me: () => request<UserResponse>("GET", "/api/auth/me"),
        listMyClaims: (params: { status?: ClaimStatus; page?: number; pageSize?: number } = {}) =>
            request<PagedResponse<ClaimResponse>>("GET", "/api/claims", undefined, params),
        submitClaim: (claim: SubmitClaimRequest) => request<ClaimResponse>("POST", "/api/claims", claim),
        withdrawClaim: (id: string) => request<ClaimResponse>("POST", `/api/claims/${id}/withdraw`),
        reviewQueue: (params: { page?: number; pageSize?: number } = {}) =>
            request<PagedResponse<ClaimResponse>>("GET", "/api/reviews", undefined, params),
        approveClaim: (id: string, note?: string) =>
            request<ClaimResponse>("POST", `/api/claims/${id}/approve`, { note: note ?? null }),
        rejectClaim: (id: string, reason: string) =>
            request<ClaimResponse>("POST", `/api/claims/${id}/reject`, { reason }),
    };
}

export type ApiClient = ReturnType<typeof createApiClient>;

async function readProblem(response: Response): Promise<ProblemDetails> {
    const type = response.headers.get("content-type") ?? "";
    if (type.includes("json")) {
        try {
            return (await response.json()) as ProblemDetails;
        } catch {
            // Fall through to a generic problem.
        }
    }
    return { status: response.status, title: response.statusText || `HTTP ${response.status}` };
}
