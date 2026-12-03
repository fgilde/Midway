import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig({
  plugins: [react()],
  // Relative asset URLs: the control app serves the build from its wwwroot at "/", and the same
  // build keeps working behind a path prefix.
  base: "./",
  server: { proxy: { "/api": "http://localhost:4180" } },
});
