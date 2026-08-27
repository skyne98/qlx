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

import { copyFileSync, mkdtempSync, rmSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { resolveCcccLocal } from "./engines";

/** Extensions the cccc bundled binary understands (C front-end handles C and
 *  C-style C++; heavy C++ reports parse errors and degrades to uncovered). */
export const CCCC_EXTENSIONS = new Set<string>([
  ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs",
  ".rs", ".go", ".php",
  ".c", ".h",
]);

/** C++ sources: routed through the cccc C front-end, kept only when they
 *  parse cleanly (zero parse errors). */
export const CPP_EXTENSIONS = new Set<string>([".cpp", ".cc", ".hpp", ".cxx", ".hh", ".hpp"]);

/** True when cccc can measure complexity for this file path. */
export function ccccSupports(path: string): boolean {
  for (const ext of CCCC_EXTENSIONS) if (path.endsWith(ext)) return true;
  for (const ext of CPP_EXTENSIONS) if (path.endsWith(ext)) return true;
  return false;
}

export interface CcccFunction {
  name: string;
  kind: string;
  line: number;
  cognitive: number;
  cyclomatic: number;
  /** Nested units (cccc/qlx-metrics report nested functions as children). */
  children?: CcccFunction[];
}

export interface CcccFile {
  path: string;
  cognitive: number;
  cyclomatic: number;
  functions: CcccFunction[];
  parse_errors?: string[];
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
  /** C++ files whose lowered-to-C parse failed: reported, not scored. */
  droppedCpp?: string[];
}

/** Locate the cccc binary: env var, PATH, then common home / cache locations. */
export function resolveCccc(): string | null {
  return resolveCcccLocal();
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

  // The cccc binary routes by extension and has no C++ front-end in v1.6:
  // C++ sources are copied to temp files with a .c extension so the C
  // front-end parses them; files with parse errors are dropped (reported as
  // uncovered) rather than scored on garbage.
  const isCpp = (p: string) => {
    const lower = p.toLowerCase();
    for (const ext of CPP_EXTENSIONS) if (lower.endsWith(ext)) return true;
    return false;
  };
  const direct = paths.filter((p) => !isCpp(p));
  const cpp = paths.filter(isCpp);

  let tmpDir: string | null = null;
  const cppMap = new Map<string, string>(); // temp path -> original path
  if (cpp.length > 0) {
    tmpDir = mkdtempSync(join(tmpdir(), "qlx-cpp-"));
    cpp.forEach((orig, i) => {
      const tmp = join(tmpDir!, `cpp${i}.c`);
      copyFileSync(orig, tmp);
      cppMap.set(tmp, orig);
    });
  }

  try {
    const res = Bun.spawnSync([bin, ...direct, ...cppMap.keys()], { cwd: process.cwd() });
    if (res.exitCode !== 0) {
      return { ok: false, error: `cccc exited ${res.exitCode}: ${res.stderr.toString().slice(0, 300)}` };
    }
    let output: CcccOutput;
    try {
      output = JSON.parse(res.stdout.toString()) as CcccOutput;
    } catch {
      return { ok: false, error: "cccc produced invalid JSON" };
    }

    const kept: CcccFile[] = [];
    const droppedCpp: string[] = [];
    for (const f of output.files) {
      const original = cppMap.get(f.path) ?? f.path;
      const wasCpp = cppMap.has(f.path);
      if (wasCpp && (f.parse_errors?.length ?? 0) > 0) {
        droppedCpp.push(original);
        continue;
      }
      kept.push({ ...f, path: original });
    }
    return { ok: true, output: { ...output, files: kept }, droppedCpp };
  } finally {
    if (tmpDir) rmSync(tmpDir, { recursive: true, force: true });
  }
}
