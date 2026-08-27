/**
 * Self-managing engine provisioning for qlx.
 *
 * qlx installs, updates, and runs its own tools. Engines live under a user
 * cache: ~/.cache/qlx/engines (override with QLX_CACHE).
 *
 * Engines:
 *   - cccc      single Rust binary (complexity + cognitive for TS/JS/RS/GO/PHP)
 *   - dotnet    .NET runtime used to build+run the Roslyn qlx-metrics tool
 *   - roslyn    our Roslyn-backed qlx-metrics tool (C# and VB.NET complexity)
 *   - jscpd     duplication (vendored via npm, resolved from node_modules)
 */

import { existsSync, mkdirSync, readdirSync, rmSync } from "node:fs";
import { homedir } from "node:os";
import { join, dirname } from "node:path";

export const CCCC_VERSION = "v1.6.0";

export function cacheDir(): string {
  const base = process.env.QLX_CACHE ?? join(homedir(), ".cache", "qlx");
  const dir = join(base, "engines");
  mkdirSync(dir, { recursive: true });
  return dir;
}

export function platformTarget(os = process.platform, arch = process.arch): { key: string; target: string } | null {
  if (os === "linux" && arch === "x64") return { key: "linux-x64", target: "x86_64-unknown-linux-musl" };
  if (os === "linux" && arch === "arm64") return { key: "linux-arm64", target: "aarch64-unknown-linux-musl" };
  if (os === "darwin" && arch === "x64") return { key: "darwin-x64", target: "x86_64-apple-darwin" };
  if (os === "darwin" && arch === "arm64") return { key: "darwin-arm64", target: "aarch64-apple-darwin" };
  return null;
}

async function fetchText(url: string): Promise<string> {
  const res = await fetch(url);
  if (!res.ok) throw new Error(`GET ${url} -> ${res.status}`);
  return res.text();
}

// ---------------------------------------------------------------- cccc ----
export function resolveCcccLocal(): string | null {
  const envBin = process.env.QLX_CCCC_BIN;
  const candidates = [
    envBin ?? "",
    ...(process.env.PATH ?? "").split(":").filter(Boolean).map((d) => join(d, "cccc")),
    join(homedir(), ".local", "bin", "cccc"),
    join(homedir(), ".cargo", "bin", "cccc"),
  ];
  for (const c of candidates) {
    if (c && existsSync(c)) return c;
  }
  // cached install
  const cached = join(cacheDir(), "cccc", CCCC_VERSION, "cccclib", "bin", "cccc");
  return existsSync(cached) ? cached : null;
}

export async function installCccc(): Promise<string> {
  const plat = platformTarget();
  if (!plat) throw new Error(`cccc has no prebuilt binary for ${process.platform}/${process.arch}`);
  const dir = join(cacheDir(), "cccc", CCCC_VERSION);
  const bin = join(dir, "bin", "cccc");
  if (existsSync(bin)) return bin;
  mkdirSync(dir, { recursive: true });

  const base = `https://github.com/moznion/cccc/releases/download/${CCCC_VERSION}`;
  const sha = (await fetchText(`${base}/cccc-${CCCC_VERSION}-${plat.target}.sha256`)).trim().split(/\s+/)[0];
  const url = `${base}/cccc-${CCCC_VERSION}-${plat.target}.tar.gz`;

  const res = await fetch(url);
  if (!res.ok) throw new Error(`GET ${url} -> ${res.status}`);
  const data = new Uint8Array(await res.arrayBuffer());

  // verify sha256
  const digestBuf = await crypto.subtle.digest("SHA-256", data);
  const digest = [...new Uint8Array(digestBuf)].map((b) => b.toString(16).padStart(2, "0")).join("");
  if (digest !== sha.toLowerCase()) {
    throw new Error(`cccc checksum mismatch: expected ${sha}, got ${digest}`);
  }

  // extract tar.gz (cccc ships a bare binary inside)
  const tmpDir = join(dir, ".tmp");
  mkdirSync(tmpDir, { recursive: true });
  const tarPath = join(tmpDir, "cccc.tar.gz");
  await Bun.write(tarPath, data);
  const proc = Bun.spawnSync(["tar", "xzf", tarPath, "-C", tmpDir]);
  if (proc.exitCode !== 0) throw new Error("failed to extract cccc");
  const extracted = join(tmpDir, "cccc");
  if (!existsSync(extracted)) {
    // find a file named cccc anywhere under tmp
    const found = findBinary(tmpDir);
    if (!found) throw new Error("cccc binary not found in release archive");
    mkdirSync(join(dir, "bin"), { recursive: true });
    await Bun.write(bin, Bun.file(found));
  } else {
    mkdirSync(join(dir, "bin"), { recursive: true });
    await Bun.write(bin, Bun.file(extracted));
  }
  rmSync(tmpDir, { recursive: true, force: true });
  const chmod = Bun.spawnSync(["chmod", "+x", bin]);
  if (chmod.exitCode !== 0) throw new Error("chmod failed");
  return bin;
}

function findBinary(root: string): string | null {
  const entries = readdirSync(root, { withFileTypes: true });
  for (const e of entries) {
    const full = join(root, e.name);
    if (e.isFile() && e.name === "cccc") return full;
    if (e.isDirectory()) {
      const found = findBinary(full);
      if (found) return found;
    }
  }
  return null;
}

// ------------------------------------------------------------- dotnet ----
export function requiredDotnetVersion(): string {
  return "8";
}

export function resolveDotnetLocal(): string | null {
  const envBin = process.env.QLX_DOTNET;
  const candidates = [
    envBin ?? "",
    ...(process.env.PATH ?? "").split(":").filter(Boolean).map((d) => join(d, "dotnet")),
  ];
  for (const c of candidates) if (c && existsSync(c)) return c;
  const cached = join(cacheDir(), "dotnet", "latest", "dotnet");
  return existsSync(cached) ? cached : null;
}

export async function hasDotnet(version = requiredDotnetVersion()): Promise<boolean> {
  const bin = resolveDotnetLocal();
  if (!bin) return false;
  const res = Bun.spawnSync([bin, "--version"], { cwd: process.cwd() });
  if (res.exitCode !== 0) return false;
  const v = res.stdout.toString().trim();
  return v.startsWith(version);
}

/** Install the .NET SDK via Microsoft's dotnet-install script into the cache. */
export async function installDotnet(): Promise<string> {
  const dir = join(cacheDir(), "dotnet", "latest");
  const bin = join(dir, "dotnet");
  if (existsSync(bin)) return bin;
  mkdirSync(dir, { recursive: true });

  if (process.platform === "win32") {
    throw new Error("auto-install of dotnet on Windows is not implemented; run `dotnet-install.ps1` or set QLX_DOTNET");
  }
  const scriptUrl = "https://dot.net/v1/dotnet-install.sh";
  const script = await (await fetch(scriptUrl)).text();
  const scriptPath = join(dir, "dotnet-install.sh");
  await Bun.write(scriptPath, script);
  Bun.spawnSync(["chmod", "+x", scriptPath]);
  const proc = Bun.spawnSync(
    [scriptPath, "--channel", requiredDotnetVersion(), "--install-dir", dir, "--no-path"],
    { cwd: dir, stdout: "inherit", stderr: "inherit" }
  );
  if (proc.exitCode !== 0) throw new Error("dotnet-install.sh failed");
  return bin;
}

// ------------------------------------------------------------ roslyn -----
export const ROSLYN_TOOL_DIR = join(import.meta.dir, "..", "tools", "qlx-metrics", "qlx-metrics");

export function roslynDllPath(): string {
  return join(cacheDir(), "roslyn", "qlx-metrics.dll");
}

export async function buildRoslyn(dotnet: string, force = false): Promise<string> {
  const dll = roslynDllPath();
  if (!force && existsSync(dll)) return dll;
  const out = dirname(dll);
  mkdirSync(out, { recursive: true });
  const csproj = join(ROSLYN_TOOL_DIR, "qlx-metrics.csproj");
  if (!existsSync(csproj)) throw new Error("qlx-metrics tool sources not found (tools/qlx-metrics is missing)");
  const proc = Bun.spawnSync(
    [dotnet, "publish", csproj, "-c", "Release", "-o", out, "-v", "q"],
    { cwd: ROSLYN_TOOL_DIR, stdout: "pipe", stderr: "pipe" }
  );
  if (proc.exitCode !== 0) {
    throw new Error(`publishing qlx-metrics failed: ${proc.stderr.toString().slice(0, 500)}`);
  }
  return dll;
}

export interface EngineStatus {
  name: string;
  present: boolean;
  path: string | null;
  note?: string;
}

export function statusAll(): EngineStatus[] {
  const cccc = resolveCcccLocal();
  const dotnet = resolveDotnetLocal();
  const DllPath = roslynDllPath();
  return [
    { name: "cccc", present: !!cccc, path: cccc },
    { name: "dotnet", present: !!dotnet, path: dotnet },
    { name: "roslyn (qlx-metrics)", present: existsSync(DllPath), path: existsSync(DllPath) ? DllPath : null },
  ];
}
