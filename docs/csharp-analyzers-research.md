# Analyzers and linting for the seam rules (SEA-0001)

What would enforce WOR-0479's rule (anything called from outside a feature's scope goes through a mockable interface; `docs/csharp-standards.md`) and catch the wider class of problem behind it. Everything here was run on Darg's own code on 2026-12-13, on .NET SDK 10.0.404. **Nothing was enabled in the build**: every analyzer came in through a props file outside the project folders (`tools/perf/analyzer-trials/*.props`, chosen by `tools/perf/analyzer-trial.ps1 -Trial <name>`).

**Branches:** the card asked for a trial branch per candidate. A candidate here is one props file, so a branch each would differ by a single line; all trials are on `sea-0001`, each selected by name at run time.

## The short answer

1. **Keep `Microsoft.CodeAnalysis.BannedApiAnalyzers`** (already adopted by WOR-0479). It is the right core: it works on .NET 10, its analyzer time on Darg.Core is about a second, and it expresses "this API is the outside" exactly. It cannot say anything about *how* code is shaped, which is where the remaining gaps are.
2. **Add a small custom analyzer** (`SeamAnalyzers`, trialled here, 79 lines) for the two rules nothing off the shelf expresses: **SEAM001**, a static field or property a test can swap (31 sites today, 18 in Core and 13 in Desktop), and **SEAM002**, `new` of an adapter outside the composition root (0 sites today, because no adapter is marked yet). The built-in and third-party "visible static field" rules find 1 of the 31 (CA2211) to 10 (Sonar S2223). Follow-up: WOR-0485.
3. **Add architecture tests with ArchUnitNET** (not NetArchTest, which has had no release since 2021), starting with the one rule that is already clean: Darg.Core never depends on Darg.Desktop. Rules by feature needed features to have namespaces first, which they now have (WOR-0486): Darg.Core is `Darg.Core.Agents`, `Boards`, `Git`, `Planning`, `Platform`, `Projects`, `Remote` and `Sync`, and `ArchitectureTests` (Core tests) holds the layer rule, the feature-to-feature baseline (which may only shrink) and the adapter rule, all on one `Lazy<Architecture>`.
4. **Adopt the two test-side helpers**: `FakeTimeProvider` and `System.IO.Abstractions.TestingHelpers` (`MockFileSystem`). Both run on .NET 10; a contract test over `MockFileSystem` and the real `FileSystem` passed on the first run that compiled.
5. **Do not adopt** StyleCop.Analyzers (29,105 warnings), the whole of Meziantou (2,256), Sonar (1,180), `AnalysisMode=All` (2,311), or Roslynator (89, 83 of them one rule). Cherry-picking single rules from them is fine; the entries below say which are real.
6. **Do not use `-warnaserror` / `TreatWarningsAsErrors`.** Darg already has 18 compiler warnings, so a blanket switch fails the build today. Per-rule severity in `.editorconfig` (what WOR-0479 does) is the right tool.

## How it was measured, and what to distrust

- Commit `a1720a7` (before WOR-0479 landed), so the counts are the code **without** WOR-0479's own `BannedSymbols.txt`. The trial list (`tools/perf/analyzer-trials/BannedSymbols.txt`, 25 entries) is smaller than the adopted one, which finds 2,205 calls in 174 files; the trial found 1,608 (1,103 Core, 505 Desktop). The shape is the same.
- Each project was restored, then built twice with `--no-incremental`, the shared compiler server off; the whole sweep was run twice (4 builds per project per candidate). Warnings are the distinct compiler lines, counted by rule from `.shots/analyzer-trials/<trial>.json`, which the script writes.
- **Wall-clock build times are not usable on this machine.** Other agents were building and testing the whole time: the baseline Core build took 9.4 s to 160 s and the baseline Desktop build 34.5 s to 782 s across four runs. The table gives the best of four, which is the closest to the machine standing still, and every candidate's best sits inside the baseline's spread. The honest reading is "no candidate's cost is visible above the machine's noise", not "free". The compiler's own **analyzer execution time** (`/reportanalyzer`, CPU seconds summed over threads, so it can exceed wall time and is inflated on a busy machine) is the better number; I got it for three trials before the disk on D: stalled (a 5 s write) and I stopped the sweep. Those are in the table; the rest say "not measured".
- **Two mistakes in the harness were found and fixed**, because they would have produced wrong numbers: (1) the first version's restore silently failed, so the four package-based candidates that ran first (Meziantou, Roslynator, Sonar, StyleCop) built with no analyzer and reported the baseline's 2 and 16 warnings; they were re-run, and the table is from the re-run. (2) A root `.editorconfig` that WOR-0479 had written, uncommitted, in the main checkout was inherited by this worktree (worktrees live under it): the compiler was given `/analyzerconfig:<main checkout>\.editorconfig`. It holds only suggestion-level style and an RS0030 setting, so the counts are unaffected, but it is why these worktrees carried an untracked `root = true` file until WOR-0479's was committed. The `net-all` trial overlapped it for part of its first run and was re-run clean.
- **Not measured**: cost inside Visual Studio or Rider (design-time analysis), and a warm incremental build (an analyzer runs only when the project recompiles).

### Baseline

Darg.Core: 2 warnings (CS4014, CS8604). Darg.Desktop: 16 (AVLN5001 ×6, CS0618 ×4, CS9124 ×2, CS4014 ×2, CS0414, CS8602). Core is 156 files, 26,749 lines; Desktop 113 files, 23,440 lines. In the table, "added" is the candidate's count minus these.

## The candidates side by side

Build seconds are best of 4 (baseline: Core 9.4, Desktop 34.5). Analyzer seconds are the compiler's report, one run.

| Candidate | Version (published) | Works on .NET 10 | Added: Core / Desktop | Best build s: Core / Desktop | Analyzer s: Core / Desktop |
|---|---|---|---|---|---|
| BannedApiAnalyzers (trial list) | 5.6.0 (2026-07) | yes | 1,103 / 505 | 11.4 / 23.8 | 1.2 / 26.6 |
| SeamAnalyzers (custom) | n/a, 79 lines | yes | 18 / 13 | 6.9 / 55.6 | 0.9 / 4.6 |
| `EnforceCodeStyleInBuild` alone | SDK | yes | 0 / 0 | 21.2 / 83.9 | not measured |
| `AnalysisMode=Recommended` | SDK 10.0.404 | yes | 154 / 131 | 8.4 / 48.7 | not measured |
| `AnalysisMode=All` | SDK 10.0.404 | yes, one analyzer crashes | 1,398 / 913 | 13.0 / 32.6 | 83.6 / not measured |
| Meziantou.Analyzer | 3.0.354 (2026-12) | yes | 1,450 / 806 | 11.9 / 32.2 | not measured |
| Roslynator.Analyzers | 5.0.1 (2026-10) | yes | 40 / 49 | 4.7 / 21.6 | not measured |
| SonarAnalyzer.CSharp | 10.38.0.16364 (2026-12) | yes | 720 / 460 | 9.2 / 26.4 | not measured |
| StyleCop.Analyzers | 1.3.180 (2026-11) | yes | 10,152 / 18,953 | 14.7 / 36.3 | not measured |
| IDisposableAnalyzers | 4.0.8 (2024-06) | yes, no release for 18 months | 21 / 76 | 6.3 / 22.0 | not measured |
| NetArchTest.Rules | 1.3.2 (2021-05) | yes, unmaintained | n/a (a test) | n/a | n/a |
| ArchUnitNET | 0.13.5 (2026-10) | yes | n/a (a test) | n/a | n/a |
| Microsoft.Extensions.TimeProvider.Testing | 10.11.1 used, 11.1.0 current (2026-12) | yes (has a `net10.0` build) | n/a | n/a | n/a |
| TestableIO.System.IO.Abstractions.TestingHelpers | 23.1.1 (2026-12) | yes (has a `net10.0` build) | n/a | n/a | n/a |

The Desktop banned figure of 26.6 s against 4.6 s for the custom analyzer is CPU summed over threads on a machine with other builds running; take it as "more than Core, not alarming", not as a measurement.

"Works on .NET 10" means it loaded and ran on SDK 10.0.404 against these projects (Darg.Core targets `net10.0`, Darg.Desktop `net10.0-windows10.0.19041.0`); no analyzer reported a load failure (CS8032, CS8034). The one analyzer crash is under the built-ins below.

## One entry per candidate

### Microsoft.CodeAnalysis.BannedApiAnalyzers 5.6.0: the core, keep

**Catches**: any reference to a symbol listed in `BannedSymbols.txt`, as RS0030. A `T:` entry bans a type and every member and every use of it; `M:`, `P:` and `F:` ban one member by its documentation ID (an overload by its full signature). It sees `new Process()` (the constructor counts as a use of the type) and a type named only in a declaration (`HttpClient c = new HttpClient()` is two hits on one line).
**Misses**: how code is shaped. It cannot say "this class takes its clock in the constructor", cannot tell an adapter from a feature (that is `.editorconfig`'s job), and cannot see through a third-party library that calls the outside itself. It lists APIs, so a banned list is only as complete as its author: `Random.Shared`, `Guid.NewGuid()`, `Stopwatch` and `Console` are the outside too and are in neither list.
**Trial result** (25-entry list, a1720a7): 1,608 hits. By group: filesystem 1,035 (`File` 576, `Directory` 380, `FileInfo` 61, `DirectoryInfo` 18), clock 203, UI dispatcher 135 (`Dispatcher.UIThread`, Desktop only), file watchers 114, process starts 43, network 42, environment 36. So one `IFileSystem` adapter retires 64% of today's calls and one `TimeProvider` 13%. Hits concentrate: `ProjectData.cs` 65, `Board.cs` 51, `DargBranch.cs` 45, `SyncedFolder.cs` 45 in Core; `AgentsViewModel.cs` 71, `MainViewModel.cs` 45 in Desktop.
**Verified here** (Core, banned analyzer plus a root `.editorconfig` with RS0030 = error): a section for one file (`[src/Darg.Core/Board.cs]`) with `= none` removed all 51 of that file's errors and left 1,052 elsewhere; the same section with `= warning` left exactly 51 warnings in that file and the rest errors; a folder `.editorconfig` under `Adapters/` and the glob `[**/Adapters/**.cs]` both exempt an adapter file while a feature file beside it still failed. So WOR-0479's mechanism works. One refinement: **a baseline section set to `warning` is counted by the compiler; one set to `none` is invisible to it** (WOR-0479's script gets the count by re-running the build in survey mode instead, which works but costs a second full build of Desktop per check).

### The built-in .NET analyzers, `AnalysisLevel`, `AnalysisMode`, `EnforceCodeStyleInBuild`, `.editorconfig`

**Catches**: general quality (CA rules) and, with `EnforceCodeStyleInBuild`, the IDE style rules, at whatever severity `.editorconfig` gives.
**Seam relevance**: little. CA2211 (non-constant visible static field) finds 1 of the 31 swappable hooks, because it looks only at `public` fields and Darg's hooks are `internal` or properties. CA2000 (dispose) 9, CA1001 (type owns disposable fields) 11.
**Results**: `EnforceCodeStyleInBuild=true` alone adds **0** warnings, because the style options WOR-0479 wrote are all `:suggestion` (a suggestion is not printed by the command line). `AnalysisMode=Recommended` adds 154 and 131: mostly culture and performance, not seams (CA1305 112, CA1310 39, CA1826 30, CA1859 26, CA1822 20). `AnalysisMode=All` adds 1,398 and 913 (CA1062 623, CA2007 277, CA1031 236, CA1307 161, CA1002 159, CA1515 194, CA1308 88): almost all style or library-author rules that do not apply to an app.
**.NET 10**: the analyzers are the SDK's own and nothing needs installing. The `Microsoft.CodeAnalysis.NetAnalyzers` NuGet package (11.0.101) is for the .NET 11 SDK; do not reference it. **Under `AnalysisMode=All` one SDK analyzer crashes** on Darg.Core: `AD0001: DoNotPassDisposablesIntoUnawaitedTasksAnalyzer threw System.NullReferenceException`. It is a warning, not a failure, and another reason to stay off `All`.
**Recommendation**: keep the default mode. Raise individual rules to `warning` once they are worth their count (tables below).

### Meziantou.Analyzer 3.0.354

**Catches**: 200+ rules on API misuse (culture, string comparison, regex timeouts, `Task` misuse). It has no banned-API list of its own (MA0011 and MA0074 are about culture and string comparison, not the outside). MA0069 (non-constant static fields visible) fires once (Desktop).
**Added**: 1,450 / 806. MA0006 (use `string.Equals`) 642, MA0048 (file name must match type) 383, MA0004 (`ConfigureAwait`) 277, MA0009 (regex timeout) 220, MA0016 (collection abstraction) 187, MA0002 (comparer) 132, MA0011 (IFormatProvider) 103, MA0023 59, MA0134 (observe the task result) 44. Mostly taste or library rules; MA0134 is a real class (a task started and not awaited, as CS4014 finds).
**Verdict**: not as a pack. Take MA0134 and MA0069 by name if wanted.

### Roslynator.Analyzers 5.0.1

Most rules are off by default. With defaults on Darg it reports 89 warnings, **83 of them one rule** (RCS1075, an empty `catch`): a real class (swallowed exceptions) but not a seam one. Its formatting analyzers are a separate package and were not trialled.
**Verdict**: skip as a pack.

### SonarAnalyzer.CSharp 10.38

Added 720 / 460. The noise is S3358 nested ternaries (291), S108 empty block (231), S6444 regex timeout (148), S2486 swallowed exceptions (81), S3267 loop could use LINQ (60). Seam-adjacent finds: S2223 (non-constant static fields visible) 8 + 2, S4036 (a process started by a name searched in PATH) 12 + 2, S1075 (hard-coded URI) 9, S2696 (an instance method writes a static) 1 + 1.
**Verdict**: skip as a pack. S2223 duplicates SEAM001 for visible fields only.

### StyleCop.Analyzers 1.3.180

Layout and documentation conventions. Added **10,152 / 18,953** (SA1101 `this.` prefix 11,059, SA1503 braces 3,946, SA1400 access modifier 2,577). Nothing seam-related.
**Verdict**: no. The `.editorconfig` already settles taste at suggestion level.

### IDisposableAnalyzers 4.0.8

Disposal mistakes (a created `IDisposable` not disposed, a field owning one in a type that is not disposable). Added 21 / 76: IDISP004 36, IDISP003 17, IDISP006 15, IDISP025 12. Real defects, not taste, and they bear on the process and watcher adapters the standards will create (each wraps a `Process` or `FileSystemWatcher`). It ran without errors on .NET 10 but has had no release for 18 months: usable, watch it.
**Verdict**: adopt as a counted baseline once the first process and watcher adapters exist; the 97 hits today are in code that will move.

### NetArchTest.Rules 1.3.2 and ArchUnitNET 0.13.5: architecture tests

Both ran on the real assemblies on .NET 10 (a throwaway test project referencing Core and Desktop).

| | NetArchTest.Rules 1.3.2 | ArchUnitNET 0.13.5 |
|---|---|---|
| Last release | 2021-05 | 2026-10 |
| Load time (Core + Desktop) | 0.2 s | 18 s, once per test process |
| "Darg.Core has no dependency on Darg.Desktop" | pass (0.2 s) | pass (47 ms after the load) |
| Types depending on `System.IO.File` | 95 Core types (excluding `Pipes`) | 121 types in both assemblies |
| Granularity | type dependency (from IL) | type, member and method-call dependencies |

**Catches**: layer rules (A never references B), "only types in X depend on Y", naming rules. **Misses**: anything inside a method (it sees the dependency, not the line), and, today, **feature scope**: the namespace is the usual handle for a feature, and `Darg.Core` is one namespace for 156 files (Desktop has `ViewModels`, `Views` and the root). A rule "feature code never references an adapter" needs namespaces per feature or a marker attribute per type. Whether either library can see a static field's mutability was not tried.
**Recommendation**: ArchUnitNET. NetArchTest is quicker, but a library with no release in five years that reads IL with Mono.Cecil 0.11.3 is a risk with each new C# version, even though it worked here. Put the architecture in one fixture so the 18 s is paid once (`Lazy<Architecture>`).

### A small custom Roslyn analyzer: `SeamAnalyzers`

`tools/SeamAnalyzers/` (netstandard2.0, `Microsoft.CodeAnalysis.CSharp` 4.14, 79 lines). Two rules:

- **SEAM001**: a `static` field or property that is not `readonly` (or has a setter) and whose type is a delegate or interface, or any `static AsyncLocal<T>`. That is the `Reader`, `Capture`, `UseGit` / `UseGh` pattern as WOR-0479 describes it. **31 sites**. Core 18: `GitRunner.StandIn`, `GitHub.StandIn`, `SyncRound.StandIn`, `SettingsRepo.StandIn`, `PlanCommits.StandIn`, `DiskSpace.Reader`, `MachineLoad.Reader`, `MemoryCharge.Reader`, five `AgentStore` hooks (`BeforeAttempt`, `BeforeDelete`, `BeforeWrite`, `OnRead`, `OnTokens`), `ChildProcesses.Reading` and `StrayLooked`, `AgentSession.LeftBehind`, `AgentTimings.LogFile`, `InstalledCopy.ShortcutFolders`. Desktop 13: `Notifier.Capture` and `Notifier._opened`, five `MarkdownView` callbacks (`FindFile`, `IsCardPrefix`, `OpenAgent`, `OpenCard`, `OpenDoc`), `Dictation.SourceFactory` and `AfterLoad`, `AgentsViewModel.OpenInShell` and `DiskPaths`, `AgentViewModel.ResetClock`, `BoardViewModel.CategorySuggest`. Not all are test hooks: the `MarkdownView` ones are wired once at startup by `MainWindow`, which is also a static global and also better as a constructor parameter.
  The first version caught only 10 (fields of interface or delegate type): it missed every `static … { get; set; }` and every `AsyncLocal<string>`, which is how the real hooks are written. It was fixed and re-run. **The lesson is to list the variants of a hook before writing the rule** (field, property with setter, `AsyncLocal`, a `Use…()` method that sets one).
- **SEAM002**: `new` of a type marked `[Adapter]` anywhere but a type marked `[CompositionRoot]` (attributes matched by name, so each project defines its own empty ones). **0 sites today**, since nothing is marked. Verified on a probe: it fired on `new ProbeClock()` in a feature class and stayed silent in the root.

**Cost**: analyzer time 0.9 s (Core), 4.6 s (Desktop); it runs on symbols and object creations only.
**Maintenance**: a netstandard2.0 project with two package references; the Roslyn version must stay at or below the SDK's. About a day to productise (marker attributes, tests, baseline handling): WOR-0485.
**What it cannot say**: whether the interface is any good, or that a fake and a contract test exist.

### Test-side helpers

- **`Microsoft.Extensions.TimeProvider.Testing` (`FakeTimeProvider`)**: ran on .NET 10 (the package has a `net10.0` build; I used 10.11.1 to match the runtime, 11.1.0 is current). Verified: `Advance` fires a periodic `CreateTimer` the right number of times (10 in 5 minutes at 30 s), completes `Task.Delay(span, provider)` without waiting, and makes a "stale after 5 minutes" check testable in 3 ms. Adopt.
- **`TestableIO.System.IO.Abstractions` + `.TestingHelpers` 23.1.1 (`IFileSystem`, `MockFileSystem`)**: ran on .NET 10. Verified: a `Stamper(TimeProvider, IFileSystem)` seam tested with both fakes; and a **contract test** (a `[Theory]` over `MockFileSystem` and the real `FileSystem`: a missing file does not exist, write-then-read round-trips, reading a missing file throws `FileNotFoundException`) passed on both, so the shape WOR-0479 asks for works with this library. Adopt it as the filesystem fake instead of writing a `FakeNoteFiles` per feature; a feature's own narrow interface is still worth having where it wants a smaller surface than `IFileSystem`. **Not verified**: how `MockFileSystem` handles `FileSystemWatcher` (114 watcher hits, the next-largest group after the filesystem); check before promising a watcher fake.

### `dotnet format`, `-warnaserror`, a shared `Directory.Build.props`

- **`dotnet format whitespace --verify-no-changes`** runs in 4 s per project (19 s the first time) and fails on both: **331 places in 42 files** in Core and **416 in 38 files** in Desktop, so the code is not format-clean and the check needs a one-time format commit before it can gate anything. `dotnet format style --severity info` finds about 260 IDE issues in Core (IDE0305 collection initialiser 165, IDE0042 31, IDE0330 22) in 16 s and, in Desktop, IDE0305 141 and IDE0031 20 in 35 s; `dotnet format analyzers` finds about 210 in Core in 17 s (SYSLIB1045 `GeneratedRegex` 142, SYSLIB1054 30). None of it enforces a seam. **Verdict**: not part of this; a format commit and a whitespace check are a separate decision.
- **`-warnaserror` / `TreatWarningsAsErrors`** fails today on the baseline's own 2 + 16 warnings and would turn every baselined RS0030 into an error. `WarningsAsErrors` with rule IDs, or an `.editorconfig` severity, is the targeted form: use those.
- **A shared `Directory.Build.props`** is the one place for `AnalysisLevel`, `EnforceCodeStyleInBuild` and a `PackageReference` with `PrivateAssets=all`. WOR-0479 chose a root `banned-api.props` imported by Core and Desktop: the same idea, and it keeps the analyzer off the test projects, `Darg.Mobile` and `Darg.Android` (which are not covered, and have their own direct calls). A `Directory.Build.props` would apply to all of them at once, the trial analyzer project included; stay with the explicit import until a third project needs it.

## Which rules fail the build at once, which start as a counted baseline

### Fail at once (error, no baseline)

| Rule | Why it can |
|---|---|
| RS0030 in every file not in the baseline, and every new file | Already so (WOR-0479): the baseline lists files, so new code is held to zero. |
| SEAM002, `new` of an adapter outside the composition root | 0 hits today. Needs the two marker attributes first. |
| ArchUnitNET: Darg.Core never depends on Darg.Desktop | 0 violations today; one test. |
| Any rule at 0 today that you want held there | A rule absent from every `byRule` table in `.shots/analyzer-trials/*.json` has no hits now and can go straight to error. |

### Counted baseline (a warning per file with a ceiling that can only fall)

| Rule | Count now | Notes |
|---|---|---|
| RS0030 in baselined files | 2,205 calls in 174 files (WOR-0479's list) | Done. Prefer `warning` to `none` in a baseline section so the compiler counts it. |
| SEAM001, a static hook a test swaps | 31 (Core 18, Desktop 13) | Generalise `tools/banned-baseline.ps1` to take a rule ID (WOR-0485). |
| IDISP004, IDISP003, IDISP006 | 36, 17, 15 | After the first process and watcher adapters exist. |
| CS4014 / MA0134, a task started and not awaited | 2 + 1 / 44 | Real, but not a seam rule. Optional. |

**Not adopted:** StyleCop (29,105), the Meziantou pack (2,256), the Sonar pack (1,180), `AnalysisMode=All` (2,311), the Roslynator pack (89). Take a single rule from them by name if it earns it.

## Which of WOR-0479's rules still have no automatic check

| WOR-0479 rule | Checked by | Gap |
|---|---|---|
| Feature code never calls Process.Start, File.*, Directory.*, DateTime.Now, Environment.*, `new HttpClient` | RS0030 error + baseline (done) | Only the symbols listed; `Random`, `Guid.NewGuid`, `Stopwatch`, `Console` are not. |
| Time is `TimeProvider` | RS0030 on the clock and timers (done) | `Stopwatch.GetTimestamp` and `Stopwatch.StartNew` are not banned. |
| A static mutable hook a test swaps is a missing interface | **Nothing** | SEAM001 would (31 sites). Built-ins find 1. |
| Features take the outside as constructor-injected interfaces | **Nothing** | Not checkable as such. SEAM002 and RS0030 together mean a feature can neither construct an adapter nor call the outside, so a constructor parameter is the only way left to get one. |
| Each interface has one real adapter, a fake and a contract test | **Nothing** | A reflection test over a marker attribute (every marked interface has an abstract contract test class with two subclasses) is about 30 lines and needs no library. Not tried. |
| Each behaviour is tested once, at the level that owns it | **Nothing** | Review only. No tool measures whether a window test repeats a feature test. |
| The composition root builds the real adapters; nothing else uses `new` on one | **Nothing** | SEAM002 (needs the markers), or an ArchUnitNET rule "only the root depends on adapter types" (needs adapters findable by marker, since folder and namespace do not match here). |
| Any other feature's internals | `ArchitectureTests.A_feature_uses_another_feature_only_as_the_baseline_allows` (WOR-0486) | A feature reaching another feature's types fails unless the edge is in `Allowed`; an edge nothing uses fails too, so the baseline only goes down. `internal` stops at the assembly, and Core is one assembly, so the namespace is the scope. |
| An adapter is the only place the outside is touched | `.editorconfig` exempts `Adapters/`, nothing checks the adapter holds no logic | Not automatable. |

## Rule-by-rule triage (WOR-0487)

The packs above were judged as packs. This is every rule that fired, one decision each, in one file: **`src/analyzer-rules.tsv`** (rule, pack, decision, hits in Core and Desktop, reason). 216 rules fired on 2026-12-13 at 77df11f (`RS0030` and the compiler's own CS and AVLN warnings left out): **9 keep as error, 26 keep as counted baseline, 181 off**.

- **error**: a defect class with few hits. Fix the hits, then hold at zero (18 hits across 9 rules).
- **baseline**: a real class with too many hits to fix in one go. A counted ceiling that may only fall, as `tools/banned-baseline.ps1` does for RS0030 (419 hits across 26 rules).
- **off**: set to `none` in the root `.editorconfig` between the `analyzer-rules-off` markers (34799 hits across 181 rules, most of them StyleCop's). The reasons are in the list; the common ones are taste, a library-author rule, a duplicate of a kept rule (CA1305 over MA0011, RCS1075 over S2486 and S108, SEAM001 over the visible-static rules MA0069, S2223 and CA2211), or a false positive on how Darg is written (S2681 on `try { a; return; }`, S2190 on a thread loop, MA0022 and S4586 on a deliberately nullable `Task`).

Nothing is switched on in the build by this card: turning a kept rule on is WOR-0488 (the counted baseline for any rule, and the kept packs by name) and WOR-0489 (burning the baselines down). Two scripts keep the list honest: `pwsh -File tools/analyzer-rules.ps1 -Check` (run by `tools/test.ps1`) fails when the list and the `.editorconfig` block disagree or a row has no decision or reason, and `pwsh -File tools/perf/analyzer-counts.ps1` recounts hits from a sweep (`analyzer-trial.ps1 -Runs 1` for each of `stylecop meziantou sonar roslynator idisposable net-all`) against the list; its `-Write` updates the counts.

**How it was read.** Each pack was built over Darg.Core and Darg.Desktop (`analyzer-trial.ps1` now also writes every distinct diagnostic to `.shots/analyzer-trials/<trial>-<project>.diag.txt`), grouped by rule, and the source line of at least two hits was read for every rule I kept or doubted. The pure layout and naming rules (all of StyleCop, and the CA and SA naming and ordering ones) were judged from their message and counts, not by reading hits. I did not read every hit of any rule, so "real" in a reason means the samples read were. Counts differ a little from the table above because that sweep was at a1720a7; this one is 77df11f with WOR-0479 landed.

**Keep as error** (fix the hits, then zero):

| Rule | Pack | Core / Desktop | Hits | Why |
|---|---|---|---|---|
| S1481 | Sonar | 3 / 4 | 7 | Unused local (var n pattern, an unused deconstructed name): trivially fixed, 7 sites, fix then hold at zero |
| MA0054 | Meziantou | 2 / 0 | 2 | Exception rethrown without the inner exception (Plugins.cs:29,138): loses the cause, 2 sites, fix then hold at zero |
| S1144 | Sonar | 2 / 0 | 2 | Unused private method (Mistakes.Safe, Reports.Safe): dead code, 2 sites, delete then hold at zero |
| S2178 | Sonar | 2 / 0 | 2 | Non-short-circuit | where || was meant (ChildProcesses.cs:315, Markdown.cs:260): fix or comment, then hold at zero |
| CA1849 | AnalysisMode=All | 0 / 1 | 1 | Task.Result blocks (AutoSync.cs:276): Darg keeps the UI thread free, 1 site, fix then hold at zero |
| CA2101 | AnalysisMode=All | 1 / 0 | 1 | P/Invoke string marshalling unspecified: 1 site, add CharSet or MarshalAs then hold at zero |
| IDISP002 | IDisposableAnalyzers | 0 / 1 | 1 | A disposable member never disposed (BoardViewModel._allRow): a single real leak, fix then hold at zero |
| IDISP016 | IDisposableAnalyzers | 0 / 1 | 1 | Use of a disposed instance (MainViewModel.ProjectFile.cs:58): a certain defect, 1 site, fix then hold at zero |
| MA0021 | Meziantou | 0 / 1 | 1 | string.GetHashCode is randomised per run, so NotesViewModel's note tilt changes every start: a real defect, 1 site, fix then hold at zero |

**Keep as counted baseline** (may only go down):

| Rule | Pack | Core / Desktop | Hits | Why |
|---|---|---|---|---|
| CA1305 | AnalysisMode=All | 70 / 44 | 114 | Culture-sensitive ToString and parse of numbers and dates: files that sync between machines can change with the locale, so count down |
| RCS1075 | Roslynator | 40 / 44 | 84 | Empty catch of Exception: swallowed errors, 84 sites; the best-effort style is deliberate, so ratchet only |
| CA1310 | AnalysisMode=All | 30 / 9 | 39 | string.StartsWith(string) and EndsWith are culture-sensitive, a real behaviour and speed difference: count down |
| CA5392 | AnalysisMode=All | 33 / 3 | 36 | P/Invoke without DefaultDllImportSearchPaths (36): one assembly-level attribute probably clears all, then it can be an error |
| IDISP004 | IDisposableAnalyzers | 10 / 26 | 36 | A created IDisposable ignored (new StreamReader(s).ReadToEnd(), Process.Start result dropped): real leaks, 36 sites, count down as adapters absorb them |
| IDISP003 | IDisposableAnalyzers | 2 / 15 | 17 | Disposable field reassigned without disposing the old one (Agent._group, Haiku's process): real leak class, fix with the process adapters |
| IDISP006 | IDisposableAnalyzers | 0 / 15 | 15 | A type owns a disposable field (Timer, FileSystemWatcher) but does not implement IDisposable: real, and the watcher adapters will fix most |
| CA1001 | AnalysisMode=All | 0 / 11 | 11 | A type owns disposable fields but is not IDisposable (App, view models): real, same class as IDISP006 |
| CA2000 | AnalysisMode=All | 4 / 5 | 9 | An object created and not disposed on every path (Process, TcpListener): real, overlaps IDISP001, 9 sites |
| S6580 | Sonar | 8 / 0 | 8 | Date and time parsed without a culture: files that sync between machines, 8 sites |
| CA2213 | AnalysisMode=All | 5 / 1 | 6 | Disposable field never disposed (Agent._outbox, Artifacts._stop): real, same class as IDISP006 |
| CA1806 | AnalysisMode=All | 4 / 1 | 5 | Return code of a P/Invoke ignored (MachineLoad's PdhAddEnglishCounter): real; the TryParse hits in it are deliberate |
| CA2008 | AnalysisMode=All | 0 / 5 | 5 | Task.Run/ContinueWith without a TaskScheduler: runs on whatever scheduler is current, a real gotcha in the UI code, 5 sites |
| IDISP001 | IDisposableAnalyzers | 4 / 1 | 5 | A created IDisposable never disposed (TcpListener in Artifacts, a Process in Haiku): real handle leaks, but several sit in code that moves into adapters, so count them down |
| S3168 | Sonar | 0 / 5 | 5 | async void returning no Task: an exception there ends the process, 5 sites in Desktop to read by hand |
| S1172 | Sonar | 3 / 1 | 4 | Unused parameter: some are required by a signature, 4 sites to read by hand |
| IDISP007 | IDisposableAnalyzers | 3 / 0 | 3 | Disposing something injected or not owned (Agent.cs, Remote.cs): ownership confusion worth settling, 3 sites |
| IDISP009 | IDisposableAnalyzers | 0 / 3 | 3 | IDisposable interface missing on a type that disposes members: real, 3 sites in Desktop view models |
| S2953 | Sonar | 0 / 3 | 3 | Dispose method on a type that does not implement IDisposable (ArtifactsViewModel, DocsViewModel): callers cannot use it, 3 sites |
| S4487 | Sonar | 0 / 3 | 3 | Unread private field (App._perfTimer, a held reference): to read by hand, 3 sites |
| IDISP008 | IDisposableAnalyzers | 2 / 0 | 2 | A member assigned both an injected and a created disposable (Agent._proc, Remote._cert): ownership confusion, 2 sites |
| S1854 | Sonar | 0 / 2 | 2 | Useless assignment (a discard, a local named early): 2 sites to read by hand |
| CA2025 | AnalysisMode=All | 1 / 0 | 1 | A task using a disposable may outlive it (SyncRound.cs:823): needs reading by hand, 1 site |
| S1871 | Sonar | 1 / 0 | 1 | Two branches with the same body (BoardJsonMerge.cs:113): may hide a bug, 1 site |
| S2930 | Sonar | 0 / 1 | 1 | CancellationTokenSource never disposed (MainViewModel._worktreeClear): real, same class as IDISP |
| S4275 | Sonar | 0 / 1 | 1 | Property getter that does not use its backing field: 1 site, may be a real bug |

Worth acting on from the reading, none fixed here: `NotesViewModel` seeds each note's tilt from `string.GetHashCode` (MA0021), which changes on every start; `MainViewModel.ProjectFile.cs:58` uses a disposed watcher (IDISP016); `AutoSync.cs:276` blocks on `Task.Result` (CA1849); `Plugins.cs` rethrows without the inner exception (MA0054); one assembly-level `DefaultDllImportSearchPaths` attribute would probably clear CA5392's 36 hits.
## Burning the baselines down (WOR-0489)

Started 2026-12-14. Only the rules WOR-0488 put into the build are counted today: RS0030 and IDISP003, IDISP004, IDISP006. The other kept rules in the triage above are not switched on yet (no baseline file names them), so there is nothing to burn down for them until they are.

| Rule | Before | After | What was done |
|---|---|---|---|
| IDISP004 | 22 baseline lines, 42 hits | **0** | A dropped `Process.Start` result is disposed (`?.Dispose()`, 23 sites); `StreamReader`, `SslStream`'s inner stream and `HttpClient` are now `using`; the two static `HttpClient`s own a handler made by a helper; Avalonia's `AddClassHandler` subscriptions (app-lifetime) are kept in a list; `DispatcherTimer.RunOnce` results are kept and disposed before the next. |
| IDISP003 | 11 baseline lines, 19 hits | **0** | Watchers, timers, the old process group, the last-open saver and the picture a view shows are disposed before being replaced; the enlarged decision picture is now owned by one setter (`SetEnlarged`) that disposes what it read itself and never the box's copy; one shared hand cursor instead of one per link. |
| IDISP006 | 16 hits | **0** | `App`, `OpenFile` and `CodeView` dispose what they own. `MainViewModel`, `MainWindow`, `ProjectViewModel`, `AgentsViewModel`, `ArtifactsViewModel`, `DocsViewModel`, `NotesViewModel` and `PreviewViewModel` are now `IDisposable` (their `Close` and `Unhook` call `Dispose`). `MainViewModel.Selected` is set through `SetProperty` so the analyzer does not take each `Selected = project` for an owner replacing what it owned (it gave 15 IDISP003 hits). The per-agent one-second phase timer became one shared `PhaseClock` that runs only while an agent is mid-turn: making `AgentViewModel` disposable gave 18 new hits on code that must not dispose. |
| RS0030 | 2,198 | 2,191 | Unchanged work: the perf timer now comes from `TimeProvider`. |

Final counts for the counted rules: IDISP003 0, IDISP004 0, IDISP006 0, RS0030 and SEAM001 together 1,267 hits in 113 files at the rebase onto `android` on 2026-12-15 (they are lowered by the seam cards, not this one; IDISP has no section in `src/.editorconfig` and is an error in the root one). RS0030 and the other kept rules of the triage are not burnt down by this card: see the follow-ups WOR-0514 to WOR-0520 (WOR-0514, the IDISP006 one, was done here instead).

## The remaining disposal rules (WOR-0518)

Counted 2026-12-15 on `android` after WOR-0489 (survey build, `tools/banned-baseline.ps1`): the triage's counts had moved with the code, 31 hits in all (IDISP001 5, IDISP007 6, IDISP008 3, CA1001 3, CA2000 9, CA2213 6; IDISP009, S2953 and S2930 already 0, since the IDISP006 work made the view models `IDisposable`). All nine are now errors with no baseline.

| Rule | Hits | After | What was done |
|---|---|---|---|
| IDISP001 | 5 | **0** | `HttpListener` and `TcpListener` in the adapters are made in a try that lets go of them unless the host or listener took them (`l = null` once handed over); `SessionCarry`'s tail buffer is a `using`; `FastRefusal.Connect`'s socket does the same; `PictureInput` disposes the clipboard's bitmap after attaching it; `SyncLock.Take` returns the lock it got, which is the caller's. |
| IDISP007 | 6 | **0** | `AgentSession.Relaunch` replaces the session's own process (it reads `_proc` instead of being handed it); `SpareSession` starts its session itself and so owns it (it is `IAsyncDisposable`); `AutoSync`'s `Target` lets go of its own watcher (`Target.Unwatch`); `CodeViewModel.Close` disposes the tab it holds, not the argument. Three stay with a `#pragma` and the reason (the object is handed to something that owns and closes it: `TcpRemoteListening.Connection`, `RemoteServer.Serve` and the HTTP listener's host). |
| IDISP008 | 3 | **0** | `RemoteServer` loads its certificate itself and owns it (a failed listen disposes it, the retry loads it again); the card panel reads the enlarged picture inside `SetEnlarged` from a file path, and the box's copy is a separate field it never disposes. |
| CA1001 | 3 | **0** | `BackgroundRead<T>`, `GitHubViewModel` and `WorktreeTending` are `IDisposable`, disposed by their owners (`AgentsViewModel`, `ArtifactsViewModel`, `NotesViewModel`, `MascotViewModel`, `MainViewModel`'s close). `CardEditor` is `IDisposable` too (it owns the enlarged picture) and `BoardViewModel.Editor` disposes the one it replaces, set through `SetProperty` as `MainViewModel.Selected` is. |
| CA2000 | 9 | **0** | Listeners, sockets, `BoardViewModel` rows, `PictureAttachments.Attach` (`Open` returns the bitmap) and `ConsolesView`'s removed terminal. Documented `#pragma`s (four, with `SyncLock.Take`'s IDISP001) where the analyzer can't see ownership move: the two static `HttpClient`s' handler, the socket handed to a `NetworkStream`, and `SyncLock.Take`'s return. |
| CA2213 | 6 | **0** | `AgentSession` disposes its outbox and `RemoteServer`, `ArtifactServer` and `PushClient` their stop sources and listener (`PushClient` keeps the token it took, so a call running as it is disposed still reads a cancelled one); `BoardViewModel` disposes its All row. |
| IDISP009, S2953, S2930 | 0 | **0** | Nothing to fix; held at zero. |

How they are held: IDISP001 to IDISP009 and the SDK's CA1001, CA2000 and CA2213 are errors in the root `.editorconfig` (the CA ones for `src/Darg.Core` and `src/Darg.Desktop` only, since the tests and phone projects don't take the analyzers). Sonar's S2953 and S2930 are errors there too, but SonarAnalyzer.CSharp is only added to the survey build (`BannedApiSurvey`, `banned-api.props`): in a normal build it would add about 2,000 warnings from its other rules, and `AnalysisMode`-style category switches don't work for it (its categories have spaces). So those two are held by the counted baseline check, which fails on any hit.

Final counts: IDISP001, IDISP003, IDISP004, IDISP006, IDISP007, IDISP008, IDISP009, CA1001, CA2000, CA2213, S2953 and S2930 all **0**. RS0030 and SEAM001 together 1,090 hits in 106 files (after the rebase onto `android`) (RS0030 for `Tools.cs` went 13 to 12 with this work).
## The last two counted rules, and the final counts (WOR-0528)

Done 2026-12-16. WOR-0528 listed 23 rules marked baseline in `src/analyzer-rules.tsv`. By the time it was worked, other cards had taken 21 of them on `android`: CA1305, CA1310 and S6580 (WOR-0516), RCS1075 (WOR-0520), CA2008, CA2025, S3168, S1172, S4487, S1854, S1871 and S4275 (WOR-0519), and CA1001, CA2000, CA2213, IDISP001, IDISP007, IDISP008, IDISP009, S2953 and S2930 (WOR-0518). This card did the other two:

| Rule | Before | After | What was done |
|---|---|---|---|
| CA5392 | 36 | **0** | One assembly attribute per project (`src/Darg.Core/AssemblyInfo.cs`, `src/Darg.Desktop/AssemblyInfo.cs`): `DefaultDllImportSearchPaths(System32)`, since every P/Invoke is a Windows system library. |
| CA1806 | 5 | **0** | `MachineLoad` keeps no counter handle when `PdhAddEnglishCounterW` fails, `CloseWitness.Front` returns null when `GetWindowThreadProcessId` gives no thread, `Repo.ParseStatus` takes ahead and behind as 0 when they don't parse. |

Final counts, 2026-12-16: every one of the 23 rules is **0** in Core and Desktop, none has a baseline section in `src/.editorconfig`, and all are `error` in the root `.editorconfig` (CA5392 and CA1806, like the other SDK rules, for `src/Darg.Core` and `src/Darg.Desktop` only). `src/analyzer-rules.tsv` has no row left marked baseline.
## Final counts after the burn-down (WOR-0489, checked 2026-12-16)

`tools/banned-baseline.ps1 -Check` on `android` at b7417d4: **1,090 hits in 106 files**, all of them two rules:

| Rule | Hits | Where |
|---|---|---|
| RS0030 (an outside call a feature makes directly) | 1,074 | 105 files, sections in `src/.editorconfig` |
| SEAM001 (a static hook a test swaps) | 16 | `Agent` 1 (`LeftBehind`), `AgentStore` 5 (`OnRead`, `BeforeWrite`, `BeforeDelete`, `OnTokens`, `BeforeAttempt`), `AgentTimings` 1 (`LogFile`), `CardWait` 1 (`ShortcutFolders`), `AgentsViewModel` 1 (`ResetClock`), `BoardViewModel.States` 1 (`CategorySuggest`), `MarkdownView` 6 |

The check's rule list ("counted baseline holds: 1090 hits ... (RS0030, IDISP001, ...)") is the set of rules it counts, not the rules that have hits: tallying the # count lines in src/.editorconfig gives RS0030 1,074 in 105 files and SEAM001 16 in 7 files, and no other rule.

Every other rule the triage kept (the nine errors and the 26 counted ones: CA1305, RCS1075, CA1310, CA5392, IDISP001 to IDISP009, CA1001, CA2000, S6580, CA2213, CA1806, CA2008, S3168, S1172, S2953, S4487, S1854, CA2025, S1871, S2930, S4275) is **0** with no baseline section and is an error. The baseline file is not empty because RS0030 and SEAM001 are the seam migration itself (an interface per outside thing, with the callers moved), not analyzer clean-up: they are lowered by the seam cards, and the two rules can be plain errors only when those finish. Philip rescoped WOR-0489 on 2026-12-17 to the analyzer rules (done); RS0030 and SEAM001 are follow-ups WOR-0545 and WOR-0544.

## Follow-ups made from this card

- WOR-0544 (done): the 16 SEAM001 static hooks are interfaces handed in, and SEAM001 has no baseline section: `AgentSession.IsLeftBehind` is a pure method and a test widens it by wrapping its launcher (`IAgentProcess.WatchLeftovers` takes the predicate); `AgentStore`'s five hooks are an `IAgentStoreProbe` handed to the calls it watches (`DesktopSeams.StoreProbe` for the app's, `StoreCache`'s constructor for reads, `ProjectData.Migrate` for its deletes); `AgentTimings` takes its log file in the constructor (`DesktopSeams.AgentsLog`); the install places are an `InstalledPlaces` record (`DesktopSeams.Installed`); `ResetClock` is `DesktopSeams.Clock`, which a test moves with `DargApp.Clock.Shift`; `CategorySuggest` is `IStoryGuess` (`DesktopSeams.StoryGuess`); the six `MarkdownView` callbacks are one `IMarkdownLinks`, an inherited attached property the window sets. SEAM001 is 0 and a plain error; RS0030 is 1,072 after it (`AgentsViewModel` 79 to 78, `AgentTimings` 1 less).
- WOR-0545: burn RS0030's 1,074 hits down to zero. Progress: `LastProject.cs` (21 hits) moved onto `IFileStore` and `TimeProvider` and left the baseline whole; the rest, and the removal of the RS0030 sections, continue on WOR-0546.

- WOR-0485: put SEAM001 and SEAM002 into the build with a counted baseline.
- WOR-0487: this triage; WOR-0488 and WOR-0489 turn the kept rules on and burn them down.
- WOR-0486 (done): each Darg.Core feature has its own namespace; the architecture tests are in `tests/Darg.Core.Tests/ArchitectureTests.cs`.

## Reproduce

```powershell
pwsh -NoProfile -File tools/perf/analyzer-trial.ps1 -Trial banned
```
Trials: `baseline custom net-default-style net-recommended net-all meziantou roslynator sonar stylecop idisposable`. Output is `.shots/analyzer-trials/<trial>.json` (builds, runs, by rule, by banned symbol, top files) and the build log. `custom` needs `dotnet build tools/perf/tools/SeamAnalyzers -c Release` first. If a parent folder has an `.editorconfig`, it is read too. On a branch that already carries WOR-0479's `banned-api.props`, the `banned` trial adds a second copy of the analyzer: use `baseline` there.

The architecture-test and fake-helper probes are `tests/SeamTrial` (not in Darg.sln): `dotnet test tests/SeamTrial` runs all nine, about 20 s of test time after a build.
- WOR-0546: AutoSync.cs (6 to 2, the UI dispatcher through IUiThread) and TokenBreakdownViewModel.cs (cleared; its clock argument was also never used, now it is) came off the baseline beside WOR-0545's four clock files. Baseline now 1,033 hits in 91 files. The rest continues on WOR-0550.
- WOR-0546 (continued): MiddleScroll.cs takes an IUiThread (the middle-click handler post) and AgentsViewModel.Worktrees.cs asks the instance's IFileStore whether a repo folder exists; both came off the baseline. RS0030 now 1,023 hits in 85 files (with WOR-0545's own slices); the sections remain until it reaches 0.

### RS0030 count log

- WOR-0550: 1033 to 1018 hits (93 to 91 files). Log files (LogKeep, PerfLog, StallWatch, AgentTimings) write through `IFileStore` (new `AppendAllText`, contract-tested). Not zero yet; the final count is recorded when the baseline reaches it.
- WOR-0546 (round 2): SettingsSync.cs takes the IFileStore for the settings read and BoardViewModel.Reading.cs retries a missed stamp on the UI timers seam; both came off the baseline. Count after this slice: 997 hits in 80 files; the RS0030 sections stay until it reaches 0 (WOR-0545, WOR-0550 and WOR-0553 and the follow-ups carry the rest).
- WOR-0553: sync history, SyncNow, the plan start and SpareSession's key files go through `IFileStore`. Not zero: the RS0030 sections stay until the other slices reach 0, and the final count is recorded then.
- WOR-0546 (round 3): AutoSync.cs cleared: its timings read the DARG_SYNC_* variables through the instance's IEnvironment (MainViewModel makes the AutoSync once Env is set) and its folder check asks the IFileStore. Count after this slice: 992 hits in 78 files; the RS0030 sections stay until it reaches 0.
- WOR-0553 (round 3): Program.cs's crash log, \Copies.Exempt\, \QaWorktrees.Clear\ and \MainViewModel.Push\'s phone line go through \IFileStore\ / the clock; \IFileStore.DeleteTree\ joined (disk adapter, memory fake, contract test). Count after this slice: 984 hits in 76 files; the RS0030 sections stay until it reaches 0. The biggest left are \AgentsViewModel\ (77), \ProjectData\ (63), \DargBranch\ (45), \SyncedFolder\ (39), \SessionCarry\ (35), \MascotViewModel\ (35) and \AgentWorktrees\ (34); by symbol: File 326, Directory 244, DispatcherTimer 93, Process 71, DateTime.Now 58, ProcessStartInfo 45, Dispatcher.UIThread 41.
- WOR-0553 (round 3): Program.cs's crash log, \Copies.Exempt\, \QaWorktrees.Clear\ and \MainViewModel.Push\'s phone line go through \IFileStore\ / the clock; \IFileStore.DeleteTree\ joined (disk adapter, memory fake, contract test). Count after this slice, with WOR-0545's: 965 hits in 74 files; the RS0030 sections stay until it reaches 0. The biggest left are \AgentsViewModel\ (77), \ProjectData\ (63), \DargBranch\ (45), \SyncedFolder\ (39), \SessionCarry\ (35), \MascotViewModel\ (35) and \AgentWorktrees\ (34); by symbol: File 326, Directory 244, DispatcherTimer 93, Process 71, DateTime.Now 58, ProcessStartInfo 45, Dispatcher.UIThread 41.
- WOR-0550 (first slice): the installed-copy lookup (InstalledPlaces / InstalledCopy in CardWait.cs) takes IFileStore and IEnvironment (which gained LocalAppDataFolder, ProgramsFolder, DesktopFolder); 15 hits came off. Count after this slice: 950 hits in 73 files (on top of the slices already merged). Not zero: the RS0030 sections stay, and the final count is recorded when the baseline reaches 0.
- WOR-0550 (round 2): the baseline stands at 950 hits in 73 files, not 0; the rest is carried by WOR-0556 (last hits to zero, largest files first), with WOR-0545 and WOR-0553 working the same baseline in parallel. Separately, `BoardStore.EnsureAttentionColumn` no longer writes its marker into a board in a synced .darg that already has the column: each machine's first read changed board.json and the next sync kept both sides as a conflict (the five `AutoSyncCardTests` failures, which also failed on the base commit).
- WOR-0553 (another slice): the running Darg copies are listed through IProcessStarter.PathsOf (Copies.OthersRunning, InstalledRebuild.InUse), and Machines.This reads and writes its machine-id through IFileStore; 7 hits came off. Count after this slice: 943 hits in 72 files. Not zero: the RS0030 sections stay, and the final count is recorded when the baseline reaches 0.
- WOR-0545 (round 3): the self-update path (Updater, InstalledRebuild, RestartViewModel) goes through IFileStore, IEnvironment, TimeProvider and IProcessStarter; IFileStore gained Copy(from, to, overwrite), TryLock(file) (an exclusive lock file, gone when released) and IsHeld(file) (disk adapter, memory fake, contract tests). Updater.cs and InstalledRebuild.cs left the baseline; RestartViewModel went 14 to 9 (its Environment.GetCommandLineArgs and the UI-thread timer are left). The baseline stands at 903 hits in 70 files, not 0, so this card stays open.
- WOR-0560 (first slice): SyncLock takes an IFileStore (two new calls, TryCreateNew for the exclusive create and ReadAllTextShared for a read past a held handle) and an IProcessProbe (new: the current id and whether a pid is alive with its start time; SystemProcessProbe is its adapter, FakeProcessProbe the fake, ProcessProbeContract runs both), so the lock's taking over, liveness and release are tested without a process or a disk (SyncLockSeamTests). Callers pass nothing: SyncLockSeams (an adapter) supplies the real two, as DiskProjectData does for IsSynced. The count after this slice is in src/.editorconfig; WOR-0556 carries the rest.
- WOR-0556 (first slice): DecisionReport.cs and RunningAgents.cs cleared, and SyncedProjects.cs's file calls (Read, Write, WriteLater, DropRemoved, Build) and ReportsViewModel's folder calls go through IFileStore, which each now takes. 950 down to 916 counted hits (the baseline total, every rule). Not zero: the RS0030 sections stay; the biggest left are AgentsViewModel (77), ProjectData (63), DargBranch (45), SyncedFolder (39), SessionCarry (35), MascotViewModel (35) and AgentWorktrees (34). The card's 997 was out of date by then (950 at its start).
- WOR-0546 (round 4): UsageViewModel.cs and WorktreeTending.cs take an IUiThread (the UI dispatcher posts) and came off the baseline. Baseline after this slice: 847 hits in 67 files; the RS0030 sections stay until it reaches 0.
- WOR-0546 (round 4): UsageViewModel.cs, WorktreeTending.cs, StickToBottom.cs (all post through IUiThread) and Program.cs (the crash-log write goes through IFileStore and the seams' clock) came off the baseline; App.axaml.cs's crash log and perf timer use the seams too. Baseline after this slice: 766 hits in 63 files, not 0: the RS0030 sections stay, and the final count is recorded when the baseline reaches 0 (WOR-0556 and its blockers carry the rest).
- WOR-0560 (round 2): Machine.cs, TokenUse.cs and WorkTimer.cs cleared (UsageMeter.cs went the same way on WOR-0553 at the same time). Machines.RunningOn/RunningOnMark.Of and TokenBreakdown.Report take an optional TimeProvider, TokenTally.CostState reads through IFileStore.ReadAllTextShared, UsageMeter.Attach and WorkTimer take the IFileStore (Save is a temp write plus move through it). Baseline count is regenerated after rebase (tools/banned-baseline.ps1); the RS0030 sections stay until they reach 0, which the larger files' own cards (WOR-0562, WOR-0563, WOR-0564, WOR-0557, WOR-0558) and the follow-up named in WOR-0560's report continue.

- WOR-0553 (round 2): AppSettings.Load/Save, UsageMeter.Attach and the settings setters (TokenSaver, IdleClose, MemoryCharge, AgentCap) take an IFileStore; Themes.cs and UsageMeter.cs came off the baseline. Baseline after this slice: 757 hits in 61 files. Not zero: the rest is carried by the other burn-down cards, and the final count goes here when src/.editorconfig holds no RS0030 section.

- WOR-0553 (round 2): AutoSync takes its IFileStore as a required first parameter (no DiskFileStore.Instance fallback, which FileStoreCompositionTests refused), and AgentTimings reads its clock and its flush wait through TimeProvider; 4 hits came off. Count after rebasing onto the other slices: 885 hits in 69 files.
- WOR-0564 (clock, timer, process and socket hits): Board.cs (BoardStore's dates and its busy-file retry), SyncLock.cs (its wait, poll and take-over age), MascotViewModel.cs (UI posts and timers through DesktopSeams.Ui and Timers, its clock through Clock, its files through the IFileStore it already took) and Dictation.cs (the window's Ui and Clock) now take a TimeProvider or the window's seams. Tools.cs asks an IToolNetwork (new: Get, GetBytes, PostJson; HttpToolNetwork is its adapter, which owns the HttpClients and FastRefusal's socket, FakeToolNetwork the fake, ToolNetworkContract runs both against a local server) and an IEnvironment and IFileStore for the Ollama app, so none of the five files has an RS0030 hit left. Count after this slice: 659 hits in 53 files after rebasing onto the other slices (70 of them were these five files); the five files are off the baseline.
- WOR-0545 (first slice; the card's 1,076 hits was stale, 659 stood when it started): the last four single clock reads in Core, AgentPictures.NewName, DecisionReport.Archive, RunningAgents.CarriedOn and SyncedProjects.Write, take an optional TimeProvider (default the system's), pinned by ClockSliceTests. Count after this slice: 648 hits in 49 files (after rebasing onto the other slices). RS0030 still has its baseline sections; 49 files are left, the largest AgentsViewModel (77), ProjectData (63), DargBranch (45), AgentWorktrees (34), Instance (27).
- WOR-0565 (first slice, the files no other burn-down card names): Shells.cs (file and environment reads through IFileStore and IEnvironment, which gained ProgramFilesFolder), Preview.cs (files through IFileStore, the up-check through IToolNetwork), ClaudeDraw.cs (its port from IEnvironment, its daemon over IToolNetwork, its script search through IFileStore), ModelProfiles.cs (profiles.md and the no-hooks file through IFileStore, the recheck through TimeProvider), Plugins.cs (files through IFileStore, job times through TimeProvider) and Perf.cs (the process reading through IMachineReadings.ProcessReading) left the baseline: 43 hits came off. This slice took 659 to 616; after rebasing onto the other slices the baseline is 482 hits in 40 files, not 0; the rest is in follow-up cards, and the final count goes here when src/.editorconfig holds no RS0030 section.

WOR-0560 progress, 2026-12-27: QueuesViewModel reaches its clock, timer, UI thread and files through the project's DesktopSeams; the counted baseline (all counted rules) is 468 hits in 39 files, RS0030 still not 0 (see WOR-0560's follow-up cards).
- WOR-0545 (second slice): AgentWorktrees and CardWorktree go through IFileStore and a TimeProvider. IFileStore gained the folder-level calls they needed (FolderWriteUtc, LatestWriteUtc, TryRenameFolder, ForceDeleteTree, TreeBytes), with the real adapter in DiskFileStore, MemoryFileStore as the fake and FileStoreContract's new cases run on both; WorktreeTending takes the IFileStore (the app's Services.Files), CardWorktree.Remove takes it first. Count after this slice: 608 hits in 47 files. SyncConflicts was tried and put back: its callers DargBranch, SettingsRepo and SyncRound have no file store yet, and those files belong to WOR-0563 and WOR-0565, so it waits for them. Largest left: AgentsViewModel (77), ProjectData (63), DargBranch (45), Instance (27), MainViewModel (24), SyncRound (23).
- WOR-0545 (third slice): the clock reads in CardRenumber (OldIdOf, Apply, ApplyOne), MovedWatch.Read and AgentSession (StartedAt) take an optional TimeProvider, default the system's; pinned by ClockSliceTests. CardRenumber.cs and ColumnSort.cs left the baseline; Agent.cs still has its 3 File hits. Count after this slice: 432 RS0030 hits in 36 files. RS0030 still has its baseline sections, so the card is not done; the final count goes here when src/.editorconfig holds none.
- WOR-0557 (round 2): DargBranch.cs cleared and ProjectData.cs from 63 to 27: Attach, AttachProject, MoveVault, VaultPlan, IsAttached, MoveSettings, MoveInto, TryDelete and Rewrite take the IFileStore (new IFileStore.MoveFolder, with its contract test on the disk and memory stores), and DargBranch finds a project's repo from the config it already loads rather than through ProjectData.RepoOf. What is left in ProjectData is the group Root, RepoOf, Config, FirstRepo, SettingsFile, ReadSettings, WriteSettings, Keep, RemoteOf, Exclude and GitDir, which reaches InstanceConfig.Load / Save (66 callers) and AgentStore.Folder / ChatsFolder, ReportStore.FolderFor and the other per-project folder helpers (about 200 callers); baseline 659 to 578 hits in 52 files. SessionCarry and SyncedFolder were already clear (WOR-0557 round 1).
- WOR-0557 (round 2): DargBranch.cs cleared and ProjectData.cs from 63 to 27: Attach, AttachProject, MoveVault, VaultPlan, IsAttached, MoveSettings, MoveInto, TryDelete and Rewrite take the IFileStore (new IFileStore.MoveFolder, with its contract test on the disk and memory stores), and DargBranch finds a project's repo from the config it already loads rather than through ProjectData.RepoOf. What is left in ProjectData is the group Root, RepoOf, Config, FirstRepo, SettingsFile, ReadSettings, WriteSettings, Keep, RemoteOf, Exclude and GitDir, which reaches InstanceConfig.Load / Save (66 callers) and AgentStore.Folder / ChatsFolder, ReportStore.FolderFor and the other per-project folder helpers (about 200 callers); baseline 525 to 444 hits in 45 files. SessionCarry and SyncedFolder were already clear (WOR-0557 round 1).
- WOR-0557 (round 3): ProjectData.cs cleared. Root, RepoOf, Projects, FirstRepo, SettingsFile, ReadSettings, WriteSettings, RemoteOf and Exclude take an optional IFileStore, and a caller that names none gets the disk from one seam class, `ProjectDataSeams` (one adapter user, as SyncLockSeams is), so the 200 callers of the per-project folder helpers didn't each need a store; a test passes a memory store. Baseline 388 to 280 hits in 30 files after the rebase (DargBranch 45 and ProjectData 63 gone). SessionCarry, SyncedFolder and DargBranch have no RS0030 section: the four files of the card are clear.
- WOR-0568 (the Core files no other burn-down card names): Agent, Repo, McpServers, ProjectDetect, AgentStore, SyncRound, SyncConflicts and SettingsRepo left the baseline (AgentWorktrees, CardWorktree, CardTravel, CardRenumber, BoardSync and ColumnSort had been cleared by WOR-0545 and WOR-0553 meanwhile; every hit in the card's 17 files is gone). Repo.IsGit asks a new IGit.IsRepo (ProcessGit's, FaultyGit forwards it); IFileStore gained LastWriteUtc with a contract test. Files go through IFileStore and time through TimeProvider; the static classes take them as optional trailing parameters whose default is a feature seam (`AgentStoreSeams`, `SyncLockSeams`, `RepoSeams`, each in an Adapters namespace, so ArchitectureTests' AdapterUsers ceilings rose to 4, 6 and 1 for the types that use them: a way to take the default out is to pass the store from the composition root, which the callers can do one at a time), `SyncRequest` carries `Files` and `Clock` for a round, and `SyncStoresOnFakeTests` runs Keep, Settle, Save, List and Delete on a `MemoryFileStore` and a fixed clock. Count after this slice: 156 hits in 22 files (rebased onto the other slices), not 0: the remaining RS0030 sections belong to other cards (AgentsViewModel, ProjectData, DargBranch, SyncedFolder, SessionCarry, MascotViewModel and the rest), and the final count goes here when src/.editorconfig holds no RS0030 section.
- WOR-0565 (the last burn-down): the 74 hits in 19 files left after WOR-0564 are gone, so **the RS0030 baseline is 0 hits in 0 files** and src/.editorconfig has no RS0030 section. Core: Instance.cs (InstanceConfig.Load/Save/FolderIn/MigrateFromWorkbench, ProjectConfig.WorkingFolder/ExistingRepos) and ProjectFile.cs (Read/Write) take an optional trailing IFileStore whose default is InstanceSeams.Files; IFileStore gained IsLink and TryLink (the symbolic link the Workbench-to-Darg move leaves, with the junction as the fallback), with a contract test run on the disk and memory stores. Desktop: the 17 view models and MarkdownView use the IFileStore their project already holds (MarkdownView takes it from the inherited IMarkdownLinks, which gained Files), so none reaches File, Directory or FileInfo. Counted by tools/banned-baseline.ps1 -Check: 0 RS0030 hits.
