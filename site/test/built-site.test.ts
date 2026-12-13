// Checks on the built site in dist/: `npm test` builds it first. Run with `npm test`.
import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';
import { test } from 'node:test';
import { pages } from '../src/pages/sitemap.xml.ts';

const dist = join(import.meta.dirname, '..', 'dist');

function htmlFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return htmlFiles(path);
    return name.endsWith('.html') ? [path] : [];
  });
}

const built = htmlFiles(dist).map((path) => ({
  name: relative(dist, path),
  html: readFileSync(path, 'utf8').replace(/<(script|style)\b[\s\S]*?<\/\1>/g, ''),
}));

test('dist has pages (run `npm run build` first)', () => {
  assert.ok(built.length > 0);
});

// A line break next to a {value} or an inline tag in an .astro file can be dropped from the output, which glues words
// together: "10 of10 requests", "2026:<a>", "</a>,<a>". Write {' '} where the space must stay.
test('no words glued together where a space was dropped', () => {
  const glued = [
    /[,:;]<(?:a|code|strong|em|span)\b/g, // punctuation straight into an inline element
    /<\/(?:a|code|strong|em)>[A-Za-z(]/g, // an inline element straight into the next word
    /\bof\d/g, // "of10"
    /[a-z]:\d/g, // "clean:10"
  ];
  const found = built.flatMap(({ name, html }) =>
    glued.flatMap((re) => [...html.matchAll(re)].map((m) => `${name}: …${html.slice(Math.max(0, m.index - 30), m.index + 30)}…`)),
  );
  assert.deepEqual(found, []);
});

test('the sitemap lists every page at its canonical URL', () => {
  const canonical = built
    .filter(({ name }) => name !== '404.html')
    .map(({ html }) => new URL(html.match(/<link rel="canonical" href="([^"]+)"/)![1]).pathname)
    .sort();
  assert.deepEqual(canonical, [...pages].sort());
});
