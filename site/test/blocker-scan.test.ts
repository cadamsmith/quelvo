// Parity with `quelvo scan`: every case in src/data/blocker-scan/cases must give exactly the findings the real
// analyzers gave (expected.json is generated in the quelvo repo, ADR 0056). Run with `npm test`.
import assert from 'node:assert/strict';
import { readdirSync, readFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { DOMParser } from '@xmldom/xmldom';
import { scan, type Rules, type XmlElement, type XmlParser } from '../src/lib/blocker-scan.ts';

const data = join(import.meta.dirname, '..', 'src', 'data', 'blocker-scan');
const rules = JSON.parse(readFileSync(join(data, 'rules.json'), 'utf8')) as Rules;

const parse: XmlParser = (text) => {
  try {
    const parser = new DOMParser({
      onError: (level, message) => {
        if (level !== 'warning') throw new Error(message);
      },
    });
    return parser.parseFromString(text, 'text/xml').documentElement as unknown as XmlElement | null;
  } catch {
    return null;
  }
};

const read = (dir: string, file: string) => (existsSync(join(dir, file)) ? readFileSync(join(dir, file), 'utf8') : '');

for (const name of readdirSync(join(data, 'cases')).sort()) {
  test(`case ${name} matches quelvo scan`, () => {
    const dir = join(data, 'cases', name);
    const expected = JSON.parse(read(dir, 'expected.json'));
    const result = scan(rules, parse, read(dir, 'packages.config'), read(dir, 'web.config'));
    assert.deepEqual({ findings: result.findings }, expected);
  });
}

test('every web.config trigger in rules.json has a check', () => {
  assert.doesNotThrow(() => scan(rules, parse, '', '<configuration />'));
});

test('a file that is not XML is unreadable, not clean', () => {
  const result = scan(rules, parse, '<packages><package id="Unity.Mvc5"', 'not xml at all');
  assert.equal(result.packagesConfig, 'unreadable');
  assert.equal(result.webConfig, 'unreadable');
  assert.deepEqual(result.findings, []);
});

test('keys, connection strings and app settings never reach a finding', () => {
  const secret = 'value-that-must-not-appear';
  const web = `<configuration>
    <connectionStrings><add name="Main" connectionString="${secret}" /></connectionStrings>
    <appSettings><add key="ApiKey" value="${secret}" /></appSettings>
    <system.web>
    <machineKey validationKey="${secret}" />
    <authentication mode="Forms"><forms name="${secret}" /></authentication>
    <membership defaultProvider="${secret}" />
  </system.web></configuration>`;
  const result = scan(rules, parse, '', web);
  assert.equal(result.findings.length, 3);
  assert.ok(!JSON.stringify(result).includes(secret));
});

test('an empty paste is skipped', () => {
  const result = scan(rules, parse, '  ', '');
  assert.equal(result.packagesConfig, null);
  assert.equal(result.webConfig, null);
});
