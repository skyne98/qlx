/**
 * Complexity engine: cccc (https://github.com/moznion/cccc).
 *
 * cccc is a single Rust binary that computes cognitive complexity
 * (SonarSource rules) and cyclomatic complexity (McCabe) per function,
 * routing files to the right front-end by extension. Output is JSON.
 *
 * Language coverage of the bundled binary: TypeScript/JavaScript, Rust,
 * Go, PHP.
 */

import { existsSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";

/** Extensions the cccc bundled binary understands. */
export const CCCC_EXTENSIONS = new Set<string>([
  ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs",
  ".rs", ".go", ".php",
]);

/** True when cccc can measure complexity for this file path. */
export function ccccSupports(path: string): boolean {
  for (const ext of CCCC_EXTENSIONS) if (path.endsWith(ext)) return true;
  return false;
}

export interface CcccFunction {
  name: string;
  kind: string;
  line: number;
  cognitive: number;
  cyclomatic: number;
}

export interface CcccFile {
  path: string;
  cognitive: number;
  cyclomatic: number;
  functions: CcccFunction[];
}

export interface CcccOutput {
  files: CcccFile[];
  summary: {
    file_count: number;
    function_count: number;
    parse_error_count: number;
    parse_error_file_count: number;
    cognitive: { sum: number; max: number; median: number; p90: number; p95: number };
    cyclomatic: { sum: number; max: number; median: number; p90: number; p95: number };
  };
}

export interface ComplexityResult {
  ok: boolean;
  output?: CcccOutput;
  error?: string;
}

function existsAny(paths: string[]): string | null {
  for (const p of paths) {
    try {
      if (existsSync(p)) return p;
    } catch {
      /* ignore */
    }
  }
  return null;
}

/** Locate the cccc binary: env var, PATH, then common home locations. */
export function resolveCccc(): string | null {
  const envBin = process.env.QLX_CCCC_BIN;
  if (envBin) {
    const found = existsAny([envBin]);
    if (found) return found;
  }
  const pathDirs = (process.env.PATH ?? "").split(":").filter(Boolean);
  const fromPath = existsAny(pathDirs.map((d) => join(d, "cccc")));
  if (fromPath) return fromPath;
  const home = homedir();
  return existsAny([join(home, ".local", "bin", "cccc"), join(home, ".cargo", "bin", "cccc")]);
}

/**
 * Run cccc on the given source files and return typed output.
 * Returns ok:false with an install hint when the binary is missing.
 */
export function runComplexity(paths: string[]): ComplexityResult {
  const bin = resolveCccc();
  if (!bin) {
    return {
      ok: false,
      error:
        "cccc binary not found. Install it (cargo install cccc-cli, or fetch a release from github.com/moznion/cccc) or set QLX_CCCC_BIN.",
    };
  }

  const res = Bun.spawnSync([bin, ...paths], { cwd: process.cwd() });
  if (res.exitCode !== 0) {
    return {
      ok: false,
      error: `cccc exited ${res.exitCode}: ${res.stderr.toString().slice(0, 300)}`,
    };
  }
  try {
    const output = JSON.parse(res.stdout.toString()) as CcccOutput;
    return { ok: true, output };
  } catch {
    return { ok: false, error: "cccc produced invalid JSON" };
  }
}
