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

import { existsSync, mkdirSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { homedir } from "node:os";
import { join, dirname } from "node:path";

export const CCCC_VERSION = "v1.6.0";

/// Supply-chain: the dotnet-install script is hash-pinned so a compromised CDN
/// cannot ship arbitrary code. Update both together.
export const DOTNET_INSTALL_SHA256 = "082f7685e156738a1b2e2ed8381a621870d4ce8e8c59278034556f05c186eb2e";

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
  if (os === "win32" && arch === "x64") return { key: "win-x64", target: "x86_64-pc-windows-msvc" };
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
  const binName = process.platform === "win32" ? "cccc.exe" : "cccc";
  const candidates = [
    envBin ?? "",
    ...(process.env.PATH ?? "").split(process.platform === "win32" ? ";" : ":").filter(Boolean).map((d) => join(d, binName)),
    join(homedir(), ".local", "bin", binName),
    join(homedir(), ".cargo", "bin", binName),
  ];
  for (const c of candidates) {
    if (c && existsSync(c)) return c;
  }
  // cached install
  const cached = join(cacheDir(), "cccc", CCCC_VERSION, "bin", binName);
  return existsSync(cached) ? cached : null;
}

/** Fetch the latest cccc release tag from GitHub (for `qlx engine update`). */
export async function latestCcccVersion(): Promise<string> {
  const res = await fetch("https://api.github.com/repos/moznion/cccc/releases/latest");
  if (!res.ok) throw new Error(`GitHub API -> ${res.status}`);
  const tag = (await res.json() as { tag_name?: string }).tag_name;
  if (!tag) throw new Error("no tag_name in latest release");
  return tag;
}

export async function installCccc(version = CCCC_VERSION): Promise<string> {
  const plat = platformTarget();
  if (!plat) throw new Error(`cccc has no prebuilt binary for ${process.platform}/${process.arch}`);
  const isWin = process.platform === "win32";
  const dir = join(cacheDir(), "cccc", version);
  const binName = isWin ? "cccc.exe" : "cccc";
  const bin = join(dir, "bin", binName);
  if (existsSync(bin)) { await writeManifest({ cccc: version }); return bin; }
  mkdirSync(dir, { recursive: true });

  const base = `https://github.com/moznion/cccc/releases/download/${version}`;
  const sha = (await fetchText(`${base}/cccc-${version}-${plat.target}.sha256`)).trim().split(/\s+/)[0];
  const ext = isWin ? ".zip" : ".tar.gz";
  const url = `${base}/cccc-${version}-${plat.target}${ext}`;

  const res = await fetch(url);
  if (!res.ok) throw new Error(`GET ${url} -> ${res.status}`);
  const data = new Uint8Array(await res.arrayBuffer());

  // verify sha256
  const digestBuf = await crypto.subtle.digest("SHA-256", data);
  const digest = [...new Uint8Array(digestBuf)].map((b) => b.toString(16).padStart(2, "0")).join("");
  if (digest !== sha.toLowerCase()) {
    throw new Error(`cccc checksum mismatch: expected ${sha}, got ${digest}`);
  }

  // extract (tar.gz on unix, zip on windows)
  const tmpDir = join(dir, ".tmp");
  mkdirSync(tmpDir, { recursive: true });
  const archivePath = join(tmpDir, `cccc${ext}`);
  await Bun.write(archivePath, data);
  const extract = isWin
    ? Bun.spawnSync(["powershell", "-NoProfile", "-Command", `Expand-Archive -Path '${archivePath}' -DestinationPath '${tmpDir}' -Force`])
    : Bun.spawnSync(["tar", "xzf", archivePath, "-C", tmpDir]);
  if (extract.exitCode !== 0) throw new Error("failed to extract cccc");
  const extracted = join(tmpDir, binName);
  if (!existsSync(extracted)) {
    const found = findBinary(tmpDir, binName);
    if (!found) throw new Error("cccc binary not found in release archive");
    mkdirSync(join(dir, "bin"), { recursive: true });
    await Bun.write(bin, Bun.file(found));
  } else {
    mkdirSync(join(dir, "bin"), { recursive: true });
    await Bun.write(bin, Bun.file(extracted));
  }
  rmSync(tmpDir, { recursive: true, force: true });
  if (!isWin) {
    const chmod = Bun.spawnSync(["chmod", "+x", bin]);
    if (chmod.exitCode !== 0) throw new Error("chmod failed");
  }
  return bin;
}

function findBinary(root: string, name: string): string | null {
  const entries = readdirSync(root, { withFileTypes: true });
  for (const e of entries) {
    const full = join(root, e.name);
    if (e.isFile() && e.name === name) return full;
    if (e.isDirectory()) {
      const found = findBinary(full, name);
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
  // An explicit override is honored even if the file is missing: the engine
  // will fail with a clear message instead of silently using another dotnet.
  if (envBin) return envBin;
  const exe = process.platform === "win32" ? "dotnet.exe" : "dotnet";
  const candidates = [
    ...(process.env.PATH ?? "").split(process.platform === "win32" ? ";" : ":").filter(Boolean).map((d) => join(d, exe)),
  ];
  for (const c of candidates) if (c && existsSync(c)) return c;
  const cached = join(cacheDir(), "dotnet", "latest", exe);
  return existsSync(cached) ? cached : null;
}

export async function hasDotnet(version = requiredDotnetVersion()): Promise<boolean> {
  const bin = resolveDotnetLocal();
  if (!bin) return false;
  let res;
  try {
    res = Bun.spawnSync([bin, "--version"], { cwd: process.cwd() });
  } catch {
    return false; // explicit override pointed at a missing binary
  }
  if (res.exitCode !== 0) return false;
  const v = res.stdout.toString().trim();
  return v.startsWith(version);
}

/** Install the .NET SDK via Microsoft's hash-pinned dotnet-install script. */
export async function installDotnet(): Promise<string> {
  const dir = join(cacheDir(), "dotnet", "latest");
  const exe = process.platform === "win32" ? "dotnet.exe" : "dotnet";
  const bin = join(dir, exe);
  if (existsSync(bin)) return bin;
  mkdirSync(dir, { recursive: true });

  if (process.platform === "win32") {
    const ps1 = "https://dot.net/v1/dotnet-install.ps1";
    const script = await (await fetch(ps1)).text();
    const scriptPath = join(dir, "dotnet-install.ps1");
    await Bun.write(scriptPath, script);
    const proc = Bun.spawnSync(
      ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath,
       "-Channel", requiredDotnetVersion(), "-InstallDir", dir, "-NoPath"],
      { cwd: dir, stdout: "inherit", stderr: "inherit" }
    );
    if (proc.exitCode !== 0) throw new Error("dotnet-install.ps1 failed");
    return bin;
  }

  const scriptUrl = "https://dot.net/v1/dotnet-install.sh";
  const script = await (await fetch(scriptUrl)).text();

  // verify the pinned hash before executing anything
  const digestBuf = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(script));
  const digest = [...new Uint8Array(digestBuf)].map((b) => b.toString(16).padStart(2, "0")).join("");
  if (digest !== DOTNET_INSTALL_SHA256) {
    throw new Error(
      `dotnet-install.sh hash mismatch (got ${digest.slice(0, 12)}…, expected ${DOTNET_INSTALL_SHA256.slice(0, 12)}). ` +
      "Refusing to execute. Update DOTNET_INSTALL_SHA256 if the script legitimately changed."
    );
  }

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

// ---------------------------------------------------------- manifest -----
interface Manifest {
  cccc?: string;
}

function manifestPath(): string {
  return join(cacheDir(), "manifest.json");
}

function readManifest(): Partial<Manifest> {
  try {
    return JSON.parse(readFileSync(manifestPath(), "utf-8"));
  } catch {
    return {};
  }
}

export async function writeManifest(m: Partial<Manifest>): Promise<void> {
  const next = { ...readManifest(), ...m };
  await Bun.write(manifestPath(), JSON.stringify(next, null, 2));
}

export function installedCcccVersion(): string | null {
  return readManifest().cccc ?? null;
}

/** Update cccc to the latest GitHub release, if a newer one exists. */
export async function updateCccc(): Promise<{ updated: boolean; version: string; bin: string }> {
  const latest = await latestCcccVersion();
  const current = installedCcccVersion() ?? CCCC_VERSION;
  if (latest === current) {
    return { updated: false, version: current, bin: resolveCcccLocal() ?? "" };
  }
  const bin = await installCccc(latest);
  return { updated: true, version: latest, bin };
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
