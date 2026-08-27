#!/usr/bin/env bun
/**
 * qlx — static source-only quality scores.
 *
 * It returns three project scores, all computable from the source as it
 * sits today (no history, no defect tracking):
 *
 *   1. COMPLEXITY   fraction of functions with cyclomatic complexity <= threshold
 *   2. COGNITIVE    fraction of functions with cognitive complexity <= threshold
 *   3. DUPLICATION  100 - duplicated lines density
 *
 * Engines (both single, vendored binaries):
 *   - complexity + cognitive: cccc   (Rust, per-function, Sonar/McCabe rules)
 *   - duplication:            jscpd  (Rust, Rabin-Karp token matching)
 */

import { relative } from "node:path";
import { discoverFiles } from "./files";
import { runComplexity, ccccSupports, type CcccFile, type CcccFunction } from "./complexity";
import { runDuplication } from "./jscpd";

interface CliOpts {
  dirs: string[];
  json: boolean;
  ccThreshold: number;
  cogThreshold: number;
  minTokens: number;
  minLines: number;
  ignore: string[];
}

function parseArgs(argv: string[]): CliOpts {
  const opts: CliOpts = {
    dirs: [],
    json: false,
    ccThreshold: 10,
    cogThreshold: 15,
    minTokens: 50,
    minLines: 5,
    ignore: [],
  };
  const num = (v: string, fallback: number): number => {
    const n = Number(v);
    return Number.isFinite(n) ? n : fallback;
  };
  let i = 0;
  while (i < argv.length) {
    const a = argv[i];
    switch (a) {
      case "--json":
        opts.json = true;
        break;
      case "--cc-threshold":
        opts.ccThreshold = num(argv[++i], 10);
        break;
      case "--cognitive-threshold":
        opts.cogThreshold = num(argv[++i], 15);
        break;
      case "--min-tokens":
        opts.minTokens = num(argv[++i], 50);
        break;
      case "--min-lines":
        opts.minLines = num(argv[++i], 5);
        break;
      case "--ignore":
        opts.ignore.push(argv[++i] ?? "");
        break;
      case "--help":
      case "-h":
        printHelp();
        process.exit(0);
      default:
        if (a.startsWith("-")) {
          process.stderr.write(`qlx: unknown option: ${a}\n`);
          printHelp();
          process.exit(2);
        }
        opts.dirs.push(a);
    }
    i++;
  }
  return opts;
}

function printHelp(): void {
  const t = [
    "Usage: qlx [options] [dir ...]",
    "",
    "Static source-only quality scores: complexity, cognitive, duplication.",
    "Engines: cccc (complexity), jscpd (duplication).",
    "",
    "Options:",
    "  --json                  print machine-readable JSON",
    "  --cc-threshold N        cyclomatic threshold (default 10)",
    "  --cognitive-threshold N cognitive threshold (default 15)",
    "  --min-tokens N          duplication min tokens (default 50)",
    "  --min-lines N           duplication min lines (default 5)",
    "  --ignore PATTERN        directory or path substring to skip",
    "  -h, --help              show this help",
  ];
  process.stdout.write(t.join("\n") + "\n");
}

function fmt(n: number | null | undefined): string {
  return n === null || n === undefined || Number.isNaN(n)
    ? "n/a"
    : String(Math.round(n));
}

interface FileRow {
  rel: string;
  funcs: number;
  maxCyclomatic: number | null;
  maxCognitive: number | null;
  offenders: CcccFunction[];
}

async function main(): Promise<void> {
  const opts = parseArgs(process.argv.slice(2));

  const files = discoverFiles(opts.dirs, { ignore: opts.ignore });
  if (files.length === 0) {
    process.stderr.write("qlx: no supported source files found\n");
    process.exit(1);
  }

  // --- complexity + cognitive (cccc) ---
  const ccFiles = files.filter((f) => ccccSupports(f));
  if (ccFiles.length === 0) {
    process.stderr.write(
      `qlx: no file is covered by the complexity engine (cccc supports ts/js/rs/go/php).\n`
    );
    process.exit(3);
  }
  const cx = runComplexity(ccFiles);
  if (!cx.ok) {
    process.stderr.write(`qlx: ${cx.error}\n`);
    process.exit(3);
  }
  const output = cx.output!;

  const uncovered = files.filter((f) => !ccccSupports(f));

  const byPath = new Map<string, CcccFile>();
  for (const f of output.files) byPath.set(relative(process.cwd(), f.path), f);

  let totalFuncs = 0;
  let goodCc = 0;
  let goodCog = 0;
  const rows: FileRow[] = [];

  for (const f of files) {
    const rel = relative(process.cwd(), f);
    const entry = byPath.get(rel);
    if (!entry) {
      rows.push({ rel, funcs: 0, maxCyclomatic: null, maxCognitive: null, offenders: [] });
      continue;
    }
    const funcs = entry.functions;
    let maxCc = 0;
    let maxCog = 0;
    const offenders: CcccFunction[] = [];
    for (const fn of funcs) {
      totalFuncs++;
      if (fn.cyclomatic <= opts.ccThreshold) goodCc++;
      if (fn.cognitive <= opts.cogThreshold) goodCog++;
      if (fn.cyclomatic > opts.ccThreshold || fn.cognitive > opts.cogThreshold) {
        offenders.push(fn);
      }
      maxCc = Math.max(maxCc, fn.cyclomatic);
      maxCog = Math.max(maxCog, fn.cognitive);
    }
    rows.push({ rel, funcs: funcs.length, maxCyclomatic: maxCc, maxCognitive: maxCog, offenders });
  }

  const cmplx = totalFuncs > 0 ? (goodCc / totalFuncs) * 100 : null;
  const cogn = totalFuncs > 0 ? (goodCog / totalFuncs) * 100 : null;

  // --- duplication (jscpd) ---
  const dup = runDuplication(files, {
    minTokens: opts.minTokens,
    minLines: opts.minLines,
  });
  const dupScore = dup.ok ? Math.max(0, 100 - dup.percentage) : null;

  if (opts.json) {
    const out = {
      scores: { complexity: cmplx, cognitive: cogn, duplication: dupScore },
      duplication: {
        percentage: dup.ok ? dup.percentage : null,
        clones: dup.clones,
        duplicatedLines: dup.duplicatedLines,
        lines: dup.lines,
      },
      thresholds: {
        cyclomatic: opts.ccThreshold,
        cognitive: opts.cogThreshold,
        minTokens: opts.minTokens,
        minLines: opts.minLines,
      },
      files: rows.map((r) => ({
        path: r.rel,
        functions: r.funcs,
        maxCyclomatic: r.maxCyclomatic,
        maxCognitive: r.maxCognitive,
        offenders: r.offenders.map((o) => ({
          name: o.name,
          line: o.line,
          cyclomatic: o.cyclomatic,
          cognitive: o.cognitive,
        })),
      })),
      coverage: {
        complexityEngine: "cccc (ts/js/rs/go/php)",
        coveredFiles: ccFiles.length,
        totalFiles: files.length,
        uncoveredFiles: uncovered.map((u) => relative(process.cwd(), u)),
      },
    };
    process.stdout.write(JSON.stringify(out, null, 2) + "\n");
    return;
  }

  // --- human-readable ---
  const w = process.stdout.write.bind(process.stdout);
  w("qlx — static source-only scores\n");
  w(`analyzed ${output.summary.file_count} files, ${totalFuncs} functions\n`);
  if (uncovered.length > 0) {
    w(`complexity engine covers ${ccFiles.length} of ${files.length} files\n`);
  }
  w("\n");
  w(`COMPLEXITY    ${fmt(cmplx).padStart(3)}   cyclomatic <= ${opts.ccThreshold}: ${goodCc}/${totalFuncs}\n`);
  w(`COGNITIVE     ${fmt(cogn).padStart(3)}   cognitive  <= ${opts.cogThreshold}: ${goodCog}/${totalFuncs}\n`);
  w(`DUPLICATION   ${fmt(dupScore).padStart(3)}   ${dup.ok ? `${Math.round(dup.percentage)}% duplicated, ${dup.clones} clones` : `unavailable (${dup.error})`}\n`);
  w("\n");

  w("file".padEnd(34) + "funcs".padStart(6) + "maxCC".padStart(6) + "maxCog".padStart(7) + "\n");
  w("-".repeat(53) + "\n");
  rows.sort((a, b) => (b.maxCyclomatic ?? 0) - (a.maxCyclomatic ?? 0)).forEach((r) => {
    const nm = r.rel.length > 32 ? "…" + r.rel.slice(-31) : r.rel;
    w(
      nm.padEnd(34) +
        String(r.funcs).padStart(6) +
        fmt(r.maxCyclomatic).padStart(6) +
        fmt(r.maxCognitive).padStart(7) +
        "\n"
    );
  });

  const allOffenders = rows.flatMap((r) => r.offenders).slice(0, 10);
  if (allOffenders.length > 0) {
    w("\nwarnings (functions above threshold):\n");
    for (const o of allOffenders) {
      w(`  line ${o.line}  cc=${o.cyclomatic}  cog=${o.cognitive}  ${o.name}\n`);
    }
  }
  if (uncovered.length > 0) {
    w("\nnot covered by complexity engine (cccc):\n");
    w("  csharp  -> lizard (pip install lizard) or Roslyn Metrics\n");
    w("  vb.net  -> Roslyn Metrics (Microsoft.CodeAnalysis.Metrics)\n");
    for (const u of uncovered) {
      w(`  - ${relative(process.cwd(), u)}\n`);
    }
  }
  if (!dup.ok && !dup.error?.includes("not found")) {
    w(`\nwarning: ${dup.error}\n`);
  }
}

main().catch((err) => {
  process.stderr.write(`qlx: ${err instanceof Error ? err.message : String(err)}\n`);
  process.exit(1);
});
