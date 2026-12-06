# What the test suite costs, and why agents queued behind it (WOR-0356)

Measured 2026-12-06 on Philip's PC (16 logical cores, 32 GB, commit limit 44 GB), with the installed Darg and about ten
agents running, three or four of them running suites of their own. That load is the normal case, not noise: it is the
case the suite has to be fast in.

Rerun the profile on any run with `python tools/perf/test-profile.py [.shots/test-results ...]`: it reads the .trx files
`tools/test.ps1` leaves behind and prints each file's wall time and time in tests, then the slowest tests and classes.
Pass several folders (other worktrees' `.shots/test-results`) to sum them.

## Where the time goes

Three full runs agents made on 2026-12-05 and 06 (`qa/wor0333`, `wor-0273`, `qa/qa-wor0312`):

| | unit (Core.Tests) | integration shard 1 | integration shard 2 |
|---|---|---|---|
| wall | 136 to 276 s | 1609 to 2063 s | 1765 to 3476 s |
| tests | ~1750 | ~270 | ~280 |

The CLAUDE.md figure of "3 min of integration tests" was from an idle machine in November. Under the load agents
make, the integration suite took 30 to 58 minutes, which is what the agents waiting for a slot were waiting for.

**Core.Tests** runs its classes in parallel (2300 s of test time in 235 s of wall). Nearly all of it is git: the 14
slowest classes are the sync and branch tests (DargSync, BoardSync, SettingsSync, DargRemote, CardTravel, LeavingDarg,
DargCheckout, DargBranch, LeavingPush, SyncRoundMerge, SyncLock, SyncRoundRemote, AgentWorktrees, SyncRound), 85% of
the time in tests with more than a second. The rest of the 1800 tests take under a minute together.

**Desktop.Tests** runs its tests one after another in each shard process (one Avalonia app per process). Median test 2
to 3 s, but tests over 10 s are two thirds of the time: sync, queue and flow tests (QueueSweep, AutoSync, AutoSyncCard,
SyncNow, SyncPanel, SyncApi, DargFolder, LeavingPanel, CardWork). Which ones are slowest changes from run to run: a
slow test on a loaded machine is waiting, not computing. A shard process used 18% of one core over its run (303 s of
CPU in 1700 s), so the integration suite is bound by waiting (git processes, the fake claude's python, the app's
quiet timers), not by CPU.

## One git call, traced

`GIT_TRACE2_EVENT` over `SyncRoundTests.A_commit_message_has_counts_and_the_machine_but_no_title` (9.3 s):

- 74 git processes. Each one's own run was about 45 ms; from one start to the next was about 100 ms.
- 5.1 s of the 9.3 s was the `TwoMachines` fixture before the test's first line: 21 git calls, two pushes to the bare
  remote (0.7 s each: receive-pack, pack-objects, unpack-objects, rev-list, for-each-ref) and a clone (1.1 s).
- Every commit, fetch and push started one more git, `maintenance run --auto --detach`.
- `git` on PATH for PowerShell and dotnet is Git for Windows' `cmd\git.exe`, a launcher that starts
  `mingw64\bin\git.exe`: two processes per call. 30 `rev-parse` calls took 2.2 s through it and 1.4 s without.

## What changed

- **`TwoMachines` is a copy** (`tests/Darg.Core.Tests/TwoMachines.cs`): the PC repo, bare remote and Mac clone are
  made with git once per test process (`TwoMachines.Template`) and each `new TwoMachines()` copies the folder and
  rewrites the absolute paths git keeps (remote URLs in `config`, the worktrees' `gitdir` and `.git` files, in every
  spelling git writes). No git runs. The integration tests' `TwoMachines(dir, app.Repo)` still builds, as its PC is
  the app's repo. `TestGitTests` checks a copy names nothing of the template, each `.darg` is its own repo's
  worktree, two copies are apart and a round syncs.
- **Cheaper git for the whole test process** (`tests/Darg.Core.Tests/FastGit.cs`, linked into Desktop.Tests, a module
  initializer so `dotnet test` gets it too): `mingw64\bin` goes first on PATH when git resolves to the `cmd`
  launcher, and `GIT_CONFIG_SYSTEM` names a file that includes the real system config and adds `maintenance.auto
  false`, `gc.auto 0`. The system file, because tests set and then clear `GIT_CONFIG_COUNT` for their `insteadOf`.
  The app under test makes its git calls in the same process, so its git gets cheaper too.
- **Shards balanced on every machine run** (`tools/test.ps1`): the class times the split uses are kept in
  `%LOCALAPPDATA%\Darg\integration-times.json` and merged after every sharded run in any worktree. An agent's
  worktree is new, so it never had `.shots/integration-times.json` and split by test count: one run's two shards took
  27 and 58 minutes.
- **Three shards by default** (`DARG_TEST_SHARDS`, was 2): the shards wait more than they compute, so a third uses
  little more CPU and costs one more process of about 150 MB.
- **A `-Filter` run takes no machine slot**: QA agents checking a few tests sat behind two whole suites for up to 20
  minutes. It still waits on the memory check, and every run checks memory again before the integration tests.

## Measured

Core.Tests, the base commit and this change run in turn (base, new, base, new) under the same agent load:

| | base | new |
|---|---|---|
| round 1 wall | 140.5 s | 123.2 s |
| round 2 wall | 149.2 s | 82.1 s |
| time in tests, mean of both | 1424 s | 1016 s (−29%) |

Each round had one timing test fail under the load, a different one on each side and neither about git
(`DevServerTests` saw leftover pids on the base; `AgentStoreTests` measured a 161 ms delete on the new).

Whole suite, both run at once by `tools/test.ps1` (the base and this change, each with `DARG_TEST_SLOTS=6` so neither
waited for the other's slot), beside the agents already running:

| | base (2 shards) | new (3 shards) |
|---|---|---|
| integration, both started 16:05 | 2262 s (shards 2262, 2231) | 1888 s (shards 1888, 1450, 1091), −17% |
| time in integration tests | 4464 s | 4376 s |
| unit tests | 198 s | 246 s |
| tests failing | 3 unit, 7 integration | 2 unit, 3 integration |

The unit rows aren't comparable: the new run had nothing to build and ran its unit tests while the base was still
building the solution (the alternating runs above are the unit comparison). Time per integration test barely moved,
since the app's own waits dominate it. The gain is the third shard. The new run's shards were uneven because they were
split on the November times then on the machine. Its own times are now merged in, so later runs split on these.

Every failure on either side passed when run again alone, and both sides had failures (the new side's
`AutoSyncTests.A_burst_of_card_moves…` failed on the base too). The two `AgentStoreTests` that failed on the new side
(and `Delete_doesnt_wait…` in four other agents' runs on the base code that day) asserted the pool started a folder
delete within `UiIo.Wait` (150 ms). They now wait for the delete to land, and `Delete_doesnt_wait…` tells "didn't wait
for the save held 30 s" by a 5 s bound instead of 100 ms.

## Left

The integration suite is still long under load, and most of it is the app's own waiting (sync quiet times, fake
claude turns, polling in `DargApp.Until`). A test can't wait less than the app's timers; shortening them per test, or
running integration classes in parallel within a process, would be the next step.
