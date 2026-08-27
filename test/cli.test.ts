import { test, expect } from "bun:test";

test("qlx CLI returns 3 scores for testdata", async () => {
  const proc = Bun.spawnSync(
    ["bun", "run", "src/index.ts", "testdata", "--json"],
    { cwd: import.meta.dir + "/.." }
  );
  expect(proc.exitCode).toBe(0);
  const out = JSON.parse(proc.stdout.toString());
  expect(out.scores.complexity).toBeTypeOf("number");
  expect(out.scores.cognitive).toBeTypeOf("number");
  // two identical files => heavy duplication
  expect(out.duplication.percentage).toBeGreaterThan(40);
});

test("qlx CLI prints human scores", async () => {
  const proc = Bun.spawnSync(
    ["bun", "run", "src/index.ts", "testdata"],
    { cwd: import.meta.dir + "/.." }
  );
  expect(proc.exitCode).toBe(0);
  const text = proc.stdout.toString();
  expect(text).toContain("COMPLEXITY");
  expect(text).toContain("COGNITIVE");
  expect(text).toContain("DUPLICATION");
});
