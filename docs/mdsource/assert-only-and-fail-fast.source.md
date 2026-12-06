# Assert-Only and Fail-Fast Modes

Verify provides two orthogonal modes intended for external runners — such as mutation testers, read-only CI sandboxes, and parallel test-retry runners — that want zero disk/IPC side effects and fast failure on mismatch.


## Assert-Only Mode

In Assert-Only mode, Verify runs as a pure read-only assertion with zero disk or IPC side effects:

 * Never writes, modifies, or deletes any `.received.*`, `.verified.*`, inline `.cs`/`.fs` source file, directory, or intermediate metadata under `obj/` (`VerifyReceived`, `VerifyDelete`, `VerifyInline`, `VerifyInlineSwitch`, `VerifyDangling`).
 * Never invokes external diff tools, DiffEngineTray/DiffEngineViewer IPC, clipboard integration, test attachments, process lock killing, or review/accept callbacks (`OnFirstVerify`, `OnVerifyMismatch`, `OnDelete`). Lifecycle callbacks registered via `OnVerify(before, after)` still execute.
 * Overrides both global `VerifierSettings.AutoVerify` and per-test `VerifySettings.AutoVerify`.
 * Skips prefix uniqueness tracking (`PrefixUnique`) so the same verification can rerun repeatedly in-process without throwing.
 * Missing snapshot directories fail cleanly as `New` without creating directories on disk.
 * Exception messages omit `Received:` file path entries since no `.received.*` files are written, while retaining normal `FileContent:` diffs unless `OmitContentFromException` or `FailFast` is also enabled.

### Enable Assert-Only

Enable globally from a module initializer:

snippet: AssertOnly

Or via the `Verify_AssertOnly` environment variable.


## Fail-Fast Mode

In Fail-Fast mode, Verify short-circuits on the first mismatch or missing snapshot and throws a minimal exception:

 * Defers scanning for existing `.verified.*` files until all targets match, skipping that scan on failing tests while still catching stale `.verified.*` files when all targets pass. Without `AssertOnly`, stale `.received.*` files are still cleaned up when each verification starts, which enumerates the snapshot directory.
 * Stops multi-target verification immediately after the first target that is not equal, disposing any remaining unconsumed target streams cleanly. Targets that were not compared still count as in use, so a delete raised for one of them by an earlier run is withdrawn.
 * Skips `VerifyExceptionMessageBuilder` and `TextDiff` line-diff computation, throwing a concise `VerifyException` naming the failure kind (`New`, `NotEqual`, `Delete`, `InlineNew`, or `InlineNotEqual`) and the verified path (or inline `source:line`). Without `AssertOnly`, a second line names the `.received.*` file. When `AutoVerify` accepted part of the verification, the message names what is still failing.
 * When used without `AssertOnly`, the single failing target is still written and reported before throwing, and short-circuiting is bypassed if `AutoVerify` is configured so all targets can be accepted in a single run.

### Enable Fail-Fast

Enable globally from a module initializer:

snippet: FailFast

Or via the `Verify_FailFast` environment variable.


## Environment Variables

Both `Verify_AssertOnly` and `Verify_FailFast` parse boolean values leniently (case-insensitive, trimmed):

 * Truthy: `true`, `1`, `yes`, `on`
 * Falsy: `false`, `0`, `no`, `off`, empty, or unset
 * Any other value fails every verification with an exception naming the variable. It is not treated as `false`, since a typo would otherwise drop a run that is meant to be read-only back to writing files without any sign.

Both modes are orthogonal and can be enabled independently or together:

```bash
Verify_AssertOnly=true Verify_FailFast=true dotnet test
```
