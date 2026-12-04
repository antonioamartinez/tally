import { useState, type SubmitEvent } from "react";
import { ApiError } from "../api/client";
import { useSession } from "../auth/session";
import { errorMessage } from "../format";

export function SignIn() {
    const { signIn } = useSession();
    const [email, setEmail] = useState("");
    const [password, setPassword] = useState("");
    const [error, setError] = useState<string | null>(null);
    const [busy, setBusy] = useState(false);

    async function handleSubmit(event: SubmitEvent<HTMLFormElement>) {
        event.preventDefault();
        setBusy(true);
        setError(null);
        try {
            await signIn(email, password);
        } catch (caught) {
            setError(
                caught instanceof ApiError && caught.status === 429
                    ? "Too many sign-in attempts. Wait a minute and try again."
                    : errorMessage(caught),
            );
        } finally {
            setBusy(false);
        }
    }

    return (
        <form className="card narrow" onSubmit={(e) => void handleSubmit(e)}>
            <h1>Sign in</h1>
            <label>
                Email
                <input
                    type="email"
                    autoComplete="username"
                    required
                    value={email}
                    onChange={(e) => {
                        setEmail(e.target.value);
                    }}
                />
            </label>
            <label>
                Password
                <input
                    type="password"
                    autoComplete="current-password"
                    required
                    value={password}
                    onChange={(e) => {
                        setPassword(e.target.value);
                    }}
                />
            </label>
            {error && (
                <p role="alert" className="error">
                    {error}
                </p>
            )}
            <button type="submit" disabled={busy}>
                {busy ? "Signing in" : "Sign in"}
            </button>
        </form>
    );
}
