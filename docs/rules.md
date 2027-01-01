# Rules and what enforces them

Every rule that spans features, with the check that holds it or "text only". CLAUDE.md keeps one line per rule and points here; the reason for each rule is in the feature file named in the last column. A rule whose enforcer is a test has a failure message that starts "Rule:", names the rule and says the right way, so the person who breaks it reads what to do instead of a bare list of hits.

Two columns matter when editing this table. A rule marked "text only" is held by nothing but a reader: say so in the reply when you break or change one, and prefer turning it into a check over adding more prose. A new check gets its row here and a failure message that names the rule.

## Rules from CLAUDE.md

| Rule | Enforcer | Where it is said |
|---|---|---|
| Every outside call (process, filesystem, clock, network, environment, git, gh, claude, watchers, UI dispatcher) goes through an interface the feature owns | Build error RS0030 from the banned-API analyzer (`banned-api.props`, `BannedSymbols.txt`); the counted baseline in `src/.editorconfig` and `tests/.editorconfig`, checked by `tools/banned-baseline.ps1 -Check` in `tools/test.ps1`; `OutsideCallRuleTests` | [csharp-standards.md](csharp-standards.md) |
| Prevent waste rather than tidy it up (no watcher, reaper or janitor without a line saying why the waste can't be prevented) | Text only | CLAUDE.md |
| The public repo names no other project, studio, account or private tool | `NoHardcodedInstallTests` (a fixed install path and one board app's name only); the rest is text only, checked by hand with `git grep -iE` before a push | CLAUDE.md |
| `.darg/` is a worktree on the `darg` branch: a code branch never tracks it | `DargStaysOffCodeBranchesTests` | [features/core-and-projects.md](features/core-and-projects.md) |
| Agents never `git add`, commit, stash, clean or remove `.darg`, and never pull, rebase, stash or switch branches in the main checkout | Text only | [features/core-and-projects.md](features/core-and-projects.md) |
| Project data is reached through `ProjectData.Root` and the path methods, synced files through `SyncedFolder`, never a built path | `FileStoreCompositionTests` keeps file-store access to named places; the path methods themselves are text only | [features/core-and-projects.md](features/core-and-projects.md) |
| Every reader of `.darg` skips `MineCopy.Is` files | A test per store (`MineCopyTests` and the store tests); a new reader that forgets is text only | [features/sync.md](features/sync.md) |
| A new delete or move in project data calls `DargSync.Deleting` first | Runtime only: the sync round's mass-delete guard puts the files back. No test finds a missing call, so text only | [features/sync.md](features/sync.md) |
| Every card the app makes goes through the project's `CardMaking` | `AutoSyncCardTests.Only_CardMaking_calls_what_makes_a_card` | [features/sync.md](features/sync.md) |
| Every commit message a sync round makes passes `SyncRound.Refuses` | Runtime: a message with a word outside `SyncRound.Words` is refused. That every message passes it is text only | [features/sync.md](features/sync.md) |
| No code runs `git worktree prune` | `AgentWorktreesTests.Darg_never_runs_git_worktree_prune` | [features/worktrees-and-branches.md](features/worktrees-and-branches.md) |
| Worktrees go in `.claude/worktrees/`, never `.shots/` | Text only | [features/worktrees-and-branches.md](features/worktrees-and-branches.md) |
| A child process's pipes are read through `Pipes`, never `ReadLineAsync`, `ReadToEndAsync`, `CopyToAsync` or `BeginOutputReadLine` | `PipeThreadTests.No_code_reads_a_childs_pipe_on_the_pool` | [features/diagnostics-and-performance.md](features/diagnostics-and-performance.md) |
| Keep the UI thread free (process starts, stdin writes, launch disk reads, Haiku picks, saves and toasts off it; board reads through `ReloadLater`; bound lists update in place) | After the fact only: `stalls.log` records a freeze. The rule itself is text only | [features/diagnostics-and-performance.md](features/diagnostics-and-performance.md) |
| A new place that starts claude calls `SharedConsole.Use` | `SharedConsoleTests` pin what `Use` does; that a launch calls it is text only | [features/agent-protocol.md](features/agent-protocol.md) |
| Views take colours with `{DynamicResource Key}`, never a hex or StaticResource; a new colour gets a key in all three themes | `ThemesTests.EveryThemeColoursEveryKeyAndNothingElse` for the keys; that a view uses no hex is text only | [features/desktop.md](features/desktop.md) |
| A transcript entry keeps what it shows in its view model, never reached through its container | Text only | [features/desktop.md](features/desktop.md) |
| Anything a view model hooks onto something static or long-lived comes off in `MainViewModel.Unhook` or the project's `Close` | `LeakTests` fail when a closed window is still held; which hook held it is for the reader | [features/tests.md](features/tests.md) |
| Code-behind that wires a view's named parts goes in `InitializeComponentState` | Text only | [features/copies-and-publishing.md](features/copies-and-publishing.md) |
| A new Darg API command gets a usage line; one the phone may call goes in `RemoteAccess.Commands` | Text only | [features/artifacts-plugins-api.md](features/artifacts-plugins-api.md), [features/phone.md](features/phone.md) |

## Rules from the C# standards

| Rule | Enforcer | Failure says |
|---|---|---|
| No banned API outside an adapter | RS0030, an error in the root `.editorconfig` | The banned symbol and its message from `BannedSymbols.txt` |
| No new banned call in a file already in the baseline, and the count only falls | `tools/banned-baseline.ps1 -Check` (run by `tools/test.ps1`), tested by `CountedBaselineTests` | "fix the call" for a higher count, "lower the baseline" for a lower one |
| A feature's own tests take no outside call | RS0030 and SEAM001 in the test projects, counted in `tests/.editorconfig` | As above |
| A test that keeps the real outside says so in its first line | `ContractExemptionTests` | The file and what its pragma lacks |
| No static mutable hook a test swaps (SEAM001) | SEAM001 analyzer in `tools/SeamAnalyzers`, tested by `SeamRuleTests` | Give the feature an interface and a constructor parameter |
| `new` of an `[Adapter]` only in a `[CompositionRoot]` (SEAM002) | SEAM002 analyzer, tested by `SeamRuleTests` | As above |
| No comments in `src` beyond the counted ones (CMT001) | CMT001 analyzer and the baseline | The file and its count |
| No type outside an `.Adapters` namespace uses an adapter, and the user count of each only falls | `ArchitectureTests.Only_an_adapter_uses_an_adapter` | The using type, the adapter and the ceiling |
| A feature uses another feature only as `Allowed` names, and every allowance is used | `ArchitectureTests.A_feature_uses_another_feature_only_as_the_baseline_allows` and `Every_allowed_feature_dependency_is_used` | The edge and "if it is meant, name it in Allowed" |
| Every Core type is in a feature namespace | `ArchitectureTests.Every_Core_type_is_in_a_feature` | The stray namespaces |
| Core never depends on an app head | `ArchitectureTests.Core_never_depends_on_an_app_head` | The using type and what it uses |
| A feature's file-store access comes from its caller | `FileStoreCompositionTests` | The files that reach for `DiskFileStore.Instance` |
| Each interface has a fake and a contract test that runs against both | Text only | |
| Each behaviour is tested once, at the level that owns it | Text only | |
| Time is `TimeProvider`, never `DateTime.Now`, `Timer` or `Task.Delay(span)` | RS0030 (those calls are in `BannedSymbols.txt`) | As the first row |
| A file mixing feature cases and real-thing cases is split, not exempted whole | Text only | |

## Where a failure message names its rule

The tests below say "Rule:" and the way to do it right in their failure text: `PipeThreadTests.No_code_reads_a_childs_pipe_on_the_pool`, `AgentWorktreesTests.Darg_never_runs_git_worktree_prune`, `AutoSyncCardTests.Only_CardMaking_calls_what_makes_a_card`, `DargStaysOffCodeBranchesTests.This_repo_tracks_nothing_under_dot_darg` and `NoHardcodedInstallTests`. The `ArchitectureTests`, `FileStoreCompositionTests`, `ContractExemptionTests` and baseline messages already did. A new enforcing test copies that shape: the rule in a clause, what to do instead, the file and line.
