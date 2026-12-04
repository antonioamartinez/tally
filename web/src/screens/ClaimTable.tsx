import type { ReactNode } from "react";
import type { ClaimResponse } from "../api/types";
import { formatMoney } from "../format";

interface Props {
    claims: ClaimResponse[];
    showSubmitter?: boolean;
    actions?: (claim: ClaimResponse) => ReactNode;
    empty: string;
}

export function ClaimTable({ claims, showSubmitter = false, actions, empty }: Props) {
    if (claims.length === 0) return <p className="muted">{empty}</p>;

    return (
        <table>
            <thead>
                <tr>
                    {showSubmitter && <th>Submitted by</th>}
                    <th>Date</th>
                    <th>Description</th>
                    <th>Category</th>
                    <th className="num">Amount</th>
                    <th>Status</th>
                    {actions && <th aria-label="Actions" />}
                </tr>
            </thead>
            <tbody>
                {claims.map((claim) => (
                    <tr key={claim.id}>
                        {showSubmitter && <td>{claim.submitterName}</td>}
                        <td>{claim.incurredOn}</td>
                        <td>
                            {claim.description}
                            {claim.reviewNote && <div className="muted small">{claim.reviewNote}</div>}
                        </td>
                        <td>{claim.category}</td>
                        <td className="num">{formatMoney(claim.amount, claim.currency)}</td>
                        <td>
                            <span className={`status status-${claim.status.toLowerCase()}`}>
                                {claim.status}
                            </span>
                        </td>
                        {actions && <td className="actions">{actions(claim)}</td>}
                    </tr>
                ))}
            </tbody>
        </table>
    );
}
