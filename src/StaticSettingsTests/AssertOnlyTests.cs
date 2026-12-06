#pragma warning disable VerifyDanglingSnapshots
using DiffEngine;

// Lives here, rather than in Verify.Tests, since AssertOnly is a static setting, and this
// project runs serially with BaseTest resetting VerifierSettings between tests.
[SuppressMessage("Performance", "CA1857:A constant is expected for the parameter")]
public class AssertOnlyTests :
    BaseTest,
    IDisposable
{
    List<string> launchedDiffs = [];
    List<string> raisedDeletes = [];
    List<string> settledDeletes = [];
    List<InlinePatch> queuedInlines = [];
    List<(string File, int Line, string? Member)> retiredInlines = [];
    Func<FilePair, string?, Task> originalLaunchDiff = VerifyEngine.LaunchDiff;
    Func<string, string?, Task> originalAddDelete = RaisedDeletes.AddDelete;
    Action<string> originalSettleDelete = RaisedDeletes.SettleDelete;
    Func<InlinePatch, Task<InlineResult>> originalAddInline = InlineEngine.AddInline;
    Action<string, int, string?> originalSendRetire = InlineEngine.SendRetire;
    Func<bool> originalIsBuildServer = InlineEngine.IsBuildServer;
    bool originalDiffRunnerDisabled = DiffRunner.Disabled;

    public AssertOnlyTests()
    {
        VerifyEngine.LaunchDiff = (file, _) =>
        {
            launchedDiffs.Add(file.VerifiedPath);
            return Task.CompletedTask;
        };
        RaisedDeletes.AddDelete = (file, _) =>
        {
            raisedDeletes.Add(file);
            return Task.CompletedTask;
        };
        RaisedDeletes.SettleDelete = _ => settledDeletes.Add(_);
        InlineEngine.AddInline = _ =>
        {
            queuedInlines.Add(_);
            return Task.FromResult(InlineResult.Queued);
        };
        InlineEngine.SendRetire = (file, line, member) => retiredInlines.Add((file, line, member));
        InlineEngine.IsBuildServer = () => false;
        BuildServerDetector.Detected = false;
        DiffRunner.Disabled = false;
    }

    public void Dispose()
    {
        VerifyEngine.LaunchDiff = originalLaunchDiff;
        RaisedDeletes.AddDelete = originalAddDelete;
        RaisedDeletes.SettleDelete = originalSettleDelete;
        InlineEngine.AddInline = originalAddInline;
        InlineEngine.SendRetire = originalSendRetire;
        InlineEngine.IsBuildServer = originalIsBuildServer;
        DiffRunner.Disabled = originalDiffRunnerDisabled;
    }

    [Fact]
    public async Task PassingTestLeavesPreExistingReceivedFileUntouched()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        var received = ReceivedPath(temp);
        await File.WriteAllTextAsync(verified, "expected");
        await File.WriteAllTextAsync(received, "stale received content");

        await Verify("expected", Settings(temp));

        Assert.True(File.Exists(received));
        Assert.Equal("stale received content", await File.ReadAllTextAsync(received));
        Assert.Empty(launchedDiffs);
        Assert.Empty(settledDeletes);
    }

    [Fact]
    public async Task PassingTestWithUniqueDirectoryLeavesPreExistingReceivedUntouched()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        // Non-split mode
        var nonSplitDirectory = temp.BuildPath($"{nameof(AssertOnlyTests)}.{nameof(PassingTestWithUniqueDirectoryLeavesPreExistingReceivedUntouched)}");
        Directory.CreateDirectory(nonSplitDirectory);
        await File.WriteAllTextAsync(Path.Combine(nonSplitDirectory, "target.verified.txt"), "expected");
        var preExistingReceived = Path.Combine(nonSplitDirectory, "target.received.txt");
        await File.WriteAllTextAsync(preExistingReceived, "keep me");

        var settings = Settings(temp);
        settings.UseUniqueDirectory();
        await Verify("expected", settings);

        Assert.True(File.Exists(preExistingReceived));
        Assert.Equal("keep me", await File.ReadAllTextAsync(preExistingReceived));

        // Split mode
        var splitBase = temp.BuildPath("SplitCase");
        var splitVerifiedDirectory = $"{splitBase}.verified";
        var splitReceivedDirectory = $"{splitBase}.received";
        Directory.CreateDirectory(splitVerifiedDirectory);
        Directory.CreateDirectory(splitReceivedDirectory);
        await File.WriteAllTextAsync(Path.Combine(splitVerifiedDirectory, "target.txt"), "expected");
        var splitPreExisting = Path.Combine(splitReceivedDirectory, "target.txt");
        await File.WriteAllTextAsync(splitPreExisting, "keep split");

        var splitSettings = Settings(temp);
        splitSettings.UseFileName("SplitCase");
        splitSettings.UseUniqueDirectory();
        splitSettings.UseUniqueDirectorySplitMode = true;
        await Verify("expected", splitSettings);

        Assert.True(Directory.Exists(splitReceivedDirectory));
        Assert.True(File.Exists(splitPreExisting));
        Assert.Equal("keep split", await File.ReadAllTextAsync(splitPreExisting));
    }

    [Fact]
    public async Task MismatchingTextCreatesNoReceivedOrMapsAndOmitsReceivedFromException()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        await File.WriteAllTextAsync(verified, "expected");

        var receivedMapsDirectory = Path.Combine(
            AttributeReader.GetIntermediateDirectory(typeof(AssertOnlyTests).Assembly),
            "VerifyReceived");
        var existingMaps = Directory.Exists(receivedMapsDirectory)
            ? Directory.GetFiles(receivedMapsDirectory).ToHashSet(StringComparer.Ordinal)
            : [];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", Settings(temp)));

        Assert.Equal([verified], Directory.GetFiles(temp.Path));
        Assert.DoesNotContain("Received:", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        Assert.Contains("Verified:", exception.Message);
        Assert.Contains("FileContent:", exception.Message);
        Assert.Contains("Diff:", exception.Message);
        Assert.Empty(launchedDiffs);

        var currentMaps = Directory.Exists(receivedMapsDirectory)
            ? Directory.GetFiles(receivedMapsDirectory)
            : [];
        Assert.Empty(currentMaps.Except(existingMaps, StringComparer.Ordinal));
    }

    [Fact]
    public async Task MismatchingTextWithTextDiffDisabledOmitsReceivedFromException()
    {
        VerifierSettings.AssertOnly();
        VerifierSettings.DisableTextDiff();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        await File.WriteAllTextAsync(verified, "expected");

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", Settings(temp)));

        Assert.Equal([verified], Directory.GetFiles(temp.Path));
        Assert.DoesNotContain("Received:", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        Assert.Contains("Actual:", exception.Message);
        Assert.Contains("actual", exception.Message);
        Assert.Contains("expected", exception.Message);
    }

    [Fact]
    public async Task MismatchingBinaryCreatesNoReceivedOrMapsAndOmitsReceivedFromException()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp, extension: "bin");
        await File.WriteAllBytesAsync(verified, [1, 2, 3, 4]);

        var receivedMapsDirectory = Path.Combine(
            AttributeReader.GetIntermediateDirectory(typeof(AssertOnlyTests).Assembly),
            "VerifyReceived");
        var existingMaps = Directory.Exists(receivedMapsDirectory)
            ? Directory.GetFiles(receivedMapsDirectory).ToHashSet(StringComparer.Ordinal)
            : [];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify([1, 2, 3, 5], Settings(temp)));

        Assert.Equal([verified], Directory.GetFiles(temp.Path));
        Assert.DoesNotContain("Received:", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);
        Assert.Contains("Verified:", exception.Message);
        Assert.Empty(launchedDiffs);

        var currentMaps = Directory.Exists(receivedMapsDirectory)
            ? Directory.GetFiles(receivedMapsDirectory)
            : [];
        Assert.Empty(currentMaps.Except(existingMaps, StringComparer.Ordinal));
    }

    [Fact]
    public async Task EmptyBinaryStreamStillThrowsWithoutWritingToDisk()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Verify(Array.Empty<byte>(), Settings(temp)));

        Assert.Contains("Empty data", exception.ToString());
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task MissingVerifiedFileAndMissingSnapshotDirectoryFailCleanlyWithoutCreatingDirectories()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var nonExistent = Path.Combine(temp.Path, "does_not_exist", "nested");

        // File convention with missing directory
        var settings = new VerifySettings();
        settings.UseDirectory(nonExistent);
        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("hello", settings));

        Assert.False(Directory.Exists(Path.Combine(temp.Path, "does_not_exist")));
        Assert.Contains("New:", exception.Message);
        Assert.Contains("Actual:\nhello", exception.Message);
        Assert.DoesNotContain("Received:", exception.Message);
        Assert.DoesNotContain(".received.", exception.Message);

        // UniqueDirectory non-split with missing directory
        var uniqueSettings = new VerifySettings();
        uniqueSettings.UseDirectory(nonExistent);
        uniqueSettings.UseUniqueDirectory();
        await Assert.ThrowsAsync<VerifyException>(() => Verify("hello", uniqueSettings));
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "does_not_exist")));

        // UniqueDirectory split mode with missing directory
        var splitSettings = new VerifySettings();
        splitSettings.UseDirectory(nonExistent);
        splitSettings.UseUniqueDirectory();
        splitSettings.UseUniqueDirectorySplitMode = true;
        await Assert.ThrowsAsync<VerifyException>(() => Verify("hello", splitSettings));
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "does_not_exist")));

        // File-level InnerVerifier(directory, name) ctor with missing directory
        using var verifier = new InnerVerifier(nonExistent, "sample");
        await Assert.ThrowsAsync<VerifyException>(() => verifier.Verify("hello"));
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "does_not_exist")));
    }

    [Fact]
    public async Task EmptyVerifiedFileIsNotDeletedAndFailsAsNew()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        await File.WriteAllBytesAsync(verified, []);

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("hello", Settings(temp)));

        Assert.True(File.Exists(verified));
        Assert.Equal(0, new FileInfo(verified).Length);
        Assert.Equal([verified], Directory.GetFiles(temp.Path));
        Assert.Contains("New:", exception.Message);
        Assert.DoesNotContain("Delete:", exception.Message);
        Assert.DoesNotContain("Received:", exception.Message);
    }

    [Fact]
    public async Task VerifiedLineEndingExceptionDoesNotWriteReceived()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        await File.WriteAllTextAsync(verified, "a\r\nb");

        var exception = await Assert.ThrowsAsync<VerifiedLineEndingException>(() => Verify("a\nb", Settings(temp)));

        Assert.Contains("carriage return", exception.Message);
        Assert.Equal([verified], Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task StaleVerifiedFileIsDetectedWithoutDeletingOrRaisingDelete()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        var stale = temp.BuildPath($"{nameof(AssertOnlyTests)}.{nameof(StaleVerifiedFileIsDetectedWithoutDeletingOrRaisingDelete)}#extra.verified.txt");
        await File.WriteAllTextAsync(verified, "expected");
        await File.WriteAllTextAsync(stale, "stale");

        var deleteRecordsDirectory = Path.Combine(
            AttributeReader.GetIntermediateDirectory(typeof(AssertOnlyTests).Assembly),
            RaisedDeletes.DirectoryName);
        var existingDeletes = Directory.Exists(deleteRecordsDirectory)
            ? Directory.GetFiles(deleteRecordsDirectory).ToHashSet(StringComparer.Ordinal)
            : [];

        var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("expected", Settings(temp)));

        Assert.Contains("Delete:", exception.Message);
        Assert.Contains(Path.GetFileName(stale), exception.Message);
        Assert.True(File.Exists(stale));
        Assert.Empty(raisedDeletes);
        Assert.Empty(launchedDiffs);

        var currentDeletes = Directory.Exists(deleteRecordsDirectory)
            ? Directory.GetFiles(deleteRecordsDirectory)
            : [];
        Assert.Empty(currentDeletes.Except(existingDeletes, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GlobalAutoVerifyIsSuppressed()
    {
        VerifierSettings.AssertOnly();
        VerifierSettings.AutoVerify();
        using var temp = new TempDirectory();

        // New
        var newVerified = temp.BuildPath("GlobalAutoNew.verified.txt");
        var newSettings = Settings(temp);
        newSettings.UseFileName("GlobalAutoNew");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("hello", newSettings));
        Assert.False(File.Exists(newVerified));
        Assert.Empty(Directory.GetFiles(temp.Path));

        // NotEqual
        var mismatchVerified = temp.BuildPath("GlobalAutoMismatch.verified.txt");
        await File.WriteAllTextAsync(mismatchVerified, "original");
        var mismatchSettings = Settings(temp);
        mismatchSettings.UseFileName("GlobalAutoMismatch");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("changed", mismatchSettings));
        Assert.Equal("original", await File.ReadAllTextAsync(mismatchVerified));

        // Delete
        var staleVerified = temp.BuildPath("GlobalAutoMismatch#stale.verified.txt");
        await File.WriteAllTextAsync(staleVerified, "stale");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("original", mismatchSettings));
        Assert.True(File.Exists(staleVerified));

        // Inline
        var sourceFile = temp.BuildPath("GlobalAutoInline.cs");
        const string sourceContent = """
                                     class C
                                     {
                                         void M() => Verify("changed").Snapshot("original");
                                     }
                                     """;
        await File.WriteAllTextAsync(sourceFile, sourceContent);
        var inlineSettings = Settings(temp);
        inlineSettings.Snapshot("original", sourceFile, 3, "\"original\"");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("changed", inlineSettings));
        Assert.Equal(sourceContent, await File.ReadAllTextAsync(sourceFile));
    }

    [Fact]
    public async Task PerTestAutoVerifyIsSuppressed()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        // New
        var newSettings = Settings(temp);
        newSettings.UseFileName("PerTestAutoNew");
        newSettings.AutoVerify();
        await Assert.ThrowsAsync<VerifyException>(() => Verify("hello", newSettings));
        Assert.Empty(Directory.GetFiles(temp.Path));

        // NotEqual
        var mismatchVerified = temp.BuildPath("PerTestAutoMismatch.verified.txt");
        await File.WriteAllTextAsync(mismatchVerified, "original");
        var mismatchSettings = Settings(temp);
        mismatchSettings.UseFileName("PerTestAutoMismatch");
        mismatchSettings.AutoVerify();
        await Assert.ThrowsAsync<VerifyException>(() => Verify("changed", mismatchSettings));
        Assert.Equal("original", await File.ReadAllTextAsync(mismatchVerified));

        // Delete
        var staleVerified = temp.BuildPath("PerTestAutoMismatch#stale.verified.txt");
        await File.WriteAllTextAsync(staleVerified, "stale");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("original", mismatchSettings));
        Assert.True(File.Exists(staleVerified));

        // Inline
        var sourceFile = temp.BuildPath("PerTestAutoInline.cs");
        const string sourceContent = """
                                     class C
                                     {
                                         void M() => Verify("changed").Snapshot("original");
                                     }
                                     """;
        await File.WriteAllTextAsync(sourceFile, sourceContent);
        var inlineSettings = Settings(temp);
        inlineSettings.AutoVerify();
        inlineSettings.Snapshot("original", sourceFile, 3, "\"original\"");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("changed", inlineSettings));
        Assert.Equal(sourceContent, await File.ReadAllTextAsync(sourceFile));
    }

    [Fact]
    public async Task InlineSnapshotPassesAndFailsWithNoSourceRewriteOrStagingOrQueue()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var sourceFile = temp.BuildPath("InlineSample.cs");
        const string sourceContent = """
                                     class InlineSample
                                     {
                                         void M() => Verify("expected").Snapshot("expected");
                                     }
                                     """;
        await File.WriteAllTextAsync(sourceFile, sourceContent);

        var stagingDirectory = Path.Combine(
            AttributeReader.GetIntermediateDirectory(typeof(AssertOnlyTests).Assembly),
            "VerifyInline");
        var existingStaged = Directory.Exists(stagingDirectory)
            ? Directory.GetFiles(stagingDirectory).ToHashSet(StringComparer.Ordinal)
            : [];

        // Pass
        var passSettings = Settings(temp);
        passSettings.Snapshot("expected", sourceFile, 3, "\"expected\"");
        var passResult = await Verify("expected", passSettings);
        Assert.Equal("expected", passResult.Text);

        // Fail (NotEqual)
        var failSettings = Settings(temp);
        failSettings.Snapshot("expected", sourceFile, 3, "\"expected\"");
        var mismatchException = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", failSettings));
        Assert.Contains("InlineNotEqual:", mismatchException.Message);
        // Nothing was received, so the text takes the label a file target's does under AssertOnly
        Assert.Contains("Actual:\nactual\nExpected:\nexpected", mismatchException.Message);
        Assert.DoesNotContain("Received:", mismatchException.Message);

        // Fail (New)
        var newSettings = Settings(temp);
        newSettings.Snapshot(null, sourceFile, 3, null);
        var newException = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", newSettings));
        Assert.Contains("InlineNew:", newException.Message);
        Assert.Contains("Actual:\nactual", newException.Message);
        Assert.DoesNotContain("Received:", newException.Message);

        // NotInline migration does not rewrite source or retire
        var notInlineSettings = Settings(temp);
        notInlineSettings.Snapshot("expected", sourceFile, 3, "\"expected\"");
        notInlineSettings.NotInline();
        await Assert.ThrowsAsync<VerifyException>(() => Verify("expected", notInlineSettings));

        Assert.Equal(sourceContent, await File.ReadAllTextAsync(sourceFile));
        Assert.Empty(queuedInlines);
        Assert.Empty(retiredInlines);

        var currentStaged = Directory.Exists(stagingDirectory)
            ? Directory.GetFiles(stagingDirectory)
            : [];
        Assert.Empty(currentStaged.Except(existingStaged, StringComparer.Ordinal));
    }

    [Fact]
    public async Task RerunningSamePrefixInProcessSucceedsWithoutPrefixUniqueThrowing()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        await File.WriteAllTextAsync(verified, "expected");

        for (var i = 0; i < 3; i++)
        {
            await Verify("expected", Settings(temp));
        }

        // Also test file-level InnerVerifier(directory, name) ctor
        var directVerified = temp.BuildPath("DirectSample.verified.txt");
        await File.WriteAllTextAsync(directVerified, "direct");
        for (var i = 0; i < 3; i++)
        {
            using var verifier = new InnerVerifier(temp.Path, "DirectSample");
            await verifier.Verify("direct");
        }
    }

    [Fact]
    public async Task OnVerifyBeforeAfterStillRunWhileReviewCallbacksAreSkipped()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();

        var beforeCount = 0;
        var afterCount = 0;
        var firstVerifyCalled = false;
        var mismatchCalled = false;
        var deleteCalled = false;

        VerifySettings CreateSettings(string fileName)
        {
            var settings = Settings(temp);
            settings.UseFileName(fileName);
            settings.OnVerify(() => beforeCount++, () => afterCount++);
            settings.OnFirstVerify((_, _, _) =>
            {
                firstVerifyCalled = true;
                return Task.CompletedTask;
            });
            settings.OnVerifyMismatch((_, _, _) =>
            {
                mismatchCalled = true;
                return Task.CompletedTask;
            });
            settings.OnDelete((_, _) =>
            {
                deleteCalled = true;
                return Task.CompletedTask;
            });
            return settings;
        }

        // Pass
        await File.WriteAllTextAsync(temp.BuildPath("CbPass.verified.txt"), "ok");
        await Verify("ok", CreateSettings("CbPass"));
        Assert.Equal(1, beforeCount);
        Assert.Equal(1, afterCount);

        // New (OnFirstVerify skipped)
        await Assert.ThrowsAsync<VerifyException>(() => Verify("new", CreateSettings("CbNew")));
        Assert.Equal(2, beforeCount);
        Assert.Equal(2, afterCount);
        Assert.False(firstVerifyCalled);

        // NotEqual (OnVerifyMismatch skipped)
        await Assert.ThrowsAsync<VerifyException>(() => Verify("diff", CreateSettings("CbPass")));
        Assert.Equal(3, beforeCount);
        Assert.Equal(3, afterCount);
        Assert.False(mismatchCalled);

        // Delete (OnDelete skipped)
        await File.WriteAllTextAsync(temp.BuildPath("CbPass#stale.verified.txt"), "stale");
        await Assert.ThrowsAsync<VerifyException>(() => Verify("ok", CreateSettings("CbPass")));
        Assert.Equal(4, beforeCount);
        Assert.Equal(4, afterCount);
        Assert.False(deleteCalled);
    }

    [Fact]
    public async Task VerifyResultWorksOnPass()
    {
        VerifierSettings.AssertOnly();
        using var temp = new TempDirectory();
        var verified = VerifiedPath(temp);
        await File.WriteAllTextAsync(verified, "expected value");

        var result = await Verify("expected value", Settings(temp));

        Assert.Equal("expected value", result.Text);
        Assert.Equal("expected value", result.Target);
        var file = Assert.Single(result.Files);
        Assert.Equal(verified, file);
    }

    [Fact]
    public void FileLockKillerIsDisabledUnderAssertOnly()
    {
        VerifierSettings.AssertOnly();

        Assert.False(FileLockKiller.Enabled);
    }

    /// <summary>
    /// The check reads the manifests the runs of the other target frameworks publish, and
    /// AssertOnly writes nothing, so no run publishes one. It stands down rather than report the
    /// snapshots of a test that only another framework has.
    /// </summary>
    [Fact]
    public async Task DanglingSnapshotsCheckStandsDownUnderAssertOnly()
    {
        // A build server is the only place the check runs at all
        BuildServerDetector.Detected = true;
        Assert.True(DanglingSnapshotsCheck.Enabled);

        VerifierSettings.AssertOnly();
        Assert.False(DanglingSnapshotsCheck.Enabled);

        // A verification, so the test assembly is known and is not what Run returns early for
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(VerifiedPath(temp), "value");
        await Verify("value", Settings(temp));
        Assert.NotNull(VerifierSettings.AssemblyOrNull);
        Assert.NotNull(VerifierSettings.DanglingDir);
        Assert.NotNull(VerifierSettings.TargetFramework);

        // The file time of a file that does not exist is a fixed value, so this holds either way
        var manifest = DanglingManifest.PathFor(VerifierSettings.DanglingDir, VerifierSettings.TargetFramework);
        var written = File.GetLastWriteTimeUtc(manifest);

        // Performed, this would publish the manifest, then report every snapshot of this project
        // that the run has not reached yet
        DanglingSnapshotsCheck.Run();

        Assert.Equal(written, File.GetLastWriteTimeUtc(manifest));
    }

    [Fact]
    public async Task ThrowsIfCalledAfterVerifyHasBeenRun()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(VerifiedPath(temp), "ok");
        await Verify("ok", Settings(temp));

        var exception = Assert.Throws<Exception>(VerifierSettings.AssertOnly);
        Assert.Contains(nameof(VerifierSettings.AssertOnly), exception.Message);
    }

    static VerifySettings Settings(TempDirectory temp)
    {
        var settings = new VerifySettings();
        settings.UseDirectory(temp);
        return settings;
    }

    static string VerifiedPath(TempDirectory temp, [CallerMemberName] string name = "", string extension = "txt") =>
        temp.BuildPath($"{nameof(AssertOnlyTests)}.{name}.verified.{extension}");

    static string ReceivedPath(TempDirectory temp, [CallerMemberName] string name = "", string extension = "txt") =>
        temp.BuildPath($"{nameof(AssertOnlyTests)}.{name}.received.{extension}");
}
