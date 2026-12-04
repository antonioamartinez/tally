import { useState } from "react";
import { SessionProvider, useSession } from "./auth/session";
import { MyClaims } from "./screens/MyClaims";
import { ReviewQueue } from "./screens/ReviewQueue";
import { SignIn } from "./screens/SignIn";

type View = "claims" | "reviews";

export function App({ fetchImpl }: { fetchImpl?: typeof fetch }) {
    return (
        <SessionProvider {...(fetchImpl ? { fetchImpl } : {})}>
            <Shell />
        </SessionProvider>
    );
}

function Shell() {
    const { user, signOut } = useSession();
    const [view, setView] = useState<View>("claims");

    if (!user) {
        return (
            <main>
                <SignIn />
            </main>
        );
    }

    const isApprover = user.role === "Approver";
    const current = isApprover ? view : "claims";

    return (
        <>
            <header>
                <strong>Tally</strong>
                <nav aria-label="Main">
                    <button
                        type="button"
                        className="link"
                        aria-current={current === "claims"}
                        onClick={() => {
                            setView("claims");
                        }}
                    >
                        My claims
                    </button>
                    {isApprover && (
                        <button
                            type="button"
                            className="link"
                            aria-current={current === "reviews"}
                            onClick={() => {
                                setView("reviews");
                            }}
                        >
                            Reviews
                        </button>
                    )}
                </nav>
                <span className="muted">{user.displayName}</span>
                <button type="button" className="secondary" onClick={signOut}>
                    Sign out
                </button>
            </header>
            <main>{current === "reviews" ? <ReviewQueue /> : <MyClaims />}</main>
        </>
    );
}
