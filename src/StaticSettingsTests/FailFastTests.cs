using DiffEngine;

// Lives here, rather than in Verify.Tests, since FailFast is a static setting, and this
// project runs serially with BaseTest resetting VerifierSettings between tests.
[SuppressMessage("Performance", "CA1857:A constant is expected for the parameter")]
public class FailFastTests :
    BaseTest,
    IDisposable
{
    List<FilePair> launchedDiffs = [];
    List<string> settledDeletes = [];
    List<InlinePatch> queuedInlines = [];
    List<(string Received, string Verified)> killedDiffs = [];
    List<(string Received, string Expected)> launchedStaged = [];
    Func<FilePair, string?, Task> originalLaunchDiff = VerifyEngine.LaunchDiff;
    Action<string, string> originalKillDiff = VerifyEngine.KillDiff;
    Func<string, string?, Task> originalAddDelete = RaisedDeletes.AddDelete;
    Action<string> originalSettleDelete = RaisedDeletes.SettleDelete;
    Func<InlinePatch, Task<InlineResult>> originalAddInline = InlineEngine.AddInline;
    Func<string, string, Task> originalLaunchStaged = InlineEngine.LaunchStaged;
    bool originalDiffRunnerDisabled = DiffRunner.Disabled;

    public FailFastTests()
    {
        VerifyEngine.LaunchDiff = (file, _) =>
        {
            launchedDiffs.Add(file);
            return Task.CompletedTask;
        };
        VerifyEngine.KillDiff = (received, verified) => killedDiffs.Add((received, verified));
        RaisedDeletes.AddDelete = (_, _) => Task.CompletedTask;
        RaisedDeletes.SettleDelete = _ => settledDeletes.Add(_);
        InlineEngine.AddInline = _ =>
        {
            queuedInlines.Add(_);
            return Task.FromResult(InlineResult.Queued);
        };
        InlineEngine.LaunchStaged = (received, expected) =>
        {
            launchedStaged.Add((received, expected));
            return Task.CompletedTask;
        };
        BuildServerDetector.Detected = false;
        DiffRunner.Disabled = false;
    }

    public void Dispose()
    {
        VerifyEngine.LaunchDiff = originalLaunchDiff;
        VerifyEngine.KillDiff = originalKillDiff;
        RaisedDeletes.AddDelete = originalAddDelete;
        RaisedDeletes.SettleDelete = originalSettleDelete;
        InlineEngine.AddInline = originalAddInline;
        InlineEngine.LaunchStaged = originalLaunchStaged;
        DiffRunner.Disabled = originalDiffRunnerDisabled;
    }

    sealed class FailingDisposeStream(byte[] data) :
        MemoryStream(data)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            throw new IOException("dispose failed");
        }
    }

    sealed class TrackingStream(byte[] data) :
        MemoryStream(data)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task MultiTargetStopsAfterFirstMismatchAndDisposesSkippedStreams()
    {
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("Multi#first.verified.txt");
        var secondVerified = temp.BuildPath("Multi#second.verified.bin");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllBytesAsync(secondVerified, [1, 2, 3]);

        var firstComparerCalls = 0;
        var secondComparerCalls = 0;

        var settings = Settings(temp);
        settings.UseFileName("Multi");
        settings.UseStringComparer(
            (_, _, _) =>
            {
                firstComparerCalls++;
                return Task.FromResult(CompareResult.NotEqual("first mismatch"));
            },
            "txt");
        settings.UseStreamComparer(
            (_, _, _) =>
            {
                secondComparerCalls++;
                return Task.FromResult(CompareResult.Equal);
            },
            "bin");

        var secondStream = new TrackingStream([1, 2, 4]);
        Target[] targets =
        [
            new("txt", "actual1", "first"),
            new("bin", secondStream, "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Equal(1, firstComparerCalls);
        Assert.Equal(0, secondComparerCalls);
        Assert.True(secondStream.Disposed);
        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(firstVerified, exception.Message);
        Assert.DoesNotContain(secondVerified, exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        Assert.DoesNotContain("FileContent:", exception.Message);
    }

    [Fact]
    public async Task MultiTargetInlineMismatchSkipsSubsequentFileTargets()
    {
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var secondVerified = temp.BuildPath("InlineMulti#second.verified.bin");
        await File.WriteAllBytesAsync(secondVerified, [1, 2, 3]);

        var secondComparerCalls = 0;
        var sourceFile = temp.BuildPath("InlineMulti.cs");
        await File.WriteAllTextAsync(sourceFile, "// fake");

        var settings = Settings(temp);
        settings.UseFileName("InlineMulti");
        settings.Snapshot("expected", sourceFile, 12, "\"expected\"");
        settings.UseStreamComparer(
            (_, _, _) =>
            {
                secondComparerCalls++;
                return Task.FromResult(CompareResult.Equal);
            },
            "bin");

        var secondStream = new TrackingStream([1, 2, 4]);
        Target[] targets =
        [
            new("txt", "actual"),
            new("bin", secondStream, "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Equal(0, secondComparerCalls);
        Assert.True(secondStream.Disposed);
        Assert.Contains("InlineNotEqual", exception.Message);
        Assert.Contains($"{sourceFile}:12", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        Assert.DoesNotContain("FileContent:", exception.Message);
    }

    [Fact]
    public async Task LazyFindVerifiedSkippedOnMismatchAndMaterializedOnPass()
    {
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var verified = temp.BuildPath("Lazy.verified.txt");
        var received = temp.BuildPath("Lazy.received.txt");
        var settings = Settings(temp);

        FilePair GetFile(Target target) =>
            new(target.Extension, received, verified, target.IsString);

        FilePair GetIndexedFile(Target target, string index) =>
            new(target.Extension, temp.BuildPath($"Lazy#{index}.received.{target.Extension}"), temp.BuildPath($"Lazy#{index}.verified.{target.Extension}"), target.IsString);

        // 1. Single target New -> findVerifiedFiles must NOT be called
        var newFindCalls = 0;
        var newEngine = new VerifyEngine(
            temp.Path,
            settings,
            () =>
            {
                newFindCalls++;
                return [];
            },
            GetFile,
            GetIndexedFile,
            nameof(FailFastTests),
            nameof(LazyFindVerifiedSkippedOnMismatchAndMaterializedOnPass));
        await newEngine.HandleResults([new("txt", "actual")]);
        Assert.Equal(0, newFindCalls);
        await Assert.ThrowsAsync<VerifyException>(newEngine.ThrowIfRequired);
        Assert.Equal(0, newFindCalls);

        // 2. Single target NotEqual -> findVerifiedFiles must NOT be called
        await File.WriteAllTextAsync(verified, "expected");
        var mismatchFindCalls = 0;
        var mismatchEngine = new VerifyEngine(
            temp.Path,
            settings,
            () =>
            {
                mismatchFindCalls++;
                return [verified];
            },
            GetFile,
            GetIndexedFile,
            nameof(FailFastTests),
            nameof(LazyFindVerifiedSkippedOnMismatchAndMaterializedOnPass));
        await mismatchEngine.HandleResults([new("txt", "actual")]);
        Assert.Equal(0, mismatchFindCalls);
        await Assert.ThrowsAsync<VerifyException>(mismatchEngine.ThrowIfRequired);
        Assert.Equal(0, mismatchFindCalls);

        // 3. Multi-target mismatch -> findVerifiedFiles must NOT be called
        var multiFindCalls = 0;
        var multiEngine = new VerifyEngine(
            temp.Path,
            settings,
            () =>
            {
                multiFindCalls++;
                return [verified];
            },
            GetFile,
            GetIndexedFile,
            nameof(FailFastTests),
            nameof(LazyFindVerifiedSkippedOnMismatchAndMaterializedOnPass));
        await multiEngine.HandleResults([new("txt", "actual1"), new("txt", "actual2")]);
        Assert.Equal(0, multiFindCalls);
        await Assert.ThrowsAsync<VerifyException>(multiEngine.ThrowIfRequired);
        Assert.Equal(0, multiFindCalls);

        // 4. Single target Equal -> findVerifiedFiles IS called once and catches stale verified files
        var stale = temp.BuildPath("Lazy#stale.verified.txt");
        var passFindCalls = 0;
        var passEngine = new VerifyEngine(
            temp.Path,
            settings,
            () =>
            {
                passFindCalls++;
                return [verified, stale];
            },
            GetFile,
            GetIndexedFile,
            nameof(FailFastTests),
            nameof(LazyFindVerifiedSkippedOnMismatchAndMaterializedOnPass));
        await passEngine.HandleResults([new("txt", "expected")]);
        Assert.Equal(1, passFindCalls);
        var deleteException = await Assert.ThrowsAsync<VerifyException>(passEngine.ThrowIfRequired);
        Assert.Contains("Delete", deleteException.Message);
        Assert.Contains(stale, deleteException.Message);
    }

    [Fact]
    public async Task StaleVerifiedFileStillCaughtEndToEndWhenAllTargetsPass()
    {
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var verified = VerifiedPath(temp);
        var stale = temp.BuildPath($"{nameof(FailFastTests)}.{nameof(StaleVerifiedFileStillCaughtEndToEndWhenAllTargetsPass)}#stale.verified.txt");
        await File.WriteAllTextAsync(verified, "expected");
        await File.WriteAllTextAsync(stale, "stale");

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("expected", Settings(temp)));

        Assert.Contains("Delete", exception.Message);
        Assert.Contains(stale, exception.Message);
        Assert.DoesNotContain("FileContent:", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
    }

    [Fact]
    public async Task MinimalExceptionForNewStandaloneAndWithAssertOnly()
    {
        using var temp = new TempDirectory();
        var verified = temp.BuildPath("NewCase.verified.txt");
        var received = temp.BuildPath("NewCase.received.txt");

        // Standalone FailFast
        VerifierSettings.FailFast();
        var standaloneSettings = Settings(temp);
        standaloneSettings.UseFileName("NewCase");
        standaloneSettings.DisableDiff();
        var standaloneException = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual content", standaloneSettings));

        Assert.Contains("New", standaloneException.Message);
        Assert.Contains(verified, standaloneException.Message);
        Assert.DoesNotContain("FileContent:", standaloneException.Message);
        Assert.DoesNotContain("actual content", standaloneException.Message);
        Assert.True(File.Exists(received));

        // Reset and run combined FailFast + AssertOnly
        File.Delete(received);
        VerifierSettings.Reset();
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        var combinedSettings = Settings(temp);
        combinedSettings.UseFileName("NewCase");
        var combinedException = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual content", combinedSettings));

        Assert.Contains("New", combinedException.Message);
        Assert.Contains(verified, combinedException.Message);
        Assert.DoesNotContain(".received.", combinedException.Message);
        Assert.DoesNotContain("Received:", combinedException.Message);
        Assert.DoesNotContain("FileContent:", combinedException.Message);
        Assert.DoesNotContain("actual content", combinedException.Message);
        Assert.False(File.Exists(received));
    }

    [Fact]
    public async Task MinimalExceptionForNotEqualStandaloneAndWithAssertOnly()
    {
        using var temp = new TempDirectory();
        var verified = temp.BuildPath("NotEqualCase.verified.txt");
        var received = temp.BuildPath("NotEqualCase.received.txt");
        await File.WriteAllTextAsync(verified, "line1\nline2\nline3");

        // Standalone FailFast
        VerifierSettings.FailFast();
        var standaloneSettings = Settings(temp);
        standaloneSettings.UseFileName("NotEqualCase");
        standaloneSettings.DisableDiff();
        var standaloneException = await Assert.ThrowsAsync<VerifyException>(() => Verify("line1\nchanged\nline3", standaloneSettings));

        Assert.Contains("NotEqual", standaloneException.Message);
        Assert.Contains(verified, standaloneException.Message);
        Assert.DoesNotContain("FileContent:", standaloneException.Message);
        Assert.DoesNotContain("Diff:", standaloneException.Message);
        Assert.DoesNotContain("changed", standaloneException.Message);
        Assert.True(File.Exists(received));

        // Combined FailFast + AssertOnly
        File.Delete(received);
        VerifierSettings.Reset();
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        var combinedSettings = Settings(temp);
        combinedSettings.UseFileName("NotEqualCase");
        var combinedException = await Assert.ThrowsAsync<VerifyException>(() => Verify("line1\nchanged\nline3", combinedSettings));

        Assert.Contains("NotEqual", combinedException.Message);
        Assert.Contains(verified, combinedException.Message);
        Assert.DoesNotContain(".received.", combinedException.Message);
        Assert.DoesNotContain("Received:", combinedException.Message);
        Assert.DoesNotContain("FileContent:", combinedException.Message);
        Assert.DoesNotContain("Diff:", combinedException.Message);
        Assert.False(File.Exists(received));
    }

    [Fact]
    public async Task MinimalExceptionForInlineNewAndInlineNotEqual()
    {
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var sourceFile = temp.BuildPath("InlineFailFast.cs");
        await File.WriteAllTextAsync(sourceFile, "// fake");

        // InlineNew
        var newSettings = Settings(temp);
        newSettings.Snapshot(null, sourceFile, 7, null);
        var newException = await Assert.ThrowsAsync<VerifyException>(() => Verify("some output", newSettings));
        Assert.Contains("InlineNew", newException.Message);
        Assert.Contains($"{sourceFile}:7", newException.Message);
        Assert.DoesNotContain("some output", newException.Message);
        Assert.DoesNotContain("FileContent:", newException.Message);
        Assert.DoesNotContain(".received.", newException.Message);

        // InlineNotEqual
        var mismatchSettings = Settings(temp);
        mismatchSettings.Snapshot("expected output", sourceFile, 19, "\"expected output\"");
        var mismatchException = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual output", mismatchSettings));
        Assert.Contains("InlineNotEqual", mismatchException.Message);
        Assert.Contains($"{sourceFile}:19", mismatchException.Message);
        Assert.DoesNotContain("expected output", mismatchException.Message);
        Assert.DoesNotContain("actual output", mismatchException.Message);
        Assert.DoesNotContain("FileContent:", mismatchException.Message);
        Assert.DoesNotContain(".received.", mismatchException.Message);
    }

    /// <summary>
    /// The inline tests above also turn AssertOnly on, and that turns the inline engine's diff off,
    /// so none of them reaches the queue. On its own FailFast only shortens the message: the
    /// failing snapshot is still handed over for review, which is the only way it gets accepted.
    /// </summary>
    [Fact]
    public async Task StandaloneFailFastStillQueuesTheFailingInlineSnapshot()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();
        // Deliberately not this file: the verifies below queue a patch, and pointing it at real
        // source would let an accept rewrite it
        var sourceFile = temp.BuildPath("InlineStandalone.cs");
        await File.WriteAllTextAsync(sourceFile, "// fake");

        // InlineNew
        var newSettings = Settings(temp);
        newSettings.Snapshot(null, sourceFile, 7, null);
        var newException = await Assert.ThrowsAsync<VerifyException>(() => Verify("some output", newSettings));

        Assert.Contains("InlineNew", newException.Message);
        Assert.Contains($"{sourceFile}:7", newException.Message);
        Assert.DoesNotContain("some output", newException.Message);
        Assert.DoesNotContain("FileContent:", newException.Message);
        var newPatch = Assert.Single(queuedInlines);
        Assert.Equal(sourceFile, newPatch.SourceFile);
        Assert.Equal(7, newPatch.LineHint);
        Assert.Equal("some output", newPatch.NewContent);
        Assert.Null(newPatch.OriginalValue);

        // InlineNotEqual
        queuedInlines.Clear();
        var mismatchSettings = Settings(temp);
        mismatchSettings.Snapshot("expected output", sourceFile, 19, "\"expected output\"");
        var mismatchException = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual output", mismatchSettings));

        Assert.Contains("InlineNotEqual", mismatchException.Message);
        Assert.Contains($"{sourceFile}:19", mismatchException.Message);
        Assert.DoesNotContain("expected output", mismatchException.Message);
        Assert.DoesNotContain("actual output", mismatchException.Message);
        Assert.DoesNotContain("FileContent:", mismatchException.Message);
        var mismatchPatch = Assert.Single(queuedInlines);
        Assert.Equal(sourceFile, mismatchPatch.SourceFile);
        Assert.Equal(19, mismatchPatch.LineHint);
        Assert.Equal("actual output", mismatchPatch.NewContent);
        Assert.Equal("expected output", mismatchPatch.OriginalValue);

        // An inline snapshot has no received file, so the queue is all either failure left behind
        Assert.Empty(launchedDiffs);
        Assert.Equal([sourceFile], Directory.GetFiles(temp.Path));
    }

    /// <summary>
    /// The inlined target is compared ahead of the file targets, so a stop there leaves them
    /// uncompared: nothing of theirs is written or opened, and the snapshot that failed is the one
    /// thing put up for review.
    /// </summary>
    [Fact]
    public async Task StandaloneFailFastInlineMismatchQueuesOnlyTheInlineTarget()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var secondVerified = temp.BuildPath("InlineMultiStandalone#second.verified.bin");
        await File.WriteAllBytesAsync(secondVerified, [1, 2, 3]);

        var secondComparerCalls = 0;
        var sourceFile = temp.BuildPath("InlineMultiStandalone.cs");
        await File.WriteAllTextAsync(sourceFile, "// fake");

        var settings = Settings(temp);
        settings.UseFileName("InlineMultiStandalone");
        settings.Snapshot("expected", sourceFile, 12, "\"expected\"");
        settings.UseStreamComparer(
            (_, _, _) =>
            {
                secondComparerCalls++;
                return Task.FromResult(CompareResult.Equal);
            },
            "bin");

        var secondStream = new TrackingStream([1, 2, 4]);
        Target[] targets =
        [
            new("txt", "actual"),
            new("bin", secondStream, "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Equal(0, secondComparerCalls);
        Assert.True(secondStream.Disposed);
        Assert.Contains("InlineNotEqual", exception.Message);
        Assert.Contains($"{sourceFile}:12", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        var patch = Assert.Single(queuedInlines);
        Assert.Equal(sourceFile, patch.SourceFile);
        Assert.Equal(12, patch.LineHint);
        Assert.Equal("actual", patch.NewContent);
        Assert.Empty(launchedDiffs);
        // What was there to begin with, so no received file under any name for the skipped target
        Assert.Equal(
            [secondVerified, sourceFile],
            Directory.GetFiles(temp.Path).OrderBy(_ => _, StringComparer.Ordinal));
    }

    /// <summary>
    /// With no viewer to take it, the snapshot is staged to files instead, and those are then the
    /// only way to it. The short message names them, as it names the received file of a file
    /// target, and says why nothing was opened for review.
    /// </summary>
    [Fact]
    public async Task StandaloneFailFastNamesTheStagedFilesWhenThereIsNoViewer()
    {
        VerifierSettings.FailFast();
        InlineEngine.AddInline = _ => Task.FromResult(InlineResult.NoViewerFound);
        using var temp = new TempDirectory();
        var sourceFile = temp.BuildPath("InlineStaged.cs");
        await File.WriteAllTextAsync(sourceFile, "// fake");

        var settings = Settings(temp);
        settings.Snapshot("expected output", sourceFile, 19, "\"expected output\"");
        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual output", settings));

        var (received, expected) = Assert.Single(launchedStaged);
        var patch = $"{received[..^".received.txt".Length]}.inlinepatch";
        try
        {
            Assert.StartsWith(
                $"Verify failed (InlineNotEqual): {sourceFile}:19\nReceived: {received}\nExpected: {expected}\nPatch: {patch}\nNo DiffEngineViewer was found",
                exception.Message);
            // Named rather than shown: the content is in the files
            Assert.DoesNotContain("actual output", exception.Message);
            Assert.DoesNotContain("FileContent:", exception.Message);
            Assert.Equal("actual output", await File.ReadAllTextAsync(received));
            Assert.Equal("expected output", await File.ReadAllTextAsync(expected));
            Assert.True(File.Exists(patch));
        }
        finally
        {
            // Staged under obj, which outlives the temp directory
            File.Delete(received);
            File.Delete(expected);
            File.Delete(patch);
        }
    }

    [Fact]
    public async Task StandaloneFailFastStillReportsSingleFailingTarget()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("Standalone#first.verified.txt");
        var firstReceived = temp.BuildPath("Standalone#first.received.txt");
        var secondVerified = temp.BuildPath("Standalone#second.verified.txt");
        var secondReceived = temp.BuildPath("Standalone#second.received.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllTextAsync(secondVerified, "expected2");

        var mismatchFiles = new List<string>();
        var settings = Settings(temp);
        settings.UseFileName("Standalone");
        settings.OnVerifyMismatch((pair, _, _) =>
        {
            mismatchFiles.Add(pair.VerifiedPath);
            return Task.CompletedTask;
        });

        Target[] targets =
        [
            new("txt", "actual1", "first"),
            new("txt", "actual2", "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(firstVerified, exception.Message);
        Assert.True(File.Exists(firstReceived));
        Assert.False(File.Exists(secondReceived));
        Assert.Equal([firstVerified], mismatchFiles);
        var launched = Assert.Single(launchedDiffs);
        Assert.Equal(firstVerified, launched.VerifiedPath);
    }

    /// <summary>
    /// The directory convention builds its file names, and its deferred scan for verified files,
    /// apart from the file convention the rest of these tests go through.
    /// </summary>
    [Fact]
    public async Task StandaloneFailFastStopsAtTheFirstMismatchInAUniqueDirectory()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var directory = temp.BuildPath("UniqueStandalone");
        Directory.CreateDirectory(directory);
        var firstVerified = Path.Combine(directory, "first.verified.txt");
        var firstReceived = Path.Combine(directory, "first.received.txt");
        var secondVerified = Path.Combine(directory, "second.verified.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllTextAsync(secondVerified, "expected2");

        var settings = Settings(temp);
        settings.UseFileName("UniqueStandalone");
        settings.UseUniqueDirectory();

        Target[] targets =
        [
            new("txt", "actual1", "first"),
            new("txt", "actual2", "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(firstVerified, exception.Message);
        Assert.Contains(firstReceived, exception.Message);
        Assert.DoesNotContain(secondVerified, exception.Message);
        Assert.DoesNotContain("FileContent:", exception.Message);
        var launched = Assert.Single(launchedDiffs);
        Assert.Equal(firstVerified, launched.VerifiedPath);
        // The second target was never compared, so it has no received file
        Assert.Equal(
            [firstReceived, firstVerified, secondVerified],
            Directory.GetFiles(directory).OrderBy(_ => _, StringComparer.Ordinal));
    }

    [Fact]
    public async Task CombinedFailFastAndAssertOnlyHasZeroSideEffects()
    {
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("Combined#first.verified.txt");
        var secondVerified = temp.BuildPath("Combined#second.verified.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllTextAsync(secondVerified, "expected2");

        var callbackCalled = false;
        var settings = Settings(temp);
        settings.UseFileName("Combined");
        settings.OnVerifyMismatch((_, _, _) =>
        {
            callbackCalled = true;
            return Task.CompletedTask;
        });

        Target[] targets =
        [
            new("txt", "actual1", "first"),
            new("txt", "actual2", "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(firstVerified, exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        Assert.DoesNotContain("Received:", exception.Message);
        Assert.DoesNotContain("FileContent:", exception.Message);
        Assert.False(callbackCalled);
        Assert.Empty(launchedDiffs);
        Assert.Equal(
            [firstVerified, secondVerified],
            Directory.GetFiles(temp.Path).OrderBy(_ => _, StringComparer.Ordinal));
    }

    [Fact]
    public async Task FailFastWithAutoVerifyAcceptsAllTargetsAndDeletesStaleFilesInOneRun()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("AutoMulti#first.verified.txt");
        var secondVerified = temp.BuildPath("AutoMulti#second.verified.txt");
        var staleVerified = temp.BuildPath("AutoMulti#stale.verified.txt");
        await File.WriteAllTextAsync(firstVerified, "old1");
        await File.WriteAllTextAsync(staleVerified, "stale");

        var settings = Settings(temp);
        settings.UseFileName("AutoMulti");
        settings.AutoVerify();

        Target[] targets =
        [
            new("txt", "new1", "first"),
            new("txt", "new2", "second")
        ];

        await Verify(targets, settings);

        Assert.Equal("new1", await File.ReadAllTextAsync(firstVerified));
        Assert.Equal("new2", await File.ReadAllTextAsync(secondVerified));
        Assert.False(File.Exists(staleVerified));
    }

    /// <summary>
    /// The scan for verified files is only deferred where FailFast can stop at a comparison.
    /// Everywhere else it runs ahead of them, because a comparison that fails writes a received
    /// file, and a target whose name holds <c>.verified.</c> (VerifyDirectory over a tree of
    /// snapshots) gives that file a name the scan takes for a verified one. Found after the fact,
    /// the received file was reported as a verified file no target produced.
    /// </summary>
    [Fact]
    public async Task ReceivedFileOfATargetNamedLikeAVerifiedFileIsNotADelete()
    {
        using var temp = new TempDirectory();

        var verified = temp.BuildPath("NamedLikeVerified#a.verified.verified.txt");
        var received = temp.BuildPath("NamedLikeVerified#a.verified.received.txt");
        await File.WriteAllTextAsync(verified, "old");

        var deletes = new List<string>();
        var settings = Settings(temp);
        settings.UseFileName("NamedLikeVerified");
        settings.OnDelete((file, _) =>
        {
            deletes.Add(file);
            return Task.CompletedTask;
        });

        Target[] targets = [new("txt", "new", "a.verified")];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Contains("NotEqual:", exception.Message);
        // The full message lists names under its Directory line rather than paths
        Assert.Contains(Path.GetFileName(verified), exception.Message);
        Assert.DoesNotContain("Delete:", exception.Message);
        Assert.Empty(deletes);
        Assert.True(File.Exists(received));
    }

    /// <summary>
    /// The same received file under auto verify, where being taken for a stale verified file got
    /// it deleted ahead of the accept that was about to move it. With FailFast on as well, since
    /// auto verify is what stops FailFast from short circuiting.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoVerifyAcceptsATargetNamedLikeAVerifiedFile(bool failFast)
    {
        if (failFast)
        {
            VerifierSettings.FailFast();
        }

        using var temp = new TempDirectory();

        var verified = temp.BuildPath("AutoNamedLikeVerified#a.verified.verified.txt");
        var received = temp.BuildPath("AutoNamedLikeVerified#a.verified.received.txt");
        var staleVerified = temp.BuildPath("AutoNamedLikeVerified#stale.verified.txt");
        await File.WriteAllTextAsync(verified, "old");
        await File.WriteAllTextAsync(staleVerified, "stale");

        var settings = Settings(temp);
        settings.UseFileName("AutoNamedLikeVerified");
        settings.AutoVerify();

        Target[] targets = [new("txt", "new", "a.verified")];

        await Verify(targets, settings);

        Assert.Equal("new", await File.ReadAllTextAsync(verified));
        Assert.False(File.Exists(received));
        // What the scan is for still happens: a verified file no target produced is removed
        Assert.False(File.Exists(staleVerified));
    }

    [Fact]
    public async Task StandaloneFailFastRecordsTargetsThatPassedBeforeStop()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("PassedBeforeStop#first.verified.txt");
        var secondVerified = temp.BuildPath("PassedBeforeStop#second.verified.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllTextAsync(secondVerified, "expected2");

        // Raise a delete for the first target as if a prior run thought it was stale
        await RaisedDeletes.Raise(firstVerified, null);

        var settings = Settings(temp);
        settings.UseFileName("PassedBeforeStop");

        Target[] targets =
        [
            new("txt", "expected1", "first"),
            new("txt", "changed2", "second"),
            new("txt", "changed3", "third")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(secondVerified, exception.Message);
        // The target that matched before the stop had its previously raised delete settled
        Assert.Contains(firstVerified, settledDeletes);
        // The third target after the mismatch was not compared
        Assert.False(File.Exists(temp.BuildPath("PassedBeforeStop#third.received.txt")));
    }

    [Fact]
    public async Task StandaloneFailFastSettlesRaisedDeletesOfTargetsAfterTheStop()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("SkippedSettle#first.verified.txt");
        var secondVerified = temp.BuildPath("SkippedSettle#second.verified.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllTextAsync(secondVerified, "expected2");

        // As if an earlier run, which did not produce the second target, raised a delete for it
        await RaisedDeletes.Raise(secondVerified, null);

        var settings = Settings(temp);
        settings.UseFileName("SkippedSettle");

        Target[] targets =
        [
            new("txt", "changed1", "first"),
            new("txt", "expected2", "second")
        ];

        await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        // The stop came before the second target was compared, but the test still produces it, so
        // accepting the delete would remove a file the test depends on
        Assert.False(File.Exists(temp.BuildPath("SkippedSettle#second.received.txt")));
        Assert.Contains(secondVerified, settledDeletes);
    }

    /// <summary>
    /// Every received file of the test goes when a verification starts, and only the target the
    /// stop was at gets its own back. A diff tool an earlier run opened for a target after the stop
    /// would be left showing a file that is no longer there.
    /// </summary>
    [Fact]
    public async Task StandaloneFailFastClosesTheDiffsOfTargetsAfterTheStop()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("SkippedDiff#first.verified.txt");
        var firstReceived = temp.BuildPath("SkippedDiff#first.received.txt");
        var secondVerified = temp.BuildPath("SkippedDiff#second.verified.txt");
        var secondReceived = temp.BuildPath("SkippedDiff#second.received.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");
        await File.WriteAllTextAsync(secondVerified, "expected2");
        // As a run without FailFast left them: both targets differed, each with a diff tool open
        await File.WriteAllTextAsync(firstReceived, "changed1");
        await File.WriteAllTextAsync(secondReceived, "changed2");

        var settings = Settings(temp);
        settings.UseFileName("SkippedDiff");

        Target[] targets =
        [
            new("txt", "changed1", "first"),
            new("txt", "changed2", "second")
        ];

        await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        // The first target's received file was written again, and its diff is the one launched
        Assert.True(File.Exists(firstReceived));
        var launched = Assert.Single(launchedDiffs);
        Assert.Equal(firstVerified, launched.VerifiedPath);
        // The second target's was not, so its diff is closed
        Assert.False(File.Exists(secondReceived));
        Assert.Equal([(secondReceived, secondVerified)], killedDiffs);
    }

    /// <summary>
    /// A skipped stream that fails to dispose does not take the place of the target FailFast
    /// stopped at. That target's received file is already written, so it is reported as any other
    /// is, and the dispose failure goes with it as the inner exception.
    /// </summary>
    [Fact]
    public async Task SkippedStreamThatFailsToDisposeDoesNotReplaceTheMismatch()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var firstVerified = temp.BuildPath("DisposeFailure#first.verified.txt");
        var firstReceived = temp.BuildPath("DisposeFailure#first.received.txt");
        await File.WriteAllTextAsync(firstVerified, "expected1");

        var mismatchFiles = new List<string>();
        var settings = Settings(temp);
        settings.UseFileName("DisposeFailure");
        settings.OnVerifyMismatch((pair, _, _) =>
        {
            mismatchFiles.Add(pair.VerifiedPath);
            return Task.CompletedTask;
        });

        Target[] targets =
        [
            new("txt", "actual1", "first"),
            new("bin", new FailingDisposeStream([1, 2, 3]), "second")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(firstVerified, exception.Message);
        var disposeFailure = Assert.IsType<IOException>(exception.InnerException);
        Assert.Equal("dispose failed", disposeFailure.Message);
        Assert.True(File.Exists(firstReceived));
        Assert.Equal([firstVerified], mismatchFiles);
        var launched = Assert.Single(launchedDiffs);
        Assert.Equal(firstVerified, launched.VerifiedPath);
    }

    [Fact]
    public async Task ShortCircuitOnASourceStillSeedsTheMigratedInlineSnapshot()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var infoVerified = temp.BuildPath("Migrated.verified.txt");
        var documentVerified = temp.BuildPath("Migrated.verified.bin");
        await File.WriteAllBytesAsync(documentVerified, [1, 2, 3]);

        FilePair GetFile(Target target) =>
            new(target.Extension, temp.BuildPath($"Migrated.received.{target.Extension}"), temp.BuildPath($"Migrated.verified.{target.Extension}"), target.IsString);

        FilePair GetIndexedFile(Target target, string index) =>
            throw new("Each target has a name and extension of its own");

        // The literal NotInline just stripped from the source, which only the first target's
        // verified file can now hold
        var engine = new VerifyEngine(
            temp.Path,
            Settings(temp),
            () => [],
            GetFile,
            GetIndexedFile,
            nameof(FailFastTests),
            nameof(ShortCircuitOnASourceStillSeedsTheMigratedInlineSnapshot),
            migratedExpected: "approved");

        // The document is a source, so it is compared ahead of the info, and it differs
        var document = new Target("bin", new MemoryStream([1, 2, 4]))
        {
            Conversion = new(null),
            IsSource = true
        };
        await engine.HandleResults([new("txt", "approved"), document]);

        Assert.Equal("approved", await File.ReadAllTextAsync(infoVerified));
        var exception = await Assert.ThrowsAsync<VerifyException>(engine.ThrowIfRequired);
        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(documentVerified, exception.Message);
    }

    [Fact]
    public async Task MessageNamesWhatAutoVerifyLeftFailing()
    {
        VerifierSettings.FailFast();
        using var temp = new TempDirectory();

        var textVerified = temp.BuildPath("PartialAuto#text.verified.txt");
        var binaryVerified = temp.BuildPath("PartialAuto#binary.verified.bin");
        await File.WriteAllBytesAsync(binaryVerified, [1, 2, 3]);

        var settings = Settings(temp);
        settings.UseFileName("PartialAuto");
        settings.AutoVerify(_ => _.EndsWith(".txt", StringComparison.Ordinal));

        Target[] targets =
        [
            new("txt", "new text", "text"),
            new("bin", new MemoryStream([1, 2, 4]), "binary")
        ];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify(targets, settings));

        // The text target was new and auto verified, so it is not what failed
        Assert.Equal("new text", await File.ReadAllTextAsync(textVerified));
        Assert.Contains("NotEqual", exception.Message);
        Assert.Contains(binaryVerified, exception.Message);
        Assert.DoesNotContain(textVerified, exception.Message);
    }

    [Fact]
    public async Task ThrowsIfCalledAfterVerifyHasBeenRun()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(VerifiedPath(temp), "ok");
        await Verify("ok", Settings(temp));

        var exception = Assert.Throws<Exception>(VerifierSettings.FailFast);
        Assert.Contains(nameof(VerifierSettings.FailFast), exception.Message);
    }

    static VerifySettings Settings(TempDirectory temp)
    {
        var settings = new VerifySettings();
        settings.UseDirectory(temp);
        return settings;
    }

    static string VerifiedPath(TempDirectory temp, [CallerMemberName] string name = "") =>
        temp.BuildPath($"{nameof(FailFastTests)}.{name}.verified.txt");
}
