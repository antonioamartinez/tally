import { useCallback, useState, type SubmitEvent } from "react";
import { ApiError } from "../api/client";
import { expenseCategories, type ExpenseCategory } from "../api/types";
import { useSession } from "../auth/session";
import { errorMessage, todayIso } from "../format";
import { useApiData } from "../useApiData";
import { ClaimTable } from "./ClaimTable";

export function MyClaims() {
    const { api } = useSession();
    const loadClaims = useCallback(() => api.listMyClaims({ pageSize: 50 }), [api]);
    const { data, error: loadError, reload } = useApiData(loadClaims);
    const [actionError, setActionError] = useState<string | null>(null);

    async function withdraw(id: string) {
        setActionError(null);
        try {
            await api.withdrawClaim(id);
        } catch (error) {
            setActionError(errorMessage(error));
        }
        reload();
    }

    const error = actionError ?? loadError;

    return (
        <>
            <SubmitClaimForm onSubmitted={reload} />
            <section className="card">
                <h2>My claims</h2>
                {error && (
                    <p role="alert" className="error">
                        {error}
                    </p>
                )}
                {data === null ? (
                    <p className="muted">Loading</p>
                ) : (
                    <ClaimTable
                        claims={data.items}
                        totalCount={data.totalCount}
                        empty="No claims yet."
                        actions={(claim) =>
                            claim.status === "Submitted" && (
                                <button
                                    type="button"
                                    className="secondary"
                                    onClick={() => void withdraw(claim.id)}
                                >
                                    Withdraw
                                </button>
                            )
                        }
                    />
                )}
            </section>
        </>
    );
}

function SubmitClaimForm({ onSubmitted }: { onSubmitted: () => void }) {
    const { api } = useSession();
    const [description, setDescription] = useState("");
    const [category, setCategory] = useState<ExpenseCategory>("Travel");
    const [amount, setAmount] = useState("");
    const [currency, setCurrency] = useState("USD");
    const [incurredOn, setIncurredOn] = useState(todayIso());
    const [error, setError] = useState<string | null>(null);
    const [fieldErrors, setFieldErrors] = useState<Record<string, string[]>>({});
    const [busy, setBusy] = useState(false);

    async function handleSubmit(event: SubmitEvent<HTMLFormElement>) {
        event.preventDefault();
        setBusy(true);
        setError(null);
        setFieldErrors({});
        try {
            await api.submitClaim({ description, category, amount: Number(amount), currency, incurredOn });
            setDescription("");
            setAmount("");
            onSubmitted();
        } catch (caught) {
            setError(errorMessage(caught));
            if (caught instanceof ApiError) setFieldErrors(caught.fieldErrors);
        } finally {
            setBusy(false);
        }
    }

    return (
        <form className="card" onSubmit={(e) => void handleSubmit(e)}>
            <h2>New claim</h2>
            <div className="grid">
                <label className="wide">
                    Description
                    <input
                        required
                        maxLength={200}
                        value={description}
                        onChange={(e) => {
                            setDescription(e.target.value);
                        }}
                    />
                </label>
                <label>
                    Category
                    <select
                        value={category}
                        onChange={(e) => {
                            setCategory(e.target.value as ExpenseCategory);
                        }}
                    >
                        {expenseCategories.map((c) => (
                            <option key={c}>{c}</option>
                        ))}
                    </select>
                </label>
                <label>
                    Amount
                    <input
                        required
                        type="number"
                        inputMode="decimal"
                        min="0.01"
                        step="0.01"
                        value={amount}
                        onChange={(e) => {
                            setAmount(e.target.value);
                        }}
                    />
                </label>
                <label>
                    Currency
                    <input
                        required
                        minLength={3}
                        maxLength={3}
                        value={currency}
                        onChange={(e) => {
                            setCurrency(e.target.value.toUpperCase());
                        }}
                    />
                </label>
                <label>
                    Date
                    <input
                        required
                        type="date"
                        value={incurredOn}
                        onChange={(e) => {
                            setIncurredOn(e.target.value);
                        }}
                    />
                </label>
            </div>
            {error && (
                <div role="alert" className="error">
                    <p>{error}</p>
                    {Object.entries(fieldErrors).map(([field, messages]) => (
                        <p key={field} className="small">
                            {messages.join(" ")}
                        </p>
                    ))}
                </div>
            )}
            <button type="submit" disabled={busy}>
                {busy ? "Submitting" : "Submit claim"}
            </button>
        </form>
    );
}
