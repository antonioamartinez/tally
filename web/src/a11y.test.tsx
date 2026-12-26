import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import axe from "axe-core";
import { describe, expect, it } from "vitest";
import { App } from "./App";
import { approver, claim, employee, fakeFetch, json, tokenResponse } from "./test/fakeApi";

// jsdom does no layout, so axe can't judge colour contrast here; that rule reports as incomplete,
// not as a violation. Everything else (labels, names, roles, table structure) is checked.
async function expectNoViolations(container: HTMLElement) {
    const results = await axe.run(container);
    expect(results.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.html).join(" | ")}`)).toEqual([]);
}

async function signIn(email: string) {
    const user = userEvent.setup();
    await user.type(screen.getByLabelText("Email"), email);
    await user.type(screen.getByLabelText("Password"), "tally-demo-password");
    await user.click(screen.getByRole("button", { name: "Sign in" }));
    return user;
}

describe("accessibility", () => {
    it("has no axe violations on the sign-in screen", async () => {
        const { container } = render(<App fetchImpl={fakeFetch({})} />);

        await expectNoViolations(container);
    });

    it("has no axe violations on an employee's claims", async () => {
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(employee),
            "GET /api/claims": () => json({ items: [claim()], page: 1, pageSize: 50, totalCount: 1 }),
        });
        const { container } = render(<App fetchImpl={fetch} />);

        await signIn("employee@tally.local");
        await screen.findByText("Taxi to the airport");

        await expectNoViolations(container);
    });

    it("has no axe violations on the review queue with the reject form open", async () => {
        const fetch = fakeFetch({
            "POST /api/auth/token": () => json(tokenResponse),
            "GET /api/auth/me": () => json(approver),
            "GET /api/claims": () => json({ items: [], page: 1, pageSize: 50, totalCount: 0 }),
            "GET /api/reviews": () => json({ items: [claim()], page: 1, pageSize: 50, totalCount: 1 }),
        });
        const { container } = render(<App fetchImpl={fetch} />);

        const user = await signIn("approver@tally.local");
        await user.click(await screen.findByRole("button", { name: "Reviews" }));
        await user.click(await screen.findByRole("button", { name: "Reject" }));
        await screen.findByLabelText("Reason");

        await expectNoViolations(container);
    });
});
