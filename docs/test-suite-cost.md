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

## Left after WOR-0356

The integration suite is still long under load. The guess then was that it was the app's own waiting (sync quiet
times, fake claude turns, polling in `DargApp.Until`). WOR-0360 measured it, below: it isn't.

## Where an integration test's time goes (WOR-0360)

Every `DargApp` now writes `profile.json` into its test's folder (`TestProfile` in Desktop.Tests): the test from Make to
Dispose, Start, each `Until` / `Wait` by what it waited for, the `Settle`s outside them, and fake claude's starts and
messages. Run under `DARG_TEST_PROFILE=1` (kept through `test.ps1` and `Sandbox.ClearInherited`), it also points
`GIT_TRACE2_EVENT` at the test's folder, so every git process the test, its fixtures and the app under test start leaves
a trace, summed by command. `python tools/perf/test-profile.py --waits [.shots/integration]` reads them all.

### What it showed

95 tests from the 14 slowest classes (AutoSyncCard, SyncPanel, QueueSweep, MakeAll, Decision, AnswerStays, Planner,
IdleLimit, Transcript, Queue, QaWorktree, DoneCard, SettingsSyncApp, IdleClose, RunningOn, SyncLine), traced, beside
the usual agents:

| | |
|---|---|
| from Make to Dispose | 1066 s |
| Start | 124 s (12%) |
| waits (`Until`) | 341 s (32%) |
| `Settle` outside them | 121 s (11%) |
| the rest: the test's own steps and fixtures | 480 s (45%) |
| git, overlapping all of the above | 2082 processes, 518 s of their own run time |
| fake claude | 63 starts, 74 messages |

- **The sync tests wait on git, not on timers.** A test in AutoSyncCardTests starts 130 to 145 git processes one after
  another (its `TwoMachines` fixture about 20, the Mac's rounds, the app's rounds about 26 each) and spends nearly all
  its time in them: a `git push` to the local bare remote is ~1 s on its own (receive-pack, unpack-objects, rev-list,
  each a process), every other call ~0.1 s start to start idle and several times that under load. The longest waits,
  "the round at open to end" (106 s over 16 tests) and "on the remote right after it was made", are those rounds. No
  quiet time or timer was waited out: the tests that need one set `DARG_SYNC_*` short already.
- `receive.unpackLimit=1` and `core.fsync=none` were tried on the bare remote and made no difference measurable under
  the machine's load; dropped.
- **Fake claude is a small share.** 63 starts in 95 tests; a 1 s turn (`FAKE_SECONDS`) is a few seconds of the agent
  tests, and 56 places in the tests count on a turn lasting that long ("while the agent is still at work"), so it stays.
- **Two transcript tests were 54 s of timer ticks.** `TranscriptTests.ScrollUp` settled 30 ms after each of ~1000 scroll
  steps, and a `Task.Delay` on Windows waits a whole timer tick (16 to 31 ms). What remains of them is real layout and
  drawing per step.
- Fixed `Settle(n)` / `Task.Delay(n)` of a second or more add up to about 66 s over the whole suite, nearly all of them
  the "nothing happens meanwhile" half of a test. Left as they are.

### What changed

- **A sync round makes 5 fewer git calls** (`SyncRound`, which the app's every round and every sync test runs): it read
  origin's URL three times (`git remote`, then `remote get-url` again inside `Repo.Talk` for the fetch and for the push)
  and now reads it once (`Repo.TalkVia`); it counted commits ahead with a `rev-parse --verify` and a `rev-list` (now the
  `rev-list` alone, falling back when the ref isn't there), and counted them twice on its synced and pushed paths (now
  once, and not at all after a push it followed with `update-ref`). That is the real app's rounds too: every 5 minutes
  per project and after every change.
- **`TwoMachines` writes its four config settings into each repo's config file** instead of four `git config` calls per
  repo (eight a sync integration test).
- **`DargApp.Frame()`**: queued work, a render tick and what it queued, with no timer wait, for a test stepping the view
  hundreds of times; `TranscriptTests.ScrollUp` uses it (54 s to 33 s for the two tests).

### Measured

The whole integration suite (569 tests, 3 shards), this change and its base (73e97c5), each run by `tools/test.ps1
-Integration` beside the agents running that evening. They were meant to run at once, as WOR-0356's were, but the
memory gate let only one through at a time (the machine sat at 87 to 93% committed), so they ran one after the other:

| | WOR-0356's figure | base (ran second) | this change (ran first) |
|---|---|---|---|
| time in integration tests | ~4400 s | 4010 s | 1602 s |
| slowest shard (wall) | 1888 s | 1436 s | 600 s |
| tests failing | 3 | 3 | 0 |

That is less than half, but most of the gap is the load, not the change: classes this change doesn't touch fell as far
as those it does (QueueSweepTests 307 s on the machine's earlier record to 37 s, MakeAllTests 141 s to 11 s), so the
change's own share can't be read from one pair of runs at different times. What can be read: a sync round starts 5
fewer git processes than its ~26, a sync integration test's fixture 8 fewer than its ~20, and the two transcript tests
lost 21 s of timer ticks. The base's failures (`QueueSweepTests.A_board_read_in_flight…`,
`LeavingCheckApiTests.It_answers_the_findings…`, `AutoSyncCardTests.A_card_made_offline…`) are on code this change
leaves alone.

### Left

Git is the integration suite's cost. Cutting more means fewer git processes per round in the app (it still runs about
21: `DargRemote` reads `git remote` and origin's URL again, the checkout guard and the clash finder each list trees) or
fixtures that copy a made state instead of building it with git, as `TwoMachines()` without a PC repo already does.

## A sync round's git, cut again (WOR-0374)

A round that pushed one change started 14 git processes in `SyncRound` (plus `DargRemote`'s two), and one with nothing
to do 11. Most asked for an answer the round already had. Now:

- **Refs are read from git's own files** (`RefFiles` in `SyncRound.cs`: loose refs, `packed-refs`, a worktree's `HEAD`,
  `main-worktree/HEAD`; anything else, such as reftable, asks git as before). So no process for "is a merge half done"
  (`MERGE_HEAD`), "is there a commit yet" (the guard's and the hold's `rev-parse HEAD`), HEAD before and after the merge,
  how far ahead it is (HEAD and the fetched branch are the same commit, or not), or the `update-ref` after a push that
  git's own push already moved the tracking ref for.
- **The stage is listed once.** The mass-delete guard's `diff --cached --find-renames` is split back into deletes and adds
  and is what the conversation hold and the commit message read; it was listed three times.
- **No merge when the remote has nothing new**, the usual round: `merge-base --is-ancestor` (one process) instead of the
  clash finder's merge-base and two tree listings, a `rev-parse`, the merge and its diff.
- **The checkout guard's tree listing is kept per commit** the code checkout is on, so it runs once per checkout, not
  every round.
- **`DargRemote` reads the remotes and their URLs in one `git config --get-regexp`** (was `git remote` and a `config
  --get`) and hands the round the URL with insteadOf applied, so the round's `remote get-url` goes too.

The clash finder itself (`BoardSync.FindClashes`) is unchanged: it now runs only when the other machine has pushed
something, and then needs its listings.

`SyncRoundGitCountTests` pins it: a round pushing a change starts at most 7 (add, the guard's listing, commit, fetch,
is-ancestor, push and at most one more), one with nothing to do 3 (add, listing, fetch); forcing the old merge path fails it.

### Measured

`AutoSyncCardTests` under `DARG_TEST_PROFILE=1`, `python tools/perf/test-profile.py --waits` over the same 9 traced tests,
each run beside other agents' suites (so the seconds move with the load; the counts don't):

| | before (1bed961) | after |
|---|---|---|
| git processes, 9 tests | 814 | 481 |
| a pull-first test (5 of them) | 118 to 122 | 66 to 72 |
| `rev-parse` / `diff` / `ls-tree` / `remote` | 92 / 98 / 65 / 67 | 14 / 37 / 24 / 23 |
| `rev-list` / `update-ref` / `merge` | 27 / 19 / 24 | 3 / 0 / 10 |
| git's own run time | 1246 s | 561 s |
| from Make to Dispose | 2012 s | 649 s |

What is left per test is mostly the fixture (`TwoMachines`, clones and worktrees) and the network steps a round can't
skip (fetch, push, each several processes on the bare remote's side).

## Two suites and a filtered run on one disk (WOR-0461)

2026-12-13, 16:17 to 16:50, other agents' work running beside. Two whole suites (three shards each) in separate worktrees, a third whole run (took no slot, said "All 2 test slots ... in use" and waited) and a filtered `-Filter AutoSyncCardTests` run, twice.

- **The disk wait says so.** The second filtered run printed `Drive D: is 100% busy, queue 8.3 (over 90% and 8 waiting: other test runs are saturating it); waiting for it to drop.` and later `down to 100% busy, queue 3.0; starting`. The first filtered run started while both suites were still building and did not wait.
- **AutoSyncCardTests stalls (shard 1 of each suite, from stalls.log against the .trx start times):** suite A, worst stall 44.5 s; suite B, one stall of **74 s** (logged 16:26:53, `in no section`, so the whole process was held) during `A_note_s_ticket_pulls_first`. The same minute the other five shards logged 36 to 77 s stalls: a machine-wide freeze. D: was 100% busy then with a queue of 2 to 4 (`%TEMP%\w461-disk.log`, sampled every 2 s), under the wait's queue-of-8 threshold, so the wait let it through by design.
- So "no AutoSyncCardTests stall over 60 s" does **not** hold with two suites running; the disk wait only holds a third run, it does not stop the two already going from freezing each other.
- Failures in those two suites (FakeStartWaitTests, AgentCapTests, CardBranchTravelTests, BlockedByTests) were timeouts under this load; none touch code changed here.

### What froze all six test hosts (WOR-0472)

Read from the 2026-12-13 logs of the two suites (`stalls.log` under each `.shots/integration/_shard*/_app`, `%TEMP%\w461-disk.log`):

- **It was one event, 16:25:34 to 16:26:52.** Suite A's shard 3 logged 77.3 s ending 16:26:51.8 and suite B's shard 1 logged 74.0 s ending 16:26:53.4, both `in no section` with a GC pause of 2 ms or none; suite B's shard 3 had 49.8 s ending 16:26:08 and 57.4 s ending 16:27:10. Every host was held at once, so it is the machine and not a test.
- **What each host was waiting on:** the stack the stall watch took at 1 s, 3 s … 9 s into the 74 s one has the UI thread in `Process.WaitForExit` under `SyncRound.RunGit` ← `SyncRound.Commit` ← `TwoMachines.Side.Round` ← `AutoSyncCardTests.MacMakes`: a `git commit` (or `add`) that did not return. A later 45 s stall (16:28:00) is a `BoundedGit.Run`, the same wait. The hosts' own work was fine; a git child process was held.
- **The disk during it:** `w461-disk.log` shows D: at 96 to 100% busy for the whole 80 s, but a queue of 1 (16:25:44 to 16:26:08), then exactly 2.0 for 25 s (16:26:24 to 16:26:45), then 4 to 8 as the stalls ended. A queue that flat is one long sequential writer ahead of everyone else's small operations, not many callers. The stall lines' own machine reading (1 s in): commit 56%, 12 GB RAM free, 1000 to 1200 page reads/s, the test hosts at 385 hard faults/s, D: queue 5 to 7 busy 100%.
- **So the wait's rule cannot see it.** `Wait-Disk` gates on busy over 90% **and** queue 8 or more averaged over 3 s. D: sat at 100% busy with a queue of 1 to 2 while every host stopped, and one suite alone averages 5, so a lower queue threshold would hold a second suite that does not freeze. The queue is the wrong number on a hard disk.
- **Cause, measured the same evening (17:55 to 18:10, other agents' suites running, D: 100% busy):** the same `git add` and `commit` of 20 small files in a repo took **0.14 to 0.19 s on C:** and **4.4 to 180 s on D:** (7.7, 4.6, 4.4, 8.9, 7.1, 4.6, 38, 180 s in a row). So it is the hard disk D: answering small file operations slowly while suites and agents write to it, not CPU, memory or a test. Not fsync: 14 paired runs, `-c core.fsync=none` took 6.8 s on average against 7.1 s by default, so `FastGit` is unchanged. A stall in another run's shard (45.8 s, ending 17:56:43) had the drive's own latency counter at 0.15 to 0.29 s per transfer and a queue of 9 to 14, then a flat 0.25 s per write at a queue of 1 with no process writing more than 0.1 MB/s: the counters average over operations and miss a drive that is slow to create files. What reads it is timing what git does.
- **The wait now times it.** `Wait-Disk` (`tools/test.ps1`): once the drive is over the busy line and the queue is under 8, it creates and deletes 20 small files write-through on the repo's drive (`Measure-DiskProbe`) and holds the run when that takes `DARG_TEST_DISK_PROBE` seconds (default 2) or more, whatever the queue. Against the live drive it read 5.0 s and held a run with `waiting for it to drop`; the same files take 0.06 to 0.5 s when D: answers and 3 to 20 s while it does not (probe and commit timed side by side: 20 s probe, 5 s commit). `tools/perf/disk-watch.ps1` logs busy, queue, latency and the processes writing most every 2 s beside a run. `TestScriptGivesUpTests` pins the gate (a reading `100 1 6` holds, `99 2 0.4` does not).
- **What this does not do:** it holds a run that has not started. Two suites already going still freeze each other when the disk stalls, and nothing in the repo stops that except the two-slot limit; whether the 74 s stall recurs with the slots full is not shown here (no two-suite run was made for this change, so the card's first alternative, a stalls.log without a stall over 60 s, is not shown either). The process that kept D: busy was not caught: the sampler's per-process write rates were under 1.5 MB/s for the test hosts and 0.1 for git, so the load is many small operations, not one big writer.

### What held D: (WOR-0475)

2026-12-13, 22:44 to 22:49, other agents' builds and suites running beside (no whole suite of mine: the machine was already loaded, which is the case that freezes). `tools/perf/disk-watch.ps1` now also logs the three processes doing most file operations a second (data plus other ops, by process name) beside the byte rates, and a loop timed the Wait-Disk probe's 20 small write-through files on D: every 15 s.

- **The freeze was caught live.** The probe took **132 s** (22:44:41 to 22:46:53) and then **63 s** (22:47:09 to 22:48:11), against 0.06 to 0.5 s when D: answers. The sampler itself, a bare `Get-Counter` loop, was held too: gaps of **88 s** (22:45:27 to 22:46:55) and **23 s** (22:47:23 to 22:47:46). So the whole machine waits on D:, and the sampler cannot see inside a freeze it is held by; what it shows is the seconds around each.
- **Seen around it, no one process:** just before the 88 s one, queue 45 to 59 with three `dotnet` builds writing 24 to 37 MB/s (22:45:13), then `msmpeng` at 17,000 ops/s and a test host at 10,000 (22:45:20). Before the 23 s one, `msmpeng` 22,000 to 37,000 ops/s and a test host 8,000 to 12,000 for 15 s straight. In the first sample of each recovery the top was `claude` at 29,000 and 69,000 ops/s. By operations, Microsoft Defender's `MsMpEng` is first or second in almost every window (it scans each file a build, a test host or git opens), with another agent's `claude`, the test hosts and WMI behind; by bytes it is `dotnet` builds (20 to 360 MB/s, mostly cache). The earlier byte-only sampler (under 1.5 MB/s for hosts and git) could not show either. The queue at those moments was 8 to 59, the number the old rule used, but it also read 1 to 2 in the 2026-12-13 freeze, so it stays the wrong gate.
- **What gates on it:** the probe, which read 132 s and 63 s here against its 2 s line. Run before a run starts, `Wait-Disk` would have held it for both, so no change to `tools/test.ps1`. The 20-file probe is the one number that read the freeze both times.
- **Not shown:** which of Defender, builds, agents or test hosts is the cause. A per-process counter cannot split a freeze everyone is held by; that needs an ETW disk trace (admin) or a trial with Defender excluding the repo's `.shots`, `obj`, `bin` and `%TEMP%\darg-tests-git` (admin, changes the machine's security settings, so not done here). No two whole suites were run for this: with other agents' builds already freezing D: for 88 s, one more suite would only repeat that, so the card's second alternative (no stall over 60 s in AutoSyncCardTests with two suites) is not shown either. Follow-up card WOR-0502 for the Defender trial.
#### The trace attempt (WOR-0502)

2026-12-14, 00:12 to 01:00, other agents' suites running (13 test hosts, 32 dotnet, 11 claude). Philip chose the ETW trace only; the Defender exclusion trial was not run (it needs the same admin step and changes the machine's security settings).

- **Still happens.** The same 20-file probe, D: against C: in one loop: D: 2.0, 1.8, 2.1, 8.0, 3.8, 6.2 s; C: 0.01 to 0.02 s every time. So the drive, not the probe or the repo, and not CPU or memory.
- **Not named.** A `wpr -start DiskIO -start FileIO -filemode` trace of 40 s (elevated through a UAC prompt, launched by `tools/perf/disk-trace.ps1`) did run, with the probe slow throughout (1.4 to 7.3 s, eight probes), but it cannot be read on this machine: the System collector wrote **6 GB** in 40 s (7.8 GB merged), `wpr -stop` took over 30 minutes to merge it on the slow drive, and `tracerpt` turned it into a CSV past 13 GB without finishing. The FileIO profile (every file operation) is the heavy part. Nothing was summarised, so this card does not say which of Defender, builds, agents or test hosts it is.
- **Next try (not run).** `disk-trace.ps1` now starts `DiskIO` alone (disk transfers with the issuing process, a few hundred MB at most), stops with `-skipPdbGen`, keeps the CSV on C: (`%TEMP%\disk-trace-events.csv`) and defaults to a short window. It has not been run in this form: a launch at 00:51 was waiting on a UAC prompt nobody answered. Run it elevated with `-Seconds 15` while two suites run, then add up the transfer time by process inside the slow probe windows (`probes.csv` has each probe's start and length).
#### The DiskIO trace, run (WOR-0510)

2026-12-15, 17:55 to 17:57, other agents' suites running beside. `disk-trace.ps1 -Seconds 15` ran elevated (UAC accepted): `wpr -start DiskIO -filemode`, 7 probes, **1.4 GB** `.etl` (5.9 M events, 2,578 lost), a 2.7 GB CSV on C:. `tools/perf/disk-trace-summary.ps1 -Out <dir>` reads that CSV once (about 90 s) and adds up each process's transfer time on D:'s disk (DiskIo Read/Write response time by issuing thread, thread to process through the trace's own Thread and Process rows).

- **The probe was fast this time (0.09 to 0.22 s, seven in a row), so there is no slow probe window.** The card's "per-process summary of the slow probe windows" cannot be given from this run: inside the fast windows D: answered 106 transfers in 4.3 s in all (Darg, pwsh, powershell, conhost, dotnet, git), nothing over 0.21 s.
- **D: did stall later in the same trace, outside the probes.** `wpr -stop` kept tracing for the rest of its 100 s (17:55:56 to 17:57:36), and 257 transfers took a second or more, **204 of them `steam.exe`** (2,748 of the 2,823 stalled seconds; the longest 16.7 s; only 7.6 MB in all, so small transfers), then `System` 46 (66 s, longest 1.6 s), Darg 4, pwsh 3; 169 of them in 17:56 and 82 in 17:57. Steam is running here (its content log shows it idle, only polling for servers), so these are not a download. A transfer's response time includes the time it queued behind others, so this names who **waited** longest, not who held the drive: a process whose I/O is low priority, as a game launcher's background reads are, sits at the back of a queue the others fill. By bytes the drive was `System` (the cache writing back for everyone), 2.7 GB of the 2.75 GB in 100 s, about 27 MB/s, then pwsh and dotnet at 12 and 7 MB.
- **First run, what it did not name.** No slow probe fell in that trace; the second run below does. Defender is not in the table because its scans don't show as its own disk transfers here (MsMpEng read through the file cache, so the bytes come back as `System`); WOR-0475's operations-per-second view still puts it first by count. The Defender exclusion trial was not run (admin and a security setting; not mine to change unasked).
- **Second run, with a slow probe in it (named below).** `disk-trace.ps1 -Seconds 20 -WaitMinutes 25` now probes every second without tracing and starts the trace only after a probe reads 2 s or more (it gives up and traces nothing after the wait), so the window is real. 18:14 to 18:16, other agents' suites running (UAC accepted). The probe that started the trace read 4.5 s; the two probes inside it read **14.0 s and 4.2 s**, so both are slow windows. 906 MB `.etl`; `disk-trace-summary.ps1` result for the disk D: sits on, inside those two windows (2,112 transfers, 789 s of transfer time, 1,186 MB):

  | process | transfers | seconds of transfer time | MB | longest |
  |---|---|---|---|---|
  | steam.exe | 35 | 554 | 2.3 | 16.9 s |
  | System | 1,677 | 194 | 1,180 | 1.4 s |
  | Darg.Desktop.exe | 74 | 18 | 0.3 | 1.5 s |
  | pwsh.exe | 260 | 16 | 2.1 | 1.4 s |
  | dotnet.exe | 66 | 7 | 1.0 | 0.9 s |

  Over the whole trace, transfers of a second or more (323): steam.exe 270 (3,386 s), System 41 (71 s, longest 12.8 s), powershell.exe 3, wscript.exe 2, Darg 4, pwsh 3.
- **What holds D:.** By bytes, `System`: 1,180 of the 1,186 MB written in the slow windows, about 60 MB/s on a hard disk, which is the cache writing back everyone's dirty pages (the trace cannot say whose; a FileIo trace could and was the 6 GB one). By waiting, `steam.exe`: 70% of the transfer time in the slow windows, each of its requests waiting about 16 s, in both runs. Steam is not the holder: it moved 13.5 MB in the whole trace and its own counters showed about 100 operations in 10 s with its content log idle, so its requests are queued behind the writeback (a low-priority reader at the back of the line). The drive is saturated by write-back from the suites' and builds' writes, and the processes that wait longest are the ones that do the least. Defender does not show as a process in DiskIO; its effect would be the extra reads it makes before a write, which come back as `System`.
- **Defender exclusions: not tried.** The card allows the trace instead, and this run names the process; the exclusions would also change the machine's security settings. If the 60 MB/s of write-back is to be cut, the lever is what dirties the pages (builds, `obj`/`bin`, test sandboxes on D:), not a scanner exclusion.
- **The "probe under 2 s with two suites running" line is not met:** it read 1.4 to 8 s here with other agents' suites running, which is the case the gate in `Wait-Disk` already holds a new run for.
#### Closing WOR-0502 (2026-12-16)

- **Still happens, checked today:** the 20-file probe on D: read 2.8, 1.6, 1.5, 1.6, 1.6, 1.9, 5.1 and 1.6 s with other agents' suites running; the same on C: read 0.02 to 0.03 s every time. So the card's premise holds: D: is slow for small write-through file creates and C: is not.
- **Named by the WOR-0510 DiskIO trace, so the ETW alternative is done:** the drive is held by `System`, the cache writing back the suites' and builds' dirty pages (1,180 of 1,186 MB in the slow windows, about 60 MB/s on a hard disk), and the process that waits longest is `steam.exe` (70% of transfer time), queued behind it. No single user process holds D:.
- **Defender exclusions: not tried, on purpose.** They are an admin change to the machine's security settings, Philip chose the trace only for this card (2026-12-14), and the trace puts the cause in write-back volume, which a scanner exclusion would not cut. To rule Defender out anyway: Windows Security, Virus & threat protection, Exclusions for `.shots`, `obj`, `bin` and `%TEMP%\darg-tests-git`, then the same probe loop with two suites running, compared with the numbers here.
- **Probe under 2 s with two suites running: not met** (1.5 to 5.1 s today), for the reason above: write-back from the suites' own writes on a hard disk. The levers are less dirtied data on D: or the sandboxes elsewhere (`DARG_TEST_ROOT`, WOR-0474), not a scanner setting.

## Twelve runs at once (WOR-0474)

2026-12-13, other agents' suites running beside (the slots folder showed six slot files and a queue of tickets).

**What shared state there was.** Everything a run writes is under its own folder or a unique name: the integration sandbox is `<worktree>/.shots/integration/_shard<n>` (per process), unit-test temp folders carry a GUID, `TwoMachines`' template is a GUID folder per process, the app under test takes a free port when 47817 is taken and the tests set `RemoteHost.PortOverride = 0`, and the fixed-name `darg-autosync` / `darg-reports-x` paths in the tests are never created, only compared as strings. The two things every run on the machine shares are `%TEMP%\darg-tests-git\gitconfig` (written to a temp file and moved in only when its text differs, so a run reads it whole) and `%LOCALAPPDATA%\Darg\integration-times.json`. The second was the one real race: each run read it when it started and wrote its merge when it finished, so twelve runs ending in one minute kept only the last one's classes, and the next sharding was guessed again. It is now read again and written under `integration-times.json.lock`. No git lock is shared between runs: each worktree has its own git folder, and the one lock a run takes in the main repo is the one git takes itself.

**What would have happened at twelve.** The slots (`DARG_TEST_SLOTS`) and the commit and disk waits already queue a run, but all of them read the machine before the run has used anything: twelve runs starting in one second read the same quiet machine, all pass, and all ramp to about 1.7 GB together. So (`tools/test.ps1`):

- Runs are **admitted one at a time**: the memory and disk waits are taken holding `admit.lock` in the slots folder, and when other runs are going the lock is kept `DARG_TEST_STAGGER_SECONDS` (default 10, 0 off) after the check passes, so this run's build shows in the next one's reading. A run alone adds nothing. A run that can't get the lock in `-WaitMinutes` goes ahead.
- The integration suite's **process count follows the number of other runs**: three with at most one other run going, two with up to four, one with more (`DARG_TEST_SHARDS` still wins). Twelve runs at three each would be 36 test hosts.

**Measured, `tools/perf/slot-sim.ps1 -Runs 12 -Slots 12 -MB 400 -HoldSeconds 20 -StaggerMs 0 -WaitMinutes 5`** (twelve real `test.ps1` copies started in the same instant, each in its own folder, the build swapped for a 400 MB stand-in): all 12 exited 0; the waits before each stand-in started were 23 to 148 s; at most 7 stand-ins ran at once and the machine's commit rose 2.4 GB (12 x 400 MB = 4.8 GB if they had all started together); the whole thing took 313 s. Start order is now the admission lock's, not strictly the ticket's, so the simulation's "started in ticket order" line reads NO; slots are still granted first come, first served and a run that waits the full `-WaitMinutes` goes ahead.

**Twelve whole suites, measured (2026-12-13 to 14, WOR-0474's rework).** Twelve real `tools/test.ps1` runs, each in its own worktree of `df2ef91` (`D:\w\t01` to `t12`), started within a second of each other with `DARG_TEST_SLOTS=14` (the default 2 would have queued ten of them behind two other agents' runs, and two other agents' runs still held slots), on the usual hard disk D: with about a dozen agents open. Nothing was shared: each run had its own sandbox, ports, temp folders and git locks; there was no lock collision, no port clash and no `integration-times.json` corruption. Memory was never the limit: commit stayed at 32 to 37 GB of 53.5, under the 85% hold, because the admission lock let the builds in a few seconds apart.

- **Unit tests (Core, 1948):** eleven of the twelve passed all 1948, in 2 m 20 s to 6 m 9 s each (solo: about 2 m). One (t11) failed 2.
- **Integration tests:** not finished. After 4 h (started 23:36, stopped at about 04:00 by hand) eleven of the twelve were still running (solo, the integration suite takes about 30 min on three processes). 37 distinct tests had failed in them by then, one to six per run, each a different mix: `DargApp.Until` timeouts after 35 to 64 s, e.g. `SyncNowTests`, `PlannerTests`, `AgentTimingsTests`, `PushTests`, `AgentStoreTests`. Only t02 and t12 had fewer than two.
- **Re-run alone afterwards:** all 36 of those integration tests and the 2 Core tests (`dotnet test --filter` on the same build) **passed**, so none is a bug; they are tests whose waits (`Until`, a fixed-time budget) run out when drive D: is 99% busy with a queue near 19, which is what twelve suites do to it. The old finding stands: twelve whole suites on one hard disk don't give a solo run's results, they give a pass for the unit tests and timeouts in whatever tests wait on the disk.
- **So the card's "all finish with the same results as a solo run" is not met on this PC.** What is met: twelve runs can start together, share nothing, and stay inside memory. What would meet it: a faster drive (or the sandboxes on an SSD or RAM disk) or waits that scale with the load.
- **A mistake worth keeping:** the first attempt exited 1 for all twelve after the build, at the banned-API baseline check (`df2ef91` has 93 calls against a baseline of 95, and the check fails below as well as above). That cost an hour. Run the first gate once in one copy before starting twelve.

**Why the stand-in above, not whole suites, was first:** A whole suite peaks near 1.7 GB of commit; twelve is about 20 GB, and this machine had 19 GB of commit free with six other suites going. D: is a hard disk that two suites already saturate (WOR-0461 above: stalls of 74 s with two suites), so twelve real suites on it would time out tests that pass alone, not give the same results. Running them here was judged unsafe (the 2026-11-20 bluescreen was commit exhaustion) and would have told nothing about the code.

**What QA's round 1 asked for, and what was added (WOR-0474).** The twelve-suite run failed on timeouts of tests that pass alone, so two levers were added, both off unless set:
- `DARG_TEST_ROOT=<folder>` puts the integration sandboxes (`Sandbox.Root`, so every test's instance, repo and pictures) under that folder, in a subfolder named for a hash of the repo folder, so two worktrees never share one. Point it at an SSD (`C:\darg-test-sandboxes`); a RAM disk works the same once one is installed (needs admin once, not done here). `SandboxTests.The_wait_scale_and_the_sandbox_root_follow_the_environment` pins it.
- `DARG_TEST_WAIT_SCALE=<1 to 20>` stretches every `DargApp.Wait` / `Until` by that factor. `tools/test.ps1` sets it for the integration suite when unset: 1 plus one for every two other runs going (cap 8), and says so.
- Checked on this PC with `DARG_TEST_ROOT=C:\darg-test-sandboxes` and a scale of 3: `SandboxTests` (7) and the five classes that timed out under twelve suites (`SyncNowTests`, `PlannerTests`, `AgentTimingsTests`, `PushTests`, `AgentStoreTests`, 14 tests) pass. **Twelve whole suites were not re-run with these**: that is 4 h of 20 GB of commit, and was judged unsafe above. Until someone runs it with `DARG_TEST_ROOT` set, the card's "same results as a solo run" at twelve is unproven; follow-up WOR-0526 is that run.


### Rerun with the file-write probe (WOR-0461, second try)

2026-12-16, 03:31 to 04:20, other agents' builds running beside. Same set-up as above, after WOR-0472 added the 20-small-file probe: two whole suites (`tools/test.ps1`, three shards each, separate worktrees), a filtered `-Filter AutoSyncCardTests` run and a fourth whole run, `tools/perf/disk-watch.ps1` logging D: beside.

- **The wait holds the runs and says so.** Both whole suites, started at 03:31 with other agents' builds saturating D:, printed `Drive D: is 100% busy, queue 9.0 (and 10.0), 0.0 s to write 20 small files (over 90% and 8 waiting or 2 s to write 20 small files: other test runs are saturating it); waiting for it to drop.` and went ahead after the 20 minutes `-WaitMinutes` allows. The filtered run (03:54) saw D: under the thresholds and did not wait (it passed, 11 tests); the fourth whole run waited for a slot, not the disk, and gave up after 20 minutes. So the disk-wait line was seen on the two suites only.
- **Both suites' integration tests ran together** (04:05 to 04:19; D: averaged 84% busy, queue 6, peak 40 over 04:05 to 04:16 in `disk-watch.log`).
- **AutoSyncCardTests stalls (its 11 tests ran in shard 2 of each suite, read from that shard's `stalls.log` against the .trx times):** suite A 04:11:57 to 04:12:52, 16 stalls, longest **4.7 s**; suite B 04:07:04 to 04:08:15, 22 stalls, longest **8.1 s**. No stall over 60 s anywhere in either suite's six shards: the longest was 33 s (shard 3 of each, 04:11, not in AutoSyncCardTests, which does not run there).
- So the 74 s freeze of the first measurement (D: slow to create files, queue 2 to 4, all six hosts held) did not recur. Not proven gone: this load had the probe's 2 s threshold unmet (0.0 s to write 20 small files at the start), and the earlier freeze was one event in two runs. The 33 s stalls on shard 3 are the largest left; they are not this card's.
- Failures: `WindowsMicrophoneTests.An_open_source_can_be_started_stopped_and_disposed_and_says_when_it_stopped` in both suites (shard 3, and shard 1 of suite A), and one unit test in suite A; none touch this card's work (no code changed).
