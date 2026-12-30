import { defineConfig } from 'vite';

// The build goes straight into the server's wwwroot, so one process serves the page and the
// WebSocket from one origin: the browser's Origin check and the same-origin Content-Security-Policy
// hold without exceptions. In development, `npm run dev` serves the page on 5173 and passes the
// WebSocket and health checks to `dotnet run` on 5090.

// The server lets a WebSocket in only from its own origin (or an allowed one), and the page here is
// on 5173: the proxy presents the request as coming from the server's own origin. Development only.
const sameOrigin = { changeOrigin: true, headers: { origin: 'http://localhost:5090' } };

export default defineConfig({
  build: {
    outDir: '../src/MyProject.Server/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: {
      '/ws': { target: 'ws://localhost:5090', ws: true, ...sameOrigin },
      '/health': 'http://localhost:5090',
      '/dev': 'http://localhost:5090',
    },
  },
});
