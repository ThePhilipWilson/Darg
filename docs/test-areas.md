# Which tests a task runs (WOR-0505)

A change doesn't need the whole suite (about 30 minutes of integration tests beside other agents). `tools/test-areas.json` names areas; `tools/test-select.ps1` turns a change into the areas it touches; `tools/test.ps1` runs them.

## Commands

| What | Command |
|---|---|
| The areas this branch touches (against `main`) | `pwsh -File tools/test.ps1 -Changed` (`-Base origin/main` for another base) |
| Named areas | `pwsh -File tools/test.ps1 -Area sync,boards` |
| Unit tests only, of an area | `pwsh -File tools/test.ps1 -Unit -Area leaving` (`-Integration` for the app's) |
| One test or class | `pwsh -File tools/test.ps1 -Filter Send_back` (unchanged) |
| Everything | `pwsh -File tools/test.ps1` |
| What would run, without running it | `pwsh -File tools/test-select.ps1` (`-Files a.cs,b.cs`, `-Area x`) |
| The areas and their test files | `pwsh -File tools/test-select.ps1 -List` |
| Test files in no area | `pwsh -File tools/test-select.ps1 -Audit` |

An area run builds the whole solution (a compile error anywhere still fails), checks the banned-API baseline, takes no test slot (as a `-Filter` run takes none), still waits on memory and disk, and runs the area's classes in both test projects, each as one process. It fails if the areas match no test.

## The areas

`sync`, `boards`, `agents`, `plans`, `phone`, `leaving`, `git`, `projects`, `content`, `app`, `seams` (the outside-call interfaces, fakes' contract tests and architecture rules). An area is a list of name prefixes in `tools/test-areas.json`: a source file (`SyncRound.cs`, `MainViewModel.Sync.cs`) and a test class (`SyncRoundTests`, `SyncPanelTests`) belong to an area when their name starts with one of its prefixes (`Name$` must match whole). A name may be in several areas; both test projects are filtered the same way.

## When it is the whole suite

`-Changed` selects everything, and says which file did, when a change touches:

- a source file in no area (an unknown file is not guessed at);
- shared code, the files in `sharedSource` (`Board`, `Agent`, `Instance`, `MainViewModel` and the like: what many areas call);
- a `.csproj`, `.props`, `Darg.sln`, `tools/test.ps1`, the selector or its map, the fake claude and gh, or a shared test helper (`TwoMachines`, `FastGit`, `DargApp`, `Sandbox`).

Docs, cards and notes alone select nothing. **A commit that touches shared code runs the whole suite (`-Changed` says so) before it is made**; an area run is for work inside one area, and a QA agent runs the whole suite as before.

An area is by name, not by what a file calls: a change inside an area's code that an other area's behaviour leans on isn't traced. When a change reaches across, add `-Area` for the other area too, or run everything.

## The test projects

`tests/Darg.Core.Tests` (unit) and `tests/Darg.Desktop.Tests` (integration) are in `Darg.sln` and both take the area filter. `tests/SeamTrial` (architecture-test trial, SEA-0001) is deliberately not in the solution: `dotnet test tests/SeamTrial`. There is no `Workbench.Core.Tests` any more (the project was renamed `Darg.Core.Tests`). The projects stay whole: a filter, not a split into more projects, picks a subset, since one build and one set of helpers (`TwoMachines`, `DargApp`) serve both.

A new test class takes an area by its name; `TestSelectTests.Every_test_class_is_in_an_area` fails when one fits none, so add its prefix to `tools/test-areas.json`.
