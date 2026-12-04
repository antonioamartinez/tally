import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { App } from "./App";
import { approver, claim, employee, fakeFetch, json, problem, tokenResponse } from "./test/fakeApi";

async function signIn(email: string) {
    const user = userEvent.setup();
    await user.type(screen.getByLabelText("Email"), email);
    await user.type(screen.getByLabelText("Password"), "tally-demo-password");
    await user.click(screen.getByRole("button", { name: "Sign in" }));
    return user;
}

describe("App", () => {
    it("shows the API's message when sign-in fails", async () => {
        const fetch = fakeFetch({
            "POST /api/auth/token": () =>
                problem(401, "Email or password is incorrect.", "auth.invalid_credentials"),
        });
        render(<App fetchImpl={fetch} />);

        await signIn("employee@tally.local");

        expect(await screen.findByRole("alert")).toHaveTextContent("Email or password is incorrect.");
    });

    it("lets an employee submit a claim and see it listed", async () => {
        const claims: ReturnType<typeof claim>[] = [];
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(employee),
            "GET /api/claims": () =>
                json({ items: claims, page: 1, pageSize: 50, totalCount: claims.length }),
            "POST /api/claims": (init) => {
                const body = JSON.parse(init.body as string) as { description: string; amount: number };
                claims.push(claim({ description: body.description, amount: body.amount }));
                return json(claims[0], 201);
            },
        });
        render(<App fetchImpl={fetch} />);

        const user = await signIn("employee@tally.local");
        expect(await screen.findByText("No claims yet.")).toBeInTheDocument();
        expect(screen.queryByRole("button", { name: "Reviews" })).not.toBeInTheDocument();

        await user.type(screen.getByLabelText("Description"), "Hotel in Denver");
        await user.type(screen.getByLabelText("Amount"), "212.40");
        await user.click(screen.getByRole("button", { name: "Submit claim" }));

        const row = (await screen.findByText("Hotel in Denver")).closest("tr");
        expect(row).not.toBeNull();
        expect(within(row as HTMLElement).getByText("Submitted")).toBeInTheDocument();
        expect(within(row as HTMLElement).getByRole("button", { name: "Withdraw" })).toBeInTheDocument();
    });

    it("tells an approver when someone else acted on the claim first", async () => {
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(approver),
            "GET /api/claims": () => json({ items: [], page: 1, pageSize: 50, totalCount: 0 }),
            "GET /api/reviews": () => json({ items: [claim()], page: 1, pageSize: 50, totalCount: 1 }),
            "POST /api/claims/c1/approve": () => problem(409, "Conflict", "claim.concurrent_update"),
        });
        render(<App fetchImpl={fetch} />);

        const user = await signIn("approver@tally.local");
        await user.click(await screen.findByRole("button", { name: "Reviews" }));
        await user.click(await screen.findByRole("button", { name: "Approve" }));

        expect(await screen.findByRole("alert")).toHaveTextContent(
            "Someone else acted on this claim at the same moment.",
        );
    });

    it("sends one approval however many times the button is clicked", async () => {
        let approvals = 0;
        let finish: (response: Response) => void = () => undefined;
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(approver),
            "GET /api/claims": () => json({ items: [], page: 1, pageSize: 50, totalCount: 0 }),
            "GET /api/reviews": () =>
                json({
                    items: approvals ? [] : [claim()],
                    page: 1,
                    pageSize: 50,
                    totalCount: approvals ? 0 : 1,
                }),
            "POST /api/claims/c1/approve": () => {
                approvals++;
                return new Promise<Response>((resolve) => {
                    finish = resolve;
                });
            },
        });
        render(<App fetchImpl={fetch} />);

        const user = await signIn("approver@tally.local");
        await user.click(await screen.findByRole("button", { name: "Reviews" }));
        const approve = await screen.findByRole("button", { name: "Approve" });
        await user.click(approve);

        expect(approve).toBeDisabled();
        expect(screen.getByRole("button", { name: "Reject" })).toBeDisabled();
        await user.click(approve);
        expect(approvals).toBe(1);

        finish(json(claim({ status: "Approved" })));
        expect(await screen.findByText("Nothing waiting for review.")).toBeInTheDocument();
        expect(approvals).toBe(1);
    });

    it("requires a reason before rejecting", async () => {
        const reasons: string[] = [];
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(approver),
            "GET /api/claims": () => json({ items: [], page: 1, pageSize: 50, totalCount: 0 }),
            "GET /api/reviews": () =>
                json({ items: reasons.length ? [] : [claim()], page: 1, pageSize: 50, totalCount: 0 }),
            "POST /api/claims/c1/reject": (init) => {
                reasons.push((JSON.parse(init.body as string) as { reason: string }).reason);
                return json(claim({ status: "Rejected" }));
            },
        });
        render(<App fetchImpl={fetch} />);

        const user = await signIn("approver@tally.local");
        await user.click(await screen.findByRole("button", { name: "Reviews" }));
        await user.click(await screen.findByRole("button", { name: "Reject" }));
        await user.click(screen.getByRole("button", { name: "Reject" }));
        expect(reasons).toEqual([]);

        await user.type(screen.getByLabelText("Reason"), "No receipt attached");
        await user.click(screen.getByRole("button", { name: "Reject" }));

        expect(await screen.findByText("Nothing waiting for review.")).toBeInTheDocument();
        expect(reasons).toEqual(["No receipt attached"]);
    });
});
