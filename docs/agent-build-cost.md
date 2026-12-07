# What an agent's own builds and test suites cost (WOR-0299)

[agent-cost.md](agent-cost.md) (WOR-0292) measured a live agent and left its builds and test suites out. Measured
2026-12-05 on the PC (Ryzen 7 5800X, 16 threads, 32 GB, commit limit 44.4 GB), in a fresh worktree of this repo, with
two new scripts: `tools/perf/build-cost.ps1` (runs one command and samples it and everything it starts every 250 ms:
processes, private bytes, working set, CPU from handles held open, machine commit) and `tools/perf/slot-sim.ps1`
(starts N copies of the real `tools/test.ps1` at once with the work swapped for a stand-in that commits memory, to see
the slots and the commit wait under many agents). Raw rows are in `.shots/build-cost/*.json` and `.shots/slot-sim/`.

**Read the numbers with this in mind:** about 12 other agents were live on the machine the whole time, building,
testing and holding the test slots. Per-tree numbers (processes, private bytes, CPU) are the tree's own and are
reliable; wall times and machine commit are not (the commit rise includes whatever else started). The first run of
the unit suite measured 3,500 CPU seconds, which was wrong: a recycled parent process id made other agents' processes
look like children. `build-cost.ps1` now takes a process as a child only if it started after its parent.

## The short answer

- **One suite is about 2 GB and one core; one cold build is 1.8 GB and 3 cores for 40 seconds.** Neither is large next
  to 12 live agents (5.6 GB, 4 processes each). What hurts is how many run at once and how long a suite takes under
  load: the integration suite, quoted at 3 minutes, took **17 minutes** here (1,040 s) with 2 failures out of 533, both
  timing under load (both pass alone: 8 s and 23 s).
- **The slots hold; the commit wait never fires.** 12 simultaneous `test.ps1` runs on 2 slots never had more than 2
  working at once, and the commit rose by the 2 stand-ins' worth. But the commit gate's 85% is 38.7 GB, and with 12
  agents live the machine sat at 37 to 54% (17 to 24.5 GB): headroom for about 7 more suites, so the slots trip first
  and the gate never has.
- **What doesn't hold:** (1) a run that waits more than 20 minutes gives up with exit 1, and waiting is not first come
  first served; (2) a third of agents never go through the slots at all: of this project's 88 saved agents with shell
  calls, 66 ran `tools/test.ps1` (174 calls), 31 ran `dotnet test` directly (76 calls) and 12 `dotnet build` (30
  calls), and none of those direct calls takes a slot or checks commit.

## Measured: one build, one suite

| what | wall | CPU (all processes) | avg cores | processes started / peak at once | peak private (tree) | peak working set |
|---|---|---|---|---|---|---|
| `dotnet build Darg.sln`, first build in a new worktree | 42 s | 135 s (VBCSCompiler 101 s, dotnet 33 s) | 3.2 | 14 / 14 | 1,792 MB | 2,306 MB |
| the same, nothing changed | 5.8 s | 14 s | 2.4 | 10 / 10 | 306 MB | 661 MB |
| `test.ps1 -Unit` (1,718 tests; build, then tests) | 94 s of tests (the wall of 647 s was mostly waiting for a slot) | 116 s (testhost 47 s, git 27 s) | about 1.2 while running | 1,367 / 28 | 768 MB | 852 MB |
| `test.ps1 -Integration` (533 tests, 2 shards) | 1,040 s | 983 s (the test host 880 s, git 24 s, python 21 s) | 0.9 | 2,346 / 29 | 2,032 MB | 1,791 MB |

- The compiler server (VBCSCompiler) is shared by every build of the same SDK and stays resident afterwards
  (620 MB private when looked at, 215 s of CPU so far); it is one process for all worktrees, so it is not a per-agent
  cost. `test.ps1` already passes `-nodeReuse:false`, so no MSBuild workers are left behind.
- The suites are process-heavy rather than CPU-heavy: 1,367 processes for the unit tests (git is most of them: 8 at
  once, 5 `git-receive-pack`) and 2,346 for the integration tests (conhost, cmd, python for fake claude, 3 test hosts at
  the peak). Each process is short; the peak memory is the test hosts and the fake agents.
- The two shards together peaked at 2.0 GB private (I didn't split it per shard), in line with WOR-0170's
  "near 1.7 GB".
- The commit rise I saw during a suite was 3.6 GB machine-wide (21.0 to 24.5 GB), against 2.0 GB for the tree: the
  rest was other agents. The first build in a worktree costs 10 times the CPU of a rebuild, and every card starts in a
  new worktree: **12 agents each starting a card is 12 cold builds, about 1,600 CPU seconds, before any test**.

## Measured: do the slots and the commit wait hold up?

12 runs of the real `test.ps1` at once, 2 slots, each stand-in committing 1,700 MB for 20 s (slot files in a private
folder, so the real ones weren't touched):

| run | waited | run | waited |
|---|---|---|---|
| r1 | 2 s | r7 | 45 s |
| r2 | 2 s | r8 | 66 s |
| r3 | 24 s | r9 | 45 s |
| r4 | 88 s | r10 | 66 s |
| r5 | 24 s | r11 | 87 s |
| r6 | 109 s | r12 | 108 s |

- **Concurrency held:** the most at work at once was 2, and the machine's commit rose 2.2 GB for two 1.7 GB
  stand-ins. Without the slots 12 of them would have been 20 GB (12 real suites at 2 GB: 24 GB, and 12 cold builds
  at 1.8 GB: 22 GB).
- **Not first come first served:** every run polls every 3 s and takes any free slot. r4 (started 4th) waited 88 s
  while r12 waited 108 s and r6 109 s; with long waits an early arrival can be passed by many later ones, and the 20
  minute give-up counts from its own start.
- **The wait limit is the failure:** a run that hasn't a slot after `-WaitMinutes` (default 20) exits 1 with "All 2
  test slots on this machine have been busy for 20 min". With 1 slot and a 40 s hold and a 1 minute limit, runs 3 and 4
  of 4 gave up having never started. The exit code is the one a failed test gives. At a suite's measured 17 minutes
  under load, 2 slots let the 3rd and 4th waiters in at 17 minutes and send the 5th to 12th away at 20; at its quoted 3
  minutes none of 12 would give up. My own unit run waited for a slot for most of 9 minutes while
  two other agents' suites held both.
- **The commit wait works but is checked once:** with the gate at 1% three runs printed "The machine's memory is 48%
  committed (over 1%); waiting", then gave up at the limit with exit 1, never starting work. It looks only at the
  moment of entry: two runs let through at the same instant both then ramp up (at most one slot's worth of overshoot,
  about 2 GB, with 2 slots). Real commit with 12 agents live: 17 to 24.5 GB of 44.4 GB, so the 85% line (38.7 GB) is
  14 GB away.
- Slot files keep the text of their last holder after it lets go (only the lock says who holds one now), which only
  shows if someone reads them by hand.
- **Since WOR-0329 the line is first come, first served** (option 1 below): each run takes a numbered ticket
  (`ticket-<n>.lock`, held open and deleted on close, so a killed run leaves the line) before anything else, only the
  run with no live ticket below its own tries for a slot, and the waiting line says where it stands ("3rd in line, 2
  waiting ahead of it (ticket 6)"). `-WaitMinutes` now counts from the last time anything moved (a slot changing hands,
  a place gained), so a run gives up only when the line is stuck. `slot-sim.ps1 -Runs 8 -Slots 2 -HoldSeconds 20
  -WaitMinutes 1 -MB 50 -CommitPct 100` on 2026-12-06: every run started in ticket order, none gave up, and the last
  two started at 61 and 68 s, past the 1 minute limit. Not done: a separate exit code for a limit.
  Run again on 2026-12-07 with `-StaggerMs 0` (every run asking at once, 10 runs on 2 slots and 6 on 3) after two
  fixes: a ticket file is now made while the counter is still held (made after, a run numbered next could look in
  between, see nothing below it and take the slot), and the sim logs each run to a file of its own (runs appending to
  one log overwrote each other's lines, so a run read as never started). In order and none gave up. Without
  `-CommitPct 100` on a machine already over 85% committed, every run takes its slot in turn and then gives up at the
  commit wait: the report says "can't tell" when too few start to judge the order.

## The options, ranked

Saving is for 12 agents at once. Effort: S under a day, M a day or two, L more.

| # | option | saving | effort | notes |
|---|---|---|---|---|
| 1 | **Make waiting for a slot first come first served and not a failure** (done in WOR-0329, but the exit code) | no agent gives up on a suite it queued for; stops the order being luck | S | A ticket per run in the slot folder (a file named by start time and pid), a run takes a free slot only when it is first in line, and one whose process has gone leaves the line. Raise the 20-minute limit (say 90) and print "waiting, n in front". Exit 75 or a message on its own line for a limit, so an agent doesn't report it as a failing test. |
| 2 | **Send direct `dotnet test` and `dotnet build` through the same slots** | the cap would cover a third of agents' runs that nothing covers now: 107 direct calls in 88 agents | S to M | CLAUDE.md already says to use `tools/test.ps1`, and 31 agents didn't. A `-NoTest` mode of `test.ps1` for the build alone (no suite) gives them an allowed way to build; then a PreToolUse hook (in `~/.claude`, through its README and the hook-validator) refuses `dotnet test` and `dotnet build` of this solution with "use tools/test.ps1". A build alone is 1.8 GB and 3 cores for 40 s cold, 0.3 GB warm, so it needs no slot when warm: count only a cold one if that is easy, else let builds through and slot suites. |
| 3 | **Seed a new worktree with a built tree** | up to ~120 s of CPU and ~1.5 GB peak per new card (the cold build is 135 s against 14 s) | M | Copy `bin` and `obj` from a built tree before the first build; `obj` holds absolute paths in its restore files, so the build restores again and keeps most of its output: measure how much before taking it. Not tested here. |
| 4 | Fewer processes in the suites | the unit suite's 1,367 processes are mostly git; the integration suite's 2,346 mostly cmd, conhost and python | M | Not a memory saving (each is short) but a CPU one, and what makes a suite slow under load. The integration tests already copy one template repo (WOR-0226); the same for the unit tests' repos would take most of the git. |
| 5 | Count the next run's cost in the commit check | closes the check-then-ramp overshoot (about 2 GB) | S | Wait while `used + 2.5 GB` is over the line, not `used`. Worth doing with 4 only if the line is ever near. |
| 6 | More slots (`DARG_TEST_SLOTS` 3 or 4) | shorter waits; each slot is about 2 GB and one core | none | **Not yet:** the suites already ran 5 times slower than quoted under today's load (hooks, other builds), and 2 failures came from it. Measure again after the hook cut (WOR-0293), with `slot-sim.ps1` and `build-cost.ps1`; memory isn't the reason to hold back (14 GB of headroom), CPU is. |
| 7 | Leave the commit gate as it is | | none | It is cheap and right for the day commit is the problem (the 2026-11-20 bluescreen). It did not matter at 12 agents. |

## The plan

1. Option 1, first: the one place the machine-wide gate turns a wait into a failed task.
2. Option 2 with its `-NoTest` mode: gets the direct runs under the same cap. Do 1 first so what is newly queued waits fairly.
3. Measure again after WOR-0293 (hooks) lands: `pwsh -NoProfile -File tools/perf/build-cost.ps1 -Name x -Command 'pwsh -NoProfile -File tools/test.ps1 -Integration'` for the suite's time under load, then option 6 if it is back near 3 minutes.
4. Options 3 and 4 only if the cold builds or the process counts still stand out afterwards.

Not measured: the emulator and the Android build (`tools/android.ps1`), which WOR-0170 already limits to one; a
live Darg copy's own cost beside the suites; how many of the 107 direct `dotnet` calls ran a whole suite (the saved
steps keep only a command's first 150 characters, so a filter after that isn't visible).
