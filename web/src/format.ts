export function formatMoney(amount: number, currency: string): string {
    try {
        return new Intl.NumberFormat(undefined, { style: "currency", currency }).format(amount);
    } catch {
        return `${amount.toFixed(2)} ${currency}`;
    }
}

/** Today's date in the user's own time zone as yyyy-mm-dd, for date inputs. */
export function todayIso(now: Date = new Date()): string {
    const offset = now.getTimezoneOffset() * 60_000;
    return new Date(now.getTime() - offset).toISOString().slice(0, 10);
}

export function errorMessage(error: unknown): string {
    return error instanceof Error ? error.message : "Something went wrong.";
}
