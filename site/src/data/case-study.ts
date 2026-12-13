// The eShopModernizing (MVC) case study. Every number here comes from a real run. Do not edit them by hand.
// Source: the approved write-up in the quelvo repo, docs/case-studies/eshop-mvc.md (quelvo ADR 0050), which lists
// a source for each number: the migration log in quelvo-corpus, its CI runs, and the confidence report whose
// replay numbers are in report.ts. The evidence repos are private, so the page cites runs and commits as plain text.

export const caseStudy = {
  slug: 'eshop-mvc',
  path: '/case-studies/eshop-mvc/',
  title: 'eShopModernizing (MVC) to ASP.NET Core on .NET 10',
  upstreamCommit: '63bc9ec',
  smokeChecks: 22,
  legacyPackageReferences: 48,
  migratedPackageReferences: 8,
  logEntries: 27,
  logCodemodCandidates: 12,
  logRecipe: 14,
  logOneOff: 1,
  newRecipes: 5,
  updatedRecipes: 11,
  rankedCodemods: 10,
  scanRules: 4,
  migrateCodemods: 12,
  migrateFilesChanged: 30,
  // Changes that compiled and passed every smoke check, found by comparing responses with legacy.
  foundByComparing: [
    {
      what: "/api/files returns a BinaryFormatter payload. .NET 10's ToList() sizes a list exactly, where .NET Framework grew it one item at a time, so the list's private fields were serialized differently: 719 bytes against legacy's 721, with the same data.",
      how: 'Byte comparison in CI',
    },
    {
      what: "A 400 or 404 from a controller was a blank page. IIS had filled empty error responses with its own page; Kestrel doesn't.",
      how: 'quelvo replay',
    },
    {
      what: 'Web API responses lost Cache-Control: no-cache and Pragma: no-cache, so a proxy or browser could reuse an answer legacy always fetched again.',
      how: 'quelvo replay',
    },
    {
      what: 'Every form page after the first lost X-Frame-Options: SAMEORIGIN, so it could be framed by another site (clickjacking). MVC 5 sent it with every anti-forgery token; ASP.NET Core sends it only with a new anti-forgery cookie.',
      how: 'quelvo replay',
    },
    {
      what: 'Integer fields (Stock, Restock, Max stock) lost their client-side number check. MVC 5 adds it for every numeric type, ASP.NET Core only for float, double and decimal.',
      how: 'quelvo replay',
    },
  ],
  sources: [
    { claim: 'App, licence, upstream commit', source: 'eShopModernizing upstream, commit 63bc9ec; MIT licence' },
    {
      claim: 'Before/after table, the seven changes, 27 log entries and their tags',
      source: 'The migration log (Result table; entries 13, 14 and 22 to 27; Counts)',
    },
    { claim: '22 of 22 smoke checks on the first CI run against LocalDB', source: 'Migration log; CI run 45608504248' },
    { claim: '721 bytes on both sides after the fix', source: 'Migration log, entry 23; CI run 45612848408' },
    {
      claim: 'Replay numbers, accepted differences, what isn’t covered',
      source: 'Confidence report from CI run 45995703490 (corpus ce8e439, quelvo 3b105d1)',
    },
    {
      claim: '5 new and 11 updated recipes; 10 codemods and 4 scan rules; 12 codemods, 30 files changed',
      source: 'Quelvo’s issue tracker, 2026-11-25 to 2026-11-28',
    },
  ],
} as const;
