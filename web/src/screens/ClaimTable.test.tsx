import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import type { ClaimResponse } from "../api/types";
import { ClaimTable } from "./ClaimTable";

const claim = {
    id: "c1",
    description: "Taxi",
    category: "Travel",
    amount: 25,
    currency: "USD",
    incurredOn: "2026-12-01",
    status: "Submitted",
    submitterName: "Sam",
} as ClaimResponse;

describe("ClaimTable", () => {
    it("says when only the first page is shown", () => {
        render(<ClaimTable claims={[claim]} empty="None" totalCount={51} />);
        expect(screen.getByText("Showing the first 1 of 51.")).toBeInTheDocument();
    });

    it("says nothing when every claim is shown", () => {
        render(<ClaimTable claims={[claim]} empty="None" totalCount={1} />);
        expect(screen.queryByText(/Showing the first/)).not.toBeInTheDocument();
    });
});
