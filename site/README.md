# 🔁 quelvo

The public site for Quelvo: legacy ASP.NET MVC 5 and Web Forms apps migrated to ASP.NET Core on .NET 10, with a
replay that shows the new app behaves like the old one.

This is **v0.1** (`src/data/site.ts`). The product's status is the "coming soon" line in the hero
(`src/components/Hero.astro`): keep it in step with what Quelvo can actually do, and change it when Web Forms replay ships.

## Develop

Needs Node 22.23.4 or later (`.nvmrc`).

```sh
npm ci
npm run dev       # local dev server
npm run check     # astro check (types and templates)
npm run build     # static output in dist/
npm test          # builds, then: blocker scan parity with quelvo scan, no words glued together, sitemap, link preview
npm run og        # re-render public/og.png (the link preview) after src/data/report.ts changes; needs Google Chrome
```

## Free blocker scan

`src/components/Scanner.astro` runs entirely in the browser: pasted text is never sent anywhere, and nothing on the
page records it. Results show package ids and versions, module names and the authentication mode; never keys,
connection strings or app settings (`src/lib/blocker-scan.ts`, tested in `test/`). Its rules and test cases are a copy of `docs/blocker-scan/` (`src/data/blocker-scan/`); CI checks they match.

## Rules for content

- **Every number comes from a real run.** Today that is the eShopModernizing (MVC) replay; its numbers live in
  `src/data/report.ts` with their source. The case study's live in `src/data/case-study.ts`; its text is approved
  in the quelvo repo first (`docs/case-studies/`, quelvo ADR 0050). No invented stats, logos, testimonials or benchmarks. A placeholder is
  marked as a placeholder.
- No customer code, no secrets. Nothing in this repo is confidential.

## Deploy

Cloudflare Workers (static assets only, no Worker script), connected to this repo with Workers Builds, root directory `site`. Build command
`npm run build`, deploy command `npx wrangler deploy`; `wrangler.jsonc` points it at `dist/`. Node comes from `.nvmrc`. Live at <https://quelvo.dev>.
Build watch paths include only `site/*`, so a merge to `main` that does not touch the site does not redeploy it; the build
reads nothing outside `site/`, and the `/evals` numbers load at run time (ADR 0223). This setting lives in the Cloudflare
dashboard, not in this repo.

## Licence

Code: [MIT](../LICENSE). Content (copy, report text): © Quelvo, all rights reserved. See
[CONTENT-LICENSE.md](CONTENT-LICENSE.md).
