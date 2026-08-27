/**
 * Duplication engine: jscpd v5 (Rust native binary, vendored via npm).
 *
 * qlx locates the platform binary under its own node_modules and spawns it
 * directly (no Node runtime needed at the tool boundary).
 */

import { mkdtempSync, readdirSync, rmSync, readFileSync, existsSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

export interface JscpdFormatStat {
  clones: number;
  duplicatedLines: number;
  lines: number;
  percentage: number;
}

export interface DuplicationResult {
  ok: boolean;
  percentage: number;
  clones: number;
  duplicatedLines: number;
  lines: number;
  formats: Record<string, JscpdFormatStat>;
  error?: string;
}

export interface DuplicationOpts {
  minTokens?: number;
  minLines?: number;
  formats?: string[];
  ignore?: string[];
}

function resolveJscpdBinary(): string | null {
  const nm = join(import.meta.dir, "..", "node_modules");
  if (!existsSync(nm)) return null;
  const arch = process.arch;
  const candidates = readdirSync(nm)
    .filter((d) => d.startsWith("jscpd-") && d.includes(arch))
    .sort((a, b) => (a.includes("musl") ? 1 : 0) - (b.includes("musl") ? 1 : 0));
  if (candidates.length === 0) return null;
  const binName = process.platform === "win32" ? "jscpd.exe" : "jscpd";
  const bin = join(nm, candidates[0], "bin", binName);
  return existsSync(bin) ? bin : null;
}

/**
 * Run jscpd on the given paths and return parsed statistics.
 * Returns ok:false with an error message when the binary is unavailable.
 */
export function runDuplication(
  paths: string[],
  opts: DuplicationOpts = {}
): DuplicationResult {
  const bin = resolveJscpdBinary();
  if (!bin) {
    return {
      ok: false,
      percentage: 0,
      clones: 0,
      duplicatedLines: 0,
      lines: 0,
      formats: {},
      error: "jscpd binary not found (run: bun add jscpd)",
    };
  }

  const outDir = mkdtempSync(join(tmpdir(), "qlx-jscpd-"));
  try {
    const args = [
      "--reporters", "json",
      "--output", outDir,
      "--no-gitignore",
    ];
    if (opts.minTokens) args.push("--min-tokens", String(opts.minTokens));
    if (opts.minLines) args.push("--min-lines", String(opts.minLines));
    if (opts.formats && opts.formats.length > 0) {
      args.push("--format", opts.formats.join(","));
    }
    if (opts.ignore && opts.ignore.length > 0) {
      args.push("--ignore", opts.ignore.join(","));
    }
    args.push(...paths);

    const res = Bun.spawnSync([bin, ...args], { cwd: "." });

    const reportPath = join(outDir, "jscpd-report.json");
    if (existsSync(reportPath)) {
      let data: any = {};
      try {
        data = JSON.parse(readFileSync(reportPath, "utf-8"));
      } catch {
        return {
          ok: false,
          percentage: 0,
          clones: 0,
          duplicatedLines: 0,
          lines: 0,
          formats: {},
          error: "jscpd produced invalid JSON",
        };
      }
      const total = data?.statistics?.total ?? {};
      return {
        ok: true,
        percentage: total.percentage ?? 0,
        clones: total.clones ?? 0,
        duplicatedLines: total.duplicatedLines ?? 0,
        lines: total.lines ?? 0,
        formats: data?.statistics?.formats ?? {},
      };
    }

    return {
      ok: false,
      percentage: 0,
      clones: 0,
      duplicatedLines: 0,
      lines: 0,
      formats: {},
      error: `jscpd exited ${res.exitCode} without a report`,
    };
  } finally {
    try {
      rmSync(outDir, { recursive: true, force: true });
    } catch {
      /* ignore */
    }
  }
}
