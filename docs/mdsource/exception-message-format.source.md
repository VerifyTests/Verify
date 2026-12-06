# Exception Message Format

When a Verify test fails, the exception message is designed to be machine-parsable. This enables tooling (IDE extensions, CI integrations, diff tools) to programmatically extract file paths and take action on verification failures.


## Message Structure

The message has two parts: a **file listing** followed by optional **file content**.


### File Listing

The first line is always the directory:

```
Directory: /path/to/test/project
```

Then zero or more categorized sections, each listing file pairs:

 * **New** - a `.received.` file exists with no corresponding `.verified.` file (first test run or new test).
 * **NotEqual** - both files exist but content differs.
 * **Delete** - a `.verified.` file exists that is no longer produced by any test.
 * **Equal** - both files exist and match (included for completeness when other categories are present).
 * **InlineNew** - an [inline snapshot](inline-snapshots.md) with no expected value yet.
 * **InlineNotEqual** - an inline snapshot whose expected value differs from the result.

File paths in these sections are relative to the reported directory, and keep any subdirectory. `UseUniqueDirectory` and `VerifyDirectory` place snapshots in a subdirectory, so combining the reported directory with the listed path is what rebuilds the full path.

Inline entries use a different shape: a `Source:` line with the absolute source file path and 1 based line number (`path:line`), followed by optional absolute staged file paths:

```
InlineNotEqual:
  - Source: /path/to/MyTests.cs:12
    Received: /path/to/obj/VerifyInline/def.received.txt
    Expected: /path/to/obj/VerifyInline/def.expected.txt
    Patch: /path/to/obj/VerifyInline/def.inlinepatch
```

The staged path lines are omitted when staging was unavailable (build server, or the project does not consume Verify's build props). The `Patch:` file is readable via the DiffEngine `InlinePatchFile` API.


### File Content

After the file listing, a `FileContent:` section includes the text content of new and not-equal files. This section is only present when there are text-based new or not-equal files. Binary files are listed in the file listing but their content is not included.

A not-equal text file shows a `Diff:` of the verified text against the received text, rather than both texts in full. Lines compare exactly, whitespace and case included. When the texts differ only in something a line diff does not see, such as line endings, both texts are shown in full instead.


### Text Diff Format

The diff is produced by [DiffEngine](https://github.com/VerifyTests/DiffEngine)'s `TextDiff.Format`, in one of three formats:

 * `Compact` (the default): the changed lines prefixed with `-` or `+`, each unchanged line next to a change prefixed with its received line number, and `[BOF]` or `[EOF]` where a change touches either end.
 * `Full`: every line, prefixed with `-`, `+` or two spaces.
 * `Minimal`: only the changed lines, prefixed with `-` or `+`.

snippet: VerifyExceptionMessageBuilderTests.NotEqual_TextDiffCompact.verified.txt

The format is set globally:

snippet: UseTextDiffFormat

To show both texts in full, as before diffs were shown, disable the diff:

snippet: DisableTextDiff

This only changes the exception message. Launching a diff tool is controlled separately, by [DisableDiff](/docs/verify-options.md#disablediff).


## Example: All Categories

snippet: ExceptionMessageFormatSamples.AllCategories.verified.txt


### Inline snapshot examples

snippet: ExceptionMessageFormatSamples.InlineNew.verified.txt

snippet: ExceptionMessageFormatSamples.InlineNotEqualWithDelete.verified.txt

Only the first target of a verification is inlined, so one message can carry an inline section and the file sections for the remaining targets together:

snippet: ExceptionMessageFormatSamples.InlineAndFileTogether.verified.txt


### NotEqual with Comparer Message

When a custom comparer provides a message, the content section uses `Compare Result:` instead of a diff or the file content:

snippet: ExceptionMessageFormatSamples.NotEqualWithMessage.verified.txt


### Content Omission

The `FileContent:` section can be suppressed globally:

snippet: OmitContentFromException

This is useful in CI environments where only the file paths are needed.


### Assert-Only and Fail-Fast Modes

When [Assert-Only or Fail-Fast mode](/docs/assert-only-and-fail-fast.md) is active, the exception message intentionally departs from the standard format:

 * **Assert-Only**: File entries omit the `Received:` line (`  - Verified: <path>`) because no `.received.*` file is written to disk. `New:` content entries display `Verified: <path>` followed by `Actual:` and the actual text. Inline content entries label the actual text `Actual:` in place of `Received:`.
 * **Fail-Fast**: The message skips `Directory:` and `FileContent:` entirely and emits a summary line naming the failure kind and path (for example `Verify failed (NotEqual): <verifiedPath>`). Without Assert-Only, a second line names the received file (`Received: <receivedPath>`). For an inline snapshot that was staged, the summary line (`Verify failed (InlineNotEqual): <sourceFile>:<line>`) is followed by the staged `Received:`, `Expected:` and `Patch:` paths, one per line, and then by the hint that no DiffEngineViewer was found.

`Verify.ExceptionParsing.Parser` expects the standard `Directory:` header and `Received:`/`Verified:` pairs for review/accept tooling, so messages produced under `AssertOnly` or `FailFast` are not accepted by the parser.


## Parsing Exception Messages

The [Verify.ExceptionParsing](https://nuget.org/packages/Verify.ExceptionParsing) NuGet package provides a parser for this format.


### Usage

snippet: ExceptionParsing

The `Result` contains:

 * `New` - list of `FilePair` (received and verified paths).
 * `NotEqual` - list of `FilePair`.
 * `Delete` - list of file paths.
 * `Equal` - list of `FilePair`.
 * `InlineNew` - list of `InlineEntry` (source file, line, and optional staged paths).
 * `InlineNotEqual` - list of `InlineEntry`.


### Test Framework Prefixes

Different test frameworks prepend different prefixes to the exception message. The parser handles these automatically:

 * **NUnit**: `VerifyException : Directory: ...`
 * **MSTest**: `Test method ... threw exception:\nVerifyException: Directory: ...`
 * **Other frameworks**: `Directory: ...`
