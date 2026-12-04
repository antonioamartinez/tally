import { useCallback, useRef, useState } from "react";
import { ApiError } from "../api/client";
import { useSession } from "../auth/session";
import { errorMessage } from "../format";
import { useApiData } from "../useApiData";
import { ClaimTable } from "./ClaimTable";

/** Messages for the error codes a reviewer can actually hit; anything else shows the API's title. */
function describe(error: unknown): string {
    if (error instanceof ApiError) {
        switch (error.code) {
            case "claim.concurrent_update":
                return "Someone else acted on this claim at the same moment. The list has been refreshed.";
            case "claim.invalid_transition":
                return "This claim is no longer pending. The list has been refreshed.";
        }
    }
    return errorMessage(error);
}

export function ReviewQueue() {
    const { api } = useSession();
    const loadQueue = useCallback(() => api.reviewQueue({ pageSize: 50 }), [api]);
    const { data, error: loadError, reload } = useApiData(loadQueue);
    const [actionError, setActionError] = useState<string | null>(null);
    const [rejecting, setRejecting] = useState<string | null>(null);
    const [reason, setReason] = useState("");
    // One review action at a time. The ref stops a second click that lands before React re-renders;
    // the state disables the buttons so the reviewer can see the first click was taken.
    const inFlight = useRef(false);
    const [busy, setBusy] = useState(false);

    async function act(action: () => Promise<unknown>) {
        if (inFlight.current) return;
        inFlight.current = true;
        setBusy(true);
        setActionError(null);
        try {
            await action();
            setRejecting(null);
            setReason("");
        } catch (error) {
            setActionError(describe(error));
        } finally {
            inFlight.current = false;
            setBusy(false);
        }
        reload();
    }

    const message = actionError ?? loadError;

    return (
        <section className="card">
            <h2>Waiting for review</h2>
            {message && (
                <p role="alert" className="error">
                    {message}
                </p>
            )}
            {data === null ? (
                <p className="muted">Loading</p>
            ) : (
                <ClaimTable
                    claims={data.items}
                    totalCount={data.totalCount}
                    showSubmitter
                    empty="Nothing waiting for review."
                    actions={(claim) =>
                        rejecting === claim.id ? (
                            <form
                                className="inline"
                                onSubmit={(e) => {
                                    e.preventDefault();
                                    void act(() => api.rejectClaim(claim.id, reason));
                                }}
                            >
                                <input
                                    aria-label="Reason"
                                    placeholder="Reason"
                                    required
                                    maxLength={500}
                                    value={reason}
                                    onChange={(e) => {
                                        setReason(e.target.value);
                                    }}
                                />
                                <button type="submit" className="danger" disabled={busy}>
                                    Reject
                                </button>
                                <button
                                    type="button"
                                    className="secondary"
                                    onClick={() => {
                                        setRejecting(null);
                                    }}
                                >
                                    Cancel
                                </button>
                            </form>
                        ) : (
                            <>
                                <button
                                    type="button"
                                    disabled={busy}
                                    onClick={() => void act(() => api.approveClaim(claim.id))}
                                >
                                    Approve
                                </button>
                                <button
                                    type="button"
                                    className="secondary"
                                    disabled={busy}
                                    onClick={() => {
                                        setRejecting(claim.id);
                                    }}
                                >
                                    Reject
                                </button>
                            </>
                        )
                    }
                />
            )}
        </section>
    );
}
