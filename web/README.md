# GameLens web

Angular app that shows the published GameLens reports. It reads static JSON from `public/data/`
(written by `GameLens.Publisher`), validated at runtime against contract v1 (`src/app/data/contract.ts`).

```bash
nvm use            # Node version from .nvmrc
npm ci
npx ng serve       # http://localhost:4200
npx ng test --watch=false
npx ng build
```

Refresh the data from the repository root:

```bash
dotnet run --project src/GameLens.Publisher -- --data data --out web/public/data
```
