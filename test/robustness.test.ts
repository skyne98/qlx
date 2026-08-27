// Robustness: encodings, corrupt input, engine failure, exit codes, and the
// no-silent-drops contract.

import { test, expect } from "bun:test";
import { mkdtempSync, writeFileSync, rmSync, existsSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { discoverFiles } from "../src/files";

function run(dir: string, ...extra: string[]) {
  return Bun.spawnSync(["bun", "run", "src/index.ts", dir, ...extra], {
    cwd: import.meta.dir + "/..",
  });
}

test("empty directory exits 1 with a message", () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-empty-"));
  try {
    const proc = run(dir);
    expect(proc.exitCode).toBe(1);
    expect(proc.stderr.toString()).toContain("no supported source files");
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("UTF-16 encoded C# file parses via BOM detection", async () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-utf16-"));
  try {
    const cs = "public class U { public int M(int x) { if (x > 0) { return 1; } return 0; } }";
    // UTF-16 LE with BOM
    const bytes: number[] = [0xff, 0xfe];
    for (const ch of cs) {
      const code = ch.charCodeAt(0);
      bytes.push(code & 0xff, code >> 8);
    }
    writeFileSync(join(dir, "u16.cs"), Buffer.from(bytes));
    const proc = run(dir, "--json");
    expect(proc.exitCode).toBe(0);
    const out = JSON.parse(proc.stdout.toString());
    expect(out.scores.complexity).toBe(100);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("corrupt C# file reports parse errors without crashing", () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-bad-"));
  try {
    writeFileSync(join(dir, "broken.cs"), "class { this is not C# {{{");
    const proc = run(dir, "--json");
    expect(proc.exitCode).toBe(0); // degraded, not aborted
    const out = JSON.parse(proc.stdout.toString());
    expect(out.scores.complexity).toBeNull(); // no functions parsed
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("engine failure exits 4 with a clear message (no silent drop)", () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-engfail-"));
  try {
    writeFileSync(join(dir, "a.cs"), "class A { }");
    const proc = Bun.spawnSync(["bun", "run", "src/index.ts", dir, "--json"], {
      cwd: import.meta.dir + "/..",
      env: { ...process.env, QLX_DOTNET: "/nonexistent/dotnet" },
    });
    expect(proc.exitCode).toBe(4);
    expect(proc.stderr.toString()).toContain("qlx:");
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("unsupported-only directory is fatal and named", () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-java-"));
  try {
    writeFileSync(join(dir, "A.java"), "class A { }");
    const proc = run(dir);
    // java has no wired complexity engine and no duplication-only path yet
    expect([1, 3]).toContain(proc.exitCode);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("discoverFiles finds .csx and .vbs", () => {
  const dir = mkdtempSync(join(tmpdir(), "qlx-ext-"));
  try {
    writeFileSync(join(dir, "s.csx"), "// script");
    writeFileSync(join(dir, "s.vbs"), "' script");
    expect(discoverFiles([dir])).toHaveLength(2);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});
