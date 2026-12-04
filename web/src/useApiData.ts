import { useCallback, useEffect, useState } from "react";
import { errorMessage } from "./format";

/**
 * Loads data from the API and reloads it on demand. A response that arrives after the
 * component has moved on (unmounted, or a newer reload started) is dropped.
 */
export function useApiData<T>(load: () => Promise<T>) {
    const [data, setData] = useState<T | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [version, setVersion] = useState(0);

    useEffect(() => {
        let current = true;
        load().then(
            (value) => {
                if (!current) return;
                setData(value);
                setError(null);
            },
            (caught: unknown) => {
                if (current) setError(errorMessage(caught));
            },
        );
        return () => {
            current = false;
        };
    }, [load, version]);

    const reload = useCallback(() => {
        setVersion((v) => v + 1);
    }, []);

    return { data, error, reload };
}
