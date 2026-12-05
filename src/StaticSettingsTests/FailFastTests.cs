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
    Func<FilePair, string?, Task> originalLaunchDiff = VerifyEngine.LaunchDiff;
    Func<string, string?, Task> originalAddDelete = RaisedDeletes.AddDelete;
    Action<string> originalSettleDelete = RaisedDeletes.SettleDelete;
    Func<InlinePatch, Task<InlineResult>> originalAddInline = InlineEngine.AddInline;
    bool originalDiffRunnerDisabled = DiffRunner.Disabled;

    public FailFastTests()
    {
        VerifyEngine.LaunchDiff = (file, _) =>
        {
            launchedDiffs.Add(file);
            return Task.CompletedTask;
        };
        RaisedDeletes.AddDelete = (_, _) => Task.CompletedTask;
        RaisedDeletes.SettleDelete = file => settledDeletes.Add(file);
        InlineEngine.AddInline = _ => Task.FromResult(InlineResult.Queued);
        BuildServerDetector.Detected = false;
        DiffRunner.Disabled = false;
    }

    public void Dispose()
    {
        VerifyEngine.LaunchDiff = originalLaunchDiff;
        RaisedDeletes.AddDelete = originalAddDelete;
        RaisedDeletes.SettleDelete = originalSettleDelete;
        InlineEngine.AddInline = originalAddInline;
        DiffRunner.Disabled = originalDiffRunnerDisabled;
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
        var standaloneEx = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual content", standaloneSettings));

        Assert.Contains("New", standaloneEx.Message);
        Assert.Contains(verified, standaloneEx.Message);
        Assert.DoesNotContain("FileContent:", standaloneEx.Message);
        Assert.DoesNotContain("actual content", standaloneEx.Message);
        Assert.True(File.Exists(received));

        // Reset and run combined FailFast + AssertOnly
        File.Delete(received);
        VerifierSettings.Reset();
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        var combinedSettings = Settings(temp);
        combinedSettings.UseFileName("NewCase");
        var combinedEx = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual content", combinedSettings));

        Assert.Contains("New", combinedEx.Message);
        Assert.Contains(verified, combinedEx.Message);
        Assert.DoesNotContain(".received.", combinedEx.Message);
        Assert.DoesNotContain("Received:", combinedEx.Message);
        Assert.DoesNotContain("FileContent:", combinedEx.Message);
        Assert.DoesNotContain("actual content", combinedEx.Message);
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
        var standaloneEx = await Assert.ThrowsAsync<VerifyException>(() => Verify("line1\nchanged\nline3", standaloneSettings));

        Assert.Contains("NotEqual", standaloneEx.Message);
        Assert.Contains(verified, standaloneEx.Message);
        Assert.DoesNotContain("FileContent:", standaloneEx.Message);
        Assert.DoesNotContain("Diff:", standaloneEx.Message);
        Assert.DoesNotContain("changed", standaloneEx.Message);
        Assert.True(File.Exists(received));

        // Combined FailFast + AssertOnly
        File.Delete(received);
        VerifierSettings.Reset();
        VerifierSettings.FailFast();
        VerifierSettings.AssertOnly();
        var combinedSettings = Settings(temp);
        combinedSettings.UseFileName("NotEqualCase");
        var combinedEx = await Assert.ThrowsAsync<VerifyException>(() => Verify("line1\nchanged\nline3", combinedSettings));

        Assert.Contains("NotEqual", combinedEx.Message);
        Assert.Contains(verified, combinedEx.Message);
        Assert.DoesNotContain(".received.", combinedEx.Message);
        Assert.DoesNotContain("Received:", combinedEx.Message);
        Assert.DoesNotContain("FileContent:", combinedEx.Message);
        Assert.DoesNotContain("Diff:", combinedEx.Message);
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
        var newEx = await Assert.ThrowsAsync<VerifyException>(() => Verify("some output", newSettings));
        Assert.Contains("InlineNew", newEx.Message);
        Assert.Contains($"{sourceFile}:7", newEx.Message);
        Assert.DoesNotContain("some output", newEx.Message);
        Assert.DoesNotContain("FileContent:", newEx.Message);
        Assert.DoesNotContain(".received.", newEx.Message);

        // InlineNotEqual
        var mismatchSettings = Settings(temp);
        mismatchSettings.Snapshot("expected output", sourceFile, 19, "\"expected output\"");
        var mismatchEx = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual output", mismatchSettings));
        Assert.Contains("InlineNotEqual", mismatchEx.Message);
        Assert.Contains($"{sourceFile}:19", mismatchEx.Message);
        Assert.DoesNotContain("expected output", mismatchEx.Message);
        Assert.DoesNotContain("actual output", mismatchEx.Message);
        Assert.DoesNotContain("FileContent:", mismatchEx.Message);
        Assert.DoesNotContain(".received.", mismatchEx.Message);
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
