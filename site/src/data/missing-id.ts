// The second "compiles but broken" example: a real replay, not an illustration. Approved text lives in the quelvo repo
// (docs/case-studies/missing-required-parameter.md, quelvo ADR 0050); change it there first.
// The app is Marlowe Fleet, invented for Quelvo's tests (quelvo-corpus synthetic/fat-controller-app): no client's code.
// Source: quelvo-corpus CI run 48774100406, job 149949861485 (legacy against Quelvo-migrated, before the fix; the legacy
// side had custom errors off). After the fix: run 48784063327, job 149985191983, 10 of 10 requests with no meaningful
// difference (quelvo ADR 0191, 0192).

export const missingId = {
  request: 'GET /WorkOrders/Get',
  action: 'public JsonResult Get(int id)',
  rows: [
    { field: 'status', legacy: '500', migrated: '200' },
    {
      field: 'body',
      legacy: "The parameters dictionary contains a null entry for parameter 'id' of non-nullable type 'System.Int32'…",
      migrated: '{"success":false,"message":"Work order not found."}',
    },
    { field: 'error report', legacy: 'sent to the platform', migrated: 'none' },
    { field: 'error mail', legacy: 'sent to the systems team', migrated: 'none' },
  ],
  afterFix: { clean: 10, of: 10 },
} as const;
