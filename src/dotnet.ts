/**
 * Roslyn-backed complexity engine for .NET (C# and VB.NET).
 *
 * qlx builds its own qlx-metrics tool (a 1-to-1 C# port of cccc's complexity
 * engine, with Roslyn adapters for C# and VB) and runs it with dotnet.
 */

import { existsSync } from "node:fs";
import {
  buildRoslyn,
  hasDotnet,
  installDotnet,
  resolveDotnetLocal,
  roslynDllPath,
} from "./engines";
import type { CcccFunction, CcccFile, CcccOutput } from "./complexity";

/** Extensions the Roslyn (qlx-metrics) engine understands. */
export const DOTNET_EXTENSIONS = [".cs", ".csx", ".vb", ".vbhtml", ".vbs"];

export function dotnetSupports(path: string): boolean {
  const lower = path.toLowerCase();
  return DOTNET_EXTENSIONS.some((ext) => lower.endsWith(ext));
}

export interface RoslynResult {
  ok: boolean;
  output?: CcccOutput;
  error?: string;
}

/**
 * Ensure dotnet + the built qlx-metrics tool are available and run them on
 * the given .cs/.vb files. Auto-installs dotnet unless QLX_NO_AUTO_INSTALL=1.
 */
export async function runRoslyn(files: string[]): Promise<RoslynResult> {
  let dotnet = resolveDotnetLocal();
  if (!dotnet) {
    if (process.env.QLX_NO_AUTO_INSTALL === "1") {
      return { ok: false, error: "dotnet not found (set QLX_DOTNET or run: qlx engine install dotnet)" };
    }
    try {
      dotnet = await installDotnet();
    } catch (err) {
      return { ok: false, error: `dotnet auto-install failed: ${err instanceof Error ? err.message : String(err)}` };
    }
  }
  if (!(await hasDotnet())) {
    return { ok: false, error: `dotnet ${dotnet} does not meet the required version` };
  }

  try {
    const dll = await buildRoslyn(dotnet);
    const res = Bun.spawnSync([dotnet, dll, ...files], { cwd: process.cwd() });
    if (res.exitCode !== 0) {
      return { ok: false, error: `qlx-metrics exited ${res.exitCode}: ${res.stderr.toString().slice(0, 300)}` };
    }
    const output = JSON.parse(res.stdout.toString()) as CcccOutput;
    return { ok: true, output };
  } catch (err) {
    return { ok: false, error: err instanceof Error ? err.message : String(err) };
  }
}
