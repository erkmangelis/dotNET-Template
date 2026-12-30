import { defineConfig } from 'vite';

// The build goes straight into the API's wwwroot, so one process serves the app and the API from
// one origin: no CORS to set up, cookies work, and the same-origin Content-Security-Policy holds.
// In development, `npm run dev` serves the app on 5173 and passes API calls to `dotnet run` on 5080.

// The API lets a real-time WebSocket in only from its own origin (or an allowed one), and the page here is
// on 5173: the proxy presents the request as coming from the server's own origin. Development only.
const sameOrigin = { changeOrigin: true, headers: { origin: 'http://localhost:5080' } };

export default defineConfig({
  build: {
    outDir: '../src/Acme.Notes.Api/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: {
      '/v1': { target: 'http://localhost:5080', ws: true, ...sameOrigin },
      '/health': 'http://localhost:5080',
    },
  },
});
