import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

// In development the Vite server proxies /api to the ASP.NET Core app, so the browser sees
// one origin and the API needs no CORS policy. In containers nginx does the same job.
const apiTarget = process.env.TALLY_API_URL ?? "http://localhost:5080";

export default defineConfig({
    plugins: [react()],
    server: {
        port: 5173,
        proxy: { "/api": apiTarget },
    },
    test: {
        environment: "jsdom",
        globals: true,
        setupFiles: ["./src/test/setup.ts"],
    },
});
