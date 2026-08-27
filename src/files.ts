/**
 * Source file discovery.
 *
 * It scans the given directories recursively and returns absolute paths of
 * files whose extension is in the supported set.
 */

import { readdirSync, statSync } from "node:fs";
import { isAbsolute, resolve, join } from "node:path";

/** Extensions handled by the brace-based lexer. */
export const SUPPORTED_EXTENSIONS = new Set<string>([
  ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs",
  ".rs", ".go", ".java", ".c", ".cpp", ".cc", ".h", ".hpp", ".cs",
  ".swift", ".kt", ".proto", ".vb", ".vbhtml", ".csx", ".vbs", ".php",
]);

const DEFAULT_IGNORED_DIRS = new Set<string>([
  ".git", ".hg", ".svn", "node_modules", "vendor", "dist", "build",
  "target", "out", "coverage", ".next", ".nuxt", ".svelte-kit",
  "__pycache__", ".venv", "venv", "bower_components", "tmp", ".cache",
  "third_party", "third-party",
]);

export function isSupported(path: string): boolean {
  for (const ext of SUPPORTED_EXTENSIONS) {
    if (path.endsWith(ext)) return true;
  }
  return false;
}

export function shouldIgnoreDir(name: string, extra: Set<string>): boolean {
  return DEFAULT_IGNORED_DIRS.has(name) || extra.has(name);
}

/**
 * Scan `dirs` (default: current directory) and return supported source files.
 * `extraIgnores` are directory or path substrings to skip.
 */
export function discoverFiles(
  dirs: string[],
  opts: { ignore?: string[] } = {}
): string[] {
  const extraDirs = new Set<string>();
  const extraPaths: string[] = [];
  for (const pat of opts.ignore ?? []) {
    if (pat.includes("/") || pat.includes(".")) extraPaths.push(pat);
    else extraDirs.add(pat);
  }

  const out: string[] = [];
  const seen = new Set<string>();
  const roots = dirs.length > 0 ? dirs : ["."];

  function walk(dir: string) {
    let entries: { name: string; isDirectory(): boolean; isFile(): boolean }[];
    try {
      entries = readdirSync(dir, { withFileTypes: true });
    } catch {
      return;
    }
    entries.sort((a, b) => a.name.localeCompare(b.name));
    for (const ent of entries) {
      const full = join(dir, ent.name);
      if (ent.isDirectory()) {
        if (shouldIgnoreDir(ent.name, extraDirs)) continue;
        walk(full);
      } else if (ent.isFile()) {
        if (!isSupported(full)) continue;
        if (extraPaths.some((p) => full.includes(p))) continue;
        if (seen.has(full)) continue;
        seen.add(full);
        out.push(full);
      }
    }
  }

  for (const root of roots) {
    const abs = isAbsolute(root) ? root : resolve(root);
    if (statSync(abs).isFile()) {
      if (isSupported(abs)) out.push(abs);
      continue;
    }
    walk(abs);
  }

  return out;
}
