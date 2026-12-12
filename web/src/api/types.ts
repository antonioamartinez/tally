// Mirrors the records in src/Tally.Web/Application/Contracts.cs. The API serializes enums
// as strings and uses camelCase property names.

export const expenseCategories = [
    "Travel",
    "Lodging",
    "Meals",
    "Software",
    "Equipment",
    "Training",
    "Other",
] as const;
export type ExpenseCategory = (typeof expenseCategories)[number];

export type ClaimStatus = "Submitted" | "Approved" | "Rejected" | "Withdrawn";
export type UserRole = "Employee" | "Approver";

export interface TokenResponse {
    accessToken: string;
    expiresAtUtc: string;
    refreshToken: string;
    refreshTokenExpiresAtUtc: string;
    tokenType: string;
}

export interface UserResponse {
    id: string;
    email: string;
    displayName: string;
    role: UserRole;
}

export interface SubmitClaimRequest {
    description: string;
    category: ExpenseCategory;
    amount: number;
    currency: string;
    /** ISO date, yyyy-mm-dd. */
    incurredOn: string;
}

export interface ClaimResponse {
    id: string;
    description: string;
    category: ExpenseCategory;
    amount: number;
    currency: string;
    incurredOn: string;
    status: ClaimStatus;
    submitterId: string;
    submitterName: string;
    submittedAtUtc: string;
    reviewerId: string | null;
    reviewedAtUtc: string | null;
    reviewNote: string | null;
}

export interface PagedResponse<T> {
    items: T[];
    page: number;
    pageSize: number;
    totalCount: number;
}

/** RFC 9457 problem details as Tally returns them, with its stable error code. */
export interface ProblemDetails {
    type?: string;
    title?: string;
    status?: number;
    detail?: string;
    code?: string;
    traceId?: string;
    errors?: Record<string, string[]>;
}
