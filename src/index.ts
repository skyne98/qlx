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
 * Engines (self-managed: `qlx engine list|install|update`):
 *   - complexity + cognitive: cccc  (Rust, TS/JS/RS/GO/PHP)
 *   - complexity + cognitive: BuildRoslyn qlx-metrics .NET tool (C#, VB.NET)
 *   - duplication:            jscpd (Rust, 223 languages)
 */

import { extname, relative } from "node:path";
import { discoverFiles } from "./files";
import { runComplexity, ccccSupports, CPP_EXTENSIONS, type CcccFile, type CcccFunction } from "./complexity";
import { runDuplication } from "./jscpd";
import { runRoslyn, dotnetSupports } from "./dotnet";
import {
  installCccc,
  installDotnet,
  buildRoslyn,
  statusAll,
  resolveDotnetLocal,
  updateCccc,
  installedCcccVersion,
} from "./engines";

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
    "       qlx engine list|install|update [name]",
    "",
    "Static source-only quality scores: complexity, cognitive, duplication.",
    "Engines: cccc + qlx-metrics (complexity), jscpd (duplication).",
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
  engine: string;
  funcs: number;
  maxCyclomatic: number | null;
  maxCognitive: number | null;
  offenders: CcccFunction[];
}

async function analyze(opts: CliOpts): Promise<void> {
  const files = discoverFiles(opts.dirs, { ignore: opts.ignore });
  if (files.length === 0) {
    process.stderr.write("qlx: no supported source files found\n");
    process.exit(1);
  }

  const ccccFiles = files.filter((f) => ccccSupports(f));
  const dotnetFiles = files.filter((f) => dotnetSupports(f));

  // No silent drops: if nothing can be measured, fail loudly and name the files.
  if (ccccFiles.length === 0 && dotnetFiles.length === 0) {
    process.stderr.write(
      "qlx: no file is covered by a complexity engine\n" +
      "  cccc covers ts/js/rs/go/php/c (+ c-style c++); qlx-metrics covers cs/vb.\n" +
      "  uncovered files:\n" +
      files.map((f) => `    - ${relative(process.cwd(), f)}\n`).join("")
    );
    process.exit(3);
  }

  const byPath = new Map<string, CcccFile>();
  let engineDesc: string[] = [];

  if (ccccFiles.length > 0) {
    const cx = runComplexity(ccccFiles);
    if (!cx.ok) {
      process.stderr.write(`qlx: ${cx.error}\n`);
      process.exit(3);
    }
    for (const f of cx.output!.files) byPath.set(relative(process.cwd(), f.path), f);
    const dropped = cx.droppedCpp?.length ?? 0;
    engineDesc.push(`cccc (${ccccFiles.length - dropped}/${ccccFiles.length} files parsed)`);
  }
  if (dotnetFiles.length > 0) {
    const ros = await runRoslyn(dotnetFiles);
    if (!ros.ok) {
      process.stderr.write(`qlx: ${ros.error}\n`);
      process.exit(4);
    }
    for (const f of ros.output!.files) byPath.set(relative(process.cwd(), f.path), f);
    engineDesc.push(`qlx-metrics/dotnet (${dotnetFiles.length} file${dotnetFiles.length === 1 ? "" : "s"})`);
  }

  let totalFuncs = 0;
  let goodCc = 0;
  let goodCog = 0;
  const rows: FileRow[] = [];

  for (const f of files) {
    const rel = relative(process.cwd(), f);
    const entry = byPath.get(rel);
    if (!entry) {
      rows.push({ rel, engine: "none", funcs: 0, maxCyclomatic: null, maxCognitive: null, offenders: [] });
      continue;
    }
    const funcs = entry.functions;
    let maxCc = 0;
    let maxCog = 0;
    const offenders: CcccFunction[] = [];
    // Nested functions (cccc reports them as children) are scored too —
    // every function at every depth counts toward the project scores.
    let count = 0;
    const score = (fns: CcccFunction[]) => {
      for (const fn of fns) {
        count++;
        totalFuncs++;
        if (fn.cyclomatic <= opts.ccThreshold) goodCc++;
        if (fn.cognitive <= opts.cogThreshold) goodCog++;
        if (fn.cyclomatic > opts.ccThreshold || fn.cognitive > opts.cogThreshold) offenders.push(fn);
        maxCc = Math.max(maxCc, fn.cyclomatic);
        maxCog = Math.max(maxCog, fn.cognitive);
        score(fn.children ?? []);
      }
    };
    score(funcs);
    rows.push({
      rel,
      engine: ccccSupports(f) ? "cccc" : "roslyn",
      funcs: count,
      maxCyclomatic: maxCc,
      maxCognitive: maxCog,
      offenders,
    });
  }

  const cmplx = totalFuncs > 0 ? (goodCc / totalFuncs) * 100 : null;
  const cogn = totalFuncs > 0 ? (goodCog / totalFuncs) * 100 : null;

  // Coverage is derived from what actually got scored — including C++ files
  // dropped for parse errors.
  const uncovered = files.filter((f) => !byPath.has(relative(process.cwd(), f)));

  const dup = runDuplication(files, { minTokens: opts.minTokens, minLines: opts.minLines });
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
        engine: r.engine,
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
        complexityEngines: engineDesc.length > 0 ? engineDesc.join(" + ") : "none",
        totalFiles: files.length,
        coveredFiles: files.length - uncovered.length,
        uncoveredFiles: uncovered.map((u) => relative(process.cwd(), u)),
      },
    };
    process.stdout.write(JSON.stringify(out, null, 2) + "\n");
    return;
  }

  const w = process.stdout.write.bind(process.stdout);
  w("qlx — static source-only scores\n");
  w(`analyzed ${files.length} files, ${totalFuncs} functions\n`);
  if (uncovered.length > 0) w(`complexity engines cover ${files.length - uncovered.length} of ${files.length} files\n`);
  w("\n");
  w(`COMPLEXITY    ${fmt(cmplx).padStart(3)}   cyclomatic <= ${opts.ccThreshold}: ${goodCc}/${totalFuncs}\n`);
  w(`COGNITIVE     ${fmt(cogn).padStart(3)}   cognitive  <= ${opts.cogThreshold}: ${goodCog}/${totalFuncs}\n`);
  w(`DUPLICATION   ${fmt(dupScore).padStart(3)}   ${dup.ok ? `${Math.round(dup.percentage)}% duplicated, ${dup.clones} clones` : `unavailable (${dup.error})`}\n`);
  w("\n");

  w("file".padEnd(30) + "engine".padEnd(9) + "funcs".padStart(6) + "maxCC".padStart(6) + "maxCog".padStart(7) + "\n");
  w("-".repeat(58) + "\n");
  rows.sort((a, b) => (b.maxCyclomatic ?? 0) - (a.maxCyclomatic ?? 0)).forEach((r) => {
    const nm = r.rel.length > 28 ? "…" + r.rel.slice(-27) : r.rel;
    w(nm.padEnd(30) + r.engine.padEnd(9) + String(r.funcs).padStart(6) + fmt(r.maxCyclomatic).padStart(6) + fmt(r.maxCognitive).padStart(7) + "\n");
  });

  const allOffenders = rows.flatMap((r) => r.offenders).slice(0, 12);
  if (allOffenders.length > 0) {
    w("\nwarnings (functions above threshold):\n");
    for (const o of allOffenders) {
      w(`  line ${o.line}  cc=${o.cyclomatic}  cog=${o.cognitive}  ${o.name}\n`);
    }
  }
  if (uncovered.length > 0) {
    w("\nnot covered by a complexity engine:\n");
    w("  csharp/vb  -> qlx-metrics (auto) or set QLX_DOTNET\n");
    w("  java       -> lizard (pip install lizard)\n");
    w("  c++ w/ templates -> usually parse errors (reported above)\n");
    for (const u of uncovered) w(`  - ${relative(process.cwd(), u)}\n`);
  }
  if (!dup.ok && !dup.error?.includes("not found")) {
    w(`\nwarning: ${dup.error}\n`);
  }
}

async function engineCmd(argv: string[]): Promise<void> {
  const cmd = argv[0] ?? "list";
  switch (cmd) {
    case "list": {
      const rows = statusAll();
      process.stdout.write("engine                present  path\n");
      for (const r of rows) {
        process.stdout.write(
          `${r.name.padEnd(21)} ${r.present ? "yes" : "no "}      ${r.path ?? "(auto-install on use)"}\n`
        );
      }
      return;
    }
    case "install": {
      const name = argv[1];
      const all = name === undefined || name === "all";
      if (!all && name !== "cccc" && name !== "dotnet" && name !== "roslyn") {
        process.stderr.write(`qlx: unknown engine '${name}'\n`);
        process.exit(2);
      }
      if (all || name === "cccc") {
        const bin = await installCccc();
        process.stdout.write(`installed cccc ${installedCcccVersion() ?? "pinned"} -> ${bin}\n`);
      }
      if (all || name === "dotnet") {
        const bin = await installDotnet();
        process.stdout.write(`installed dotnet -> ${bin}\n`);
      }
      if (all || name === "roslyn") {
        const dotnet = resolveDotnetLocal();
        if (!dotnet) {
          const installed = await installDotnet();
          const dll = await buildRoslyn(installed, true);
          process.stdout.write(`published qlx-metrics -> ${dll}\n`);
        } else {
          const dll = await buildRoslyn(dotnet, true);
          process.stdout.write(`published qlx-metrics -> ${dll}\n`);
        }
      }
      return;
    }
    case "update": {
      const name = argv[1];
      if (name === undefined || name === "all") {
        process.stderr.write("qlx: update requires an engine name (cccc|dotnet|roslyn)\n");
        process.exit(2);
      }
      if (name === "cccc") {
        const res = await updateCccc();
        process.stdout.write(
          res.updated
            ? `updated cccc -> ${res.version} (${res.bin})\n`
            : `cccc already at latest release (${res.version})\n`
        );
        return;
      }
      if (name === "dotnet") {
        const bin = await installDotnet();
        process.stdout.write(`updated dotnet -> ${bin}\n`);
        return;
      }
      if (name === "roslyn") {
        const dotnet = resolveDotnetLocal();
        if (!dotnet) {
          process.stderr.write("qlx: install dotnet first (qlx engine install dotnet)\n");
          process.exit(2);
        }
        const dll = await buildRoslyn(dotnet, true);
        process.stdout.write(`updated qlx-metrics -> ${dll}\n`);
        return;
      }
      process.stderr.write(`qlx: unknown engine '${name}'\n`);
      process.exit(2);
    }
    default:
      process.stderr.write(`qlx: unknown engine command '${cmd}'\n`);
      process.exit(2);
  }
}

async function main(): Promise<void> {
  const argv = process.argv.slice(2);
  if (argv[0] === "engine") {
    await engineCmd(argv.slice(1));
    return;
  }
  await analyze(parseArgs(argv));
}

main().catch((err) => {
  process.stderr.write(`qlx: ${err instanceof Error ? err.message : String(err)}\n`);
  process.exit(1);
});
