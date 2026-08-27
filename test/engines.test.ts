import { test, expect } from "bun:test";
import { runComplexity, resolveCccc, CCCC_EXTENSIONS, ccccSupports } from "../src/complexity";
import { runDuplication } from "../src/jscpd";

test("cccc is resolvable in this environment", () => {
  expect(resolveCccc()).not.toBeNull();
});

test("cccc measures cyclomatic and cognitive on fixtures", () => {
  const files = ["./testdata/first.ts", "./testdata/second.ts"];
  const res = runComplexity(files);
  if (!res.ok) {
    expect(res.error ?? "").toContain("not found");
    return;
  }
  expect(res.output!.files).toHaveLength(2);
  expect(res.output!.summary.function_count).toBe(2);
  const fn = res.output!.files[0].functions[0];
  expect(fn.name).toBe("computeA");
  // base 1 + if + nested if + else-if + ternary
  expect(fn.cyclomatic).toBe(5);
});

test("cccc covers the core languages", () => {
  for (const ext of [".ts", ".js", ".rs", ".go", ".php"]) {
    expect(CCCC_EXTENSIONS.has(ext)).toBe(true);
  }
  expect(ccccSupports("a.cs")).toBe(false);
  expect(ccccSupports("a.vb")).toBe(false);
});

import { mkdtempSync, writeFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { discoverFiles } from "../src/files";

test("uncovered files are reported, not dropped", async () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-test-"));
  try {
    writeFileSync(join(dir, "a.ts"), "export const x = 1;");
    writeFileSync(join(dir, "b.cs"), "class A { }");
    writeFileSync(join(dir, "c.vb"), "Module A\nEnd Module");
    writeFileSync(join(dir, "d.java"), "class A { }");
    const files = discoverFiles([dir]);
    expect(files).toHaveLength(4);

    const proc = Bun.spawnSync(
      ["bun", "run", "src/index.ts", dir, "--json"],
      { cwd: import.meta.dir + "/.." }
    );
    expect(proc.exitCode).toBe(0);
    const out = JSON.parse(proc.stdout.toString());
    expect(out.coverage.totalFiles).toBe(4);
    // ts + cs + vb are all covered; java is not
    expect(out.coverage.coveredFiles).toBe(3);
    expect(out.coverage.uncoveredFiles.length).toBe(1);
    expect(out.coverage.uncoveredFiles[0]).toContain("d.java");
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("jscpd detects the duplicated fixtures", () => {
  const files = ["./testdata/first.ts", "./testdata/second.ts"];
  const res = runDuplication(files, { minTokens: 50, minLines: 5 });
  if (!res.ok) {
    expect(res.error ?? "").toContain("not found");
    return;
  }
  expect(res.percentage).toBeGreaterThan(40);
  expect(res.clones).toBeGreaterThanOrEqual(1);
});
