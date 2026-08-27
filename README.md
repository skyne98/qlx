# qlx

A Bun CLI that returns **three static source-only quality scores** for a
codebase. All scores are computed from the source as it sits today: no git
history, no defect tracking, no test run required.

| Score | Meaning | Engine |
|---|---|---|
| `COMPLEXITY` | % of functions with cyclomatic complexity ≤ threshold (default 10) | cccc (McCabe) |
| `COGNITIVE` | % of functions with cognitive complexity ≤ threshold (default 15) | cccc (SonarSource rules) |
| `DUPLICATION` | 100 − duplicated-lines density | jscpd |

Both engines are single, vendorable binaries.

## Install

```sh
bun add jscpd          # duplication engine (Rust binary, installs itself)
bun link               # makes `qlx` available on PATH
```

The complexity engine `cccc` is a Rust binary. Install it one of two ways:

```sh
cargo install cccc-cli                       # from source
./scripts/vendor-cccc.sh                     # or fetch a release binary into vendor/
```

If the binary is not on `PATH` but is vendored, set `QLX_CCCC_BIN=/path/to/cccc`.

## Usage

```sh
qlx                          # analyze the current directory
qlx ./src ./lib              # analyze specific paths
qlx ./src --json             # machine-readable output
qlx --cc-threshold 15 --cognitive-threshold 20
qlx --min-tokens 70 --min-lines 7   # tune duplication detection
qlx --ignore test --ignore generated
```

Sample output:

```
qlx — static source-only scores
analyzed 12 files, 84 functions

COMPLEXITY    92   cyclomatic <= 10: 77/84
COGNITIVE     88   cognitive  <= 15: 74/84
DUPLICATION   97   3% duplicated, 4 clones
```

## Language coverage

| .NET family | Complexity (cccc) | Duplication (jscpd) |
|---|---|---|
| TypeScript / JavaScript | ✅ | ✅ |
| Rust | ✅ | ✅ |
| Go | ✅ | ✅ |
| PHP | ✅ | ✅ |
| C# | ❌ | ✅ |
| VB.NET | ❌ | ✅ |
| Java, C/C++, Swift, Kotlin, Python, Ruby (+ many) | ❌ | ✅ |

When a file is not covered by the complexity engine, qlx does **not** drop it.
It reports the file, counts it in duplication, and prints the tool that can
measure it:

- **C#, Java, C/C++, Swift, Scala** → `lizard` (`pip install lizard`)
- **C#, VB.NET** → Roslyn Metrics (`Microsoft.CodeAnalysis.Metrics` /
  `Metrics.exe`); note this gives cyclomatic but not cognitive complexity.

## Language coverage

| Language family | Complexity + cognitive | Duplication |
|---|---|---|
| TypeScript / JavaScript | cccc | jscpd |
| Rust, Go, PHP | cccc | jscpd |
| **C (.c/.h)** | cccc | jscpd |
| **C++ (.cpp/.cc/.hpp)** | cccc C front-end, kept only when it parses cleanly | jscpd |
| **C#, VB.NET** | qlx-metrics (Roslyn, own engine) | jscpd |
| Java, Swift, Kotlin, Python, Ruby (+ many) | ❌ (lizard not wired) | jscpd |

## Engine semantics and validation

- **cccc pathway (TS/JS/Rust/Go/PHP)**: numbers come from the mature cccc
  engine, which implements SonarSource Cognitive Complexity rules.
- **.NET pathway**: qlx builds and runs its own Roslyn tool — a 1-to-1 port
  of cccc's engine with two documented extensions required for parity with
  the SonarSource .NET analyzers (`Node.Nesting` for folded lambdas/local
  functions, `Node.Goto` with a nesting bonus, and catch not counted as a
  McCabe point). Both metrics are **validated against SonarSource's own
  public metric helpers** over real code and a construct battery — see
  `tools/validate`.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | analysis completed |
| 1 | no supported source files found |
| 2 | unknown option or unknown engine command |
| 3 | cccc engine missing or failed |
| 4 | qlx-metrics (dotnet/roslyn) engine failed |

## The three scores

For each function reported by `cccc`:

```
complexity_score = 100 * (functions with cyclomatic <= cc-threshold) / total
cognitive_score  = 100 * (functions with cognitive  <= cognitive-threshold) / total
duplication_score = max(0, 100 - jscpd total duplication %)
```

`--json` also emits per-file rows, per-function offenders above either
threshold, thresholds used, and a `coverage` section listing files the
complexity engine could not read.

## Project layout

```
src/index.ts        CLI entry
src/files.ts        source discovery (ignores)
src/complexity.ts   cccc engine + coverage
src/jscpd.ts        jscpd engine
test/               integration + engine tests
testdata/           sample fixtures
scripts/vendor-cccc.sh
```

## Development

```sh
bun test
```
