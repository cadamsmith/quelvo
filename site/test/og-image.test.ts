// public/og.png, the link preview, shows real replay numbers. It is rendered by `npm run og` (scripts/og-image.ts),
// which records what it drew in scripts/og-image.json. This fails when report.ts has moved on since.
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { shown } from '../scripts/og-image.ts';

const root = join(import.meta.dirname, '..');

test('the link preview shows the numbers in report.ts (run `npm run og` if not)', () => {
  assert.ok(existsSync(join(root, 'public', 'og.png')));
  const drawn = JSON.parse(readFileSync(join(root, 'scripts', 'og-image.json'), 'utf8'));
  assert.deepEqual(drawn, shown);
});
