# Custodia web app

A small React app for people without the desktop app: sign in, search, view and edit assets with their photos, and run reports. The API serves it from its own address, so there is nothing extra to deploy.

```sh
npm ci
npm run dev     # uses the demo server on localhost:8080
npm run check && npm test
npm run build   # deploy/Dockerfile does this and copies the result into the API image
```

- The sign-in lasts for one browser tab and ends when the tab closes.
- The server sends a content security policy that allows only this app's own files.
- Printed QR labels open `/a/{id}` when `PublicUrl` is set. Custodia must be at the root of its host name.
