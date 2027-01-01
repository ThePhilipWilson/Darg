# Principles

The index an agent gets in its briefing is `Principles.Briefing` (`src/Darg.Core/Principles.cs`), one line each. This is the full text, read by path only when a principle applies. From pstack's poteto-mode. If a principle changed a decision, the report names it.

## 1. Attack the premise after two failed fixes

Two attempts that fail are one piece of evidence: the model of the problem is wrong. Stop patching. List what you assumed (the input, the state, the version, what runs first), test each assumption directly, and start again from the one that fails. A third variant of the same fix is the same bet.

## 2. Build the lever

When a claim needs proof (it is faster, it no longer happens, the output matches), write the script or tool that shows it and that a reviewer can rerun, and point at it. A number you typed from memory is not a lever.

## 3. Explain the number before trusting a measurement

A measurement you cannot explain is noise or a bug in the measurement. Before building on it, say why it is that value: what it counts, what it excludes, what would move it. A surprising result is checked for a broken probe first.

## 4. Fix root causes; a guard is a fix only when the state is legitimate

A null check, retry or clamp fixes the bug only if the guarded state is a valid one the code should handle. If the state should never exist, the guard hides the cause: find what produced it and stop that.

## 5. Separate before serialising shared state

When several things share one resource (a file, a lock, a process, a queue) and contend, first ask whether they need to share it. Give each its own, or split what they touch. Put a lock or a queue around it only for what can't be separated.

## 6. Make operations idempotent

Run twice must equal run once: a retry, a resumed sync, a second click, a restart mid-way. Write the end state (set, ensure, upsert), not the step (append, increment, toggle), or check for the end state first.

## 7. Test behaviour, not implementation

A test asserts what the code does for a caller, through the interface a caller uses. It survives a refactor that keeps behaviour and fails when behaviour breaks. A test that mirrors the code's steps passes while the feature is wrong and fails when nothing is.
