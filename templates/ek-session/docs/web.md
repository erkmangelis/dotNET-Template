# The web app

`web/` holds the browser client (Vite and TypeScript, no framework) that the server serves from its
own origin, in every environment. It speaks the whole protocol: `hello`, resume after a drop, rooms,
inputs, chat. Make it your game's page, or keep it as a starting point next to native clients.

## Working on it

```bash
dotnet run --project src/MyProject.Server   # the server on http://localhost:5090
cd web && npm install && npm run dev        # the page on http://localhost:5173, with hot reload
```

The dev server passes `/ws`, `/health` and `/dev` to the server, and presents the WebSocket as coming
from the server's own origin so its Origin check lets it in. The page connects to `/ws` on whatever
origin it was loaded from, in development and once deployed.

`npm run build` type-checks and writes the page into `src/MyProject.Server/wwwroot`, which git
ignores. The Dockerfile does the same in a Node stage, so the image holds the built page and no Node
at run time. CI builds it and runs `npm audit` on what ships.

## How the server serves it

- Files in `wwwroot` are served as they are. Vite names what it builds under `/assets/` after a hash
  of the contents, so those are cached for a year; `index.html` is checked again on every load, so a
  new release shows up at once.
- Every other `GET` that is not the server's gets `index.html`, so a link such as `/play/abc` opens
  the page and the page reads the room from the path (`MapWebAppFallback` in
  `Infrastructure/WebApp.cs`).
- The server's own paths never get the page: `/ws`, `/health`, `/presence`, `/dev` and `/metrics`
  answer 404 when nothing matches. Add a prefix to `WebApp` when you map routes of your own.
- A file that is not there answers 404, not the page: anything under `/assets/`, or a path whose
  last segment has an extension (`/logo.png`). A tab left open during a deploy asks for the old
  build's hashed files; a 404 lets it fail plainly instead of running HTML as a script. Keep dots out
  of the app's own routes (`/people/42`, not `/people/ann.lee`), or they answer 404 too.
- Without a built page (`wwwroot` empty), other paths answer 404.

## Content-Security-Policy

The page gets a policy that allows only its own origin: scripts, styles, fonts, pictures and
connections (`connect-src 'self'`, which covers the WebSocket). Inline scripts and styles are
refused, which Vite's build never needs. Loosen one directive at a time in
`Infrastructure/SecurityHeaders.cs` when the page needs it, for example pictures from a CDN.

## Growing it

Use any framework Vite supports, or a canvas or WebGL engine that builds with Vite: add its plugin to
`web/vite.config.ts` and keep `build.outDir` pointing at the server's `wwwroot`. Dependabot keeps the
npm packages up to date along with the .NET ones.

To host the page elsewhere (a CDN, its own domain), build it there instead, add its origin to
`Server:AllowedOrigins`, and remove the `web` stage from the Dockerfile.
