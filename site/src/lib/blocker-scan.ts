// The free blocker scan: a port of the package and single-file web.config checks of `quelvo scan`
// (quelvo ADR 0056). The rules are data in src/data/blocker-scan/rules.json; this file only matches them.
// Findings carry package ids and versions, module names and the authentication mode: never keys, connection
// strings or app settings.
// Parity with the real analyzers is checked by test/blocker-scan.test.ts on the cases in src/data/blocker-scan/cases.

export type Severity = 'Info' | 'Low' | 'Medium' | 'High';

export interface PackageRule {
  ruleId: string;
  packageIds: string[];
  versionPrefix: string | null;
  severity: Severity;
  title: string;
  message: string;
}

export interface WebConfigRule {
  ruleId: string;
  trigger: string;
  severity: Severity;
  title: string;
  message: string;
}

export interface Rules {
  packageRules: PackageRule[];
  webConfigRules: WebConfigRule[];
}

export interface Finding {
  ruleId: string;
  severity: Severity;
  title: string;
  message: string;
  location: string | null;
  count: number;
}

/** What one pasted file gave: null when nothing was pasted, 'unreadable' when it isn't well-formed XML. */
export type FileState = null | 'unreadable' | { items: number };

export interface ScanResult {
  findings: Finding[];
  packagesConfig: FileState;
  webConfig: FileState;
}

/** The little of the DOM the matcher needs, so the browser's DOMParser and a Node parser both fit. */
export interface XmlElement {
  readonly nodeType: number;
  readonly localName: string | null;
  readonly tagName: string;
  readonly childNodes: ArrayLike<XmlNodeLike>;
  getAttribute(name: string): string | null;
  getElementsByTagName(name: string): ArrayLike<XmlElement>;
}

interface XmlNodeLike {
  readonly nodeType: number;
}

/** Parses a document and returns its root element, or null when the text is not well-formed. */
export type XmlParser = (text: string) => XmlElement | null;

const severityRank: Record<Severity, number> = { Info: 0, Low: 1, Medium: 2, High: 3 };

const sameText = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

const elements = (list: ArrayLike<XmlElement>) => Array.from(list);

/** Like LINQ's Descendants(): every element below the root, not the root itself. */
const descendants = (root: XmlElement, name = '*') => elements(root.getElementsByTagName(name));

const format = (template: string, count: number, names: string) =>
  template.replaceAll('{count}', String(count)).replaceAll('{names}', names);

export function scan(rules: Rules, parse: XmlParser, packagesConfig: string, webConfig: string): ScanResult {
  const findings: Finding[] = [];
  const result: ScanResult = { findings, packagesConfig: null, webConfig: null };

  if (packagesConfig.trim()) {
    const root = parse(packagesConfig);
    if (root === null) {
      result.packagesConfig = 'unreadable';
    } else {
      const packages = readPackages(root);
      result.packagesConfig = { items: packages.length };
      findings.push(...matchPackages(rules.packageRules, packages));
    }
  }

  if (webConfig.trim()) {
    const root = parse(webConfig);
    if (root === null) {
      result.webConfig = 'unreadable';
    } else {
      const found = matchWebConfig(rules.webConfigRules, root);
      result.webConfig = { items: found.length };
      findings.push(...found);
    }
  }

  // BlockerRanker: worst first, then by rule id (one project, so no project order).
  findings.sort(
    (a, b) =>
      severityRank[b.severity] - severityRank[a.severity] || (a.ruleId < b.ruleId ? -1 : a.ruleId > b.ruleId ? 1 : 0),
  );
  return result;
}

interface Package {
  id: string;
  version: string;
}

function readPackages(root: XmlElement): Package[] {
  const all = root.tagName === 'package' ? [root, ...descendants(root, 'package')] : descendants(root, 'package');
  return all
    .filter((e) => e.getAttribute('id') !== null)
    .map((e) => ({ id: e.getAttribute('id') ?? '', version: e.getAttribute('version') ?? '' }));
}

function matchPackages(rules: PackageRule[], packages: Package[]): Finding[] {
  const findings: Finding[] = [];
  for (const rule of rules) {
    const hit = packages.find(
      (p) =>
        rule.packageIds.some((id) => sameText(id, p.id)) &&
        (rule.versionPrefix === null || p.version.startsWith(rule.versionPrefix)),
    );
    if (hit) {
      findings.push({
        ruleId: rule.ruleId,
        severity: rule.severity,
        title: rule.title,
        message: rule.message,
        location: `${hit.id} ${hit.version}`.trimEnd(),
        count: 1,
      });
    }
  }
  return findings;
}

/** Each trigger is one check of quelvo's WebConfigAnalyzer. Returns null when the rule doesn't fire. */
const triggers: Record<string, (root: XmlElement) => { count: number; names: string } | null> = {
  machineKey: (root) => (descendants(root, 'machineKey').length > 0 ? { count: 1, names: '' } : null),

  httpModules: (root) => {
    const names: string[] = [];
    for (const parent of descendants(root).filter((e) => e.localName === 'httpModules' || e.localName === 'modules')) {
      for (const child of Array.from(parent.childNodes)) {
        if (child.nodeType !== 1 || (child as XmlElement).tagName !== 'add') continue;
        const name = (child as XmlElement).getAttribute('name');
        if (name && !names.some((n) => sameText(n, name))) names.push(name);
      }
    }
    if (names.length === 0) return null;
    const shown = names.slice(0, 6).join(', ') + (names.length > 6 ? ' and more' : '');
    return { count: names.length, names: shown };
  },

  formsAuthentication: (root) =>
    descendants(root, 'authentication').some((e) => sameText(e.getAttribute('mode') ?? '', 'Forms'))
      ? { count: 1, names: '' }
      : null,

  membershipProviders: (root) => {
    const configured = ['membership', 'roleManager', 'profile'].filter((n) => descendants(root, n).length > 0);
    return configured.length > 0 ? { count: 1, names: configured.join(', ') } : null;
  },
};

function matchWebConfig(rules: WebConfigRule[], root: XmlElement): Finding[] {
  const findings: Finding[] = [];
  for (const rule of rules) {
    const check = triggers[rule.trigger];
    if (!check) {
      throw new Error(`No check for web.config trigger "${rule.trigger}" (${rule.ruleId}). Port it from quelvo.`);
    }
    const hit = check(root);
    if (hit) {
      findings.push({
        ruleId: rule.ruleId,
        severity: rule.severity,
        title: rule.title,
        message: format(rule.message, hit.count, hit.names),
        location: null,
        count: hit.count,
      });
    }
  }
  return findings;
}
