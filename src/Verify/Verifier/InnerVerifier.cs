#pragma warning disable VerifyDanglingSnapshots
namespace VerifyTests;

public partial class InnerVerifier :
    IDisposable
{
    VerifySettings settings;
    string directory;
    GetFileNames getFileNames = null!;
    GetIndexedFileNames getIndexedFileNames = null!;
    Func<IEnumerable<string>> findVerifiedFiles = null!;
    Counter counter;
    internal static bool verifyHasBeenRun;
    internal static string? verifyHasBeenRunBy;
    string? typeName;
    string? methodName;
    string? inlineSourceFile;
    int lineNumber;
    bool verifiedHasParameters;

    // Only used to re-run prefix validation when an inline snapshot migrates back to a file,
    // since the validation is skipped for inline. Null under the directory convention, which
    // inline is not compatible with.
    string? pathPrefixReceived;

    /// <param name="api">
    /// Defaulted from the calling member, so it names the API that has the restriction.
    /// Reading it off a StackTrace instead only works while that API has a frame of its
    /// own: the JIT is free to inline it into the caller, and does on net48 in release,
    /// which put the caller's name in the message.
    /// </param>
    public static void ThrowIfVerifyHasBeenRun([CallerMemberName] string api = "")
    {
        if (!verifyHasBeenRun)
        {
            return;
        }

        throw BuildHasBeenRunException($"The API '{api}'");
    }

    /// <summary>
    /// Retained for binary compatibility. Plugins compiled against Verify 32.0.0-beta.8 and
    /// earlier reference the parameterless signature, so adding an <c>api</c> parameter to it
    /// made those binaries fail with a MissingMethodException at plugin initialization.
    /// Deprioritized so that source calls keep binding to the overload above, which names the
    /// API in the message.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [OverloadResolutionPriority(-1)]
    [Obsolete("Use ThrowIfVerifyHasBeenRun(string api)")]
    public static void ThrowIfVerifyHasBeenRun()
    {
        if (!verifyHasBeenRun)
        {
            return;
        }

        throw BuildHasBeenRunException("The API");
    }

    static Exception BuildHasBeenRunException(string api) =>
        new($"{api} must be called prior to any Verify has run. Usually this is done in a [ModuleInitializer]. Verify run by: {verifyHasBeenRunBy}");

    public InnerVerifier(
        string sourceFile,
        VerifySettings settings,
        string typeName,
        string methodName,
        IReadOnlyList<string>? methodParameters,
        PathInfo pathInfo,
        int lineNumber = 0)
    {
        Ensure.NotEmpty(sourceFile);
        Ensure.NotEmpty(typeName);
        Ensure.NotEmpty(methodName);
        Ensure.NotEmpty(methodParameters);
        // Before the before callbacks, so a throw leaves no after callback unbalanced
        VerifierSettings.ThrowIfEnvironmentVariableInvalid();
        SetVerifyHasBeenRun($"{typeName}.{methodName}");
        settings.RunBeforeCallbacks();
        this.settings = settings;

        this.typeName = typeName;
        this.methodName = methodName;
        // Only used to locate the verify call when inlining a snapshot that has no
        // .Snapshot(...) call yet, so a zero (no caller info) simply means: cannot inline.
        inlineSourceFile = sourceFile;
        this.lineNumber = lineNumber;
        var typeAndMethod = FileNameBuilder.GetTypeAndMethod(methodName, typeName, settings, pathInfo);

        counter = StartCounter(settings);

        var (receivedParameters, verifiedParameters) = FileNameBuilder.GetParameterText(methodParameters, settings, counter, out var hasParameters);

        // UseFileName pins the verified name, so parameters never reach it and every case shares
        // the one snapshot, which is the same thing the ignore APIs achieve
        verifiedHasParameters = hasParameters && settings.FileName is null;

        ThrowIfInlineAndParameterised(verifiedParameters);

        var namer = settings.Namer;

        directory = ResolveDirectory(sourceFile, settings, pathInfo);

        if (!VerifierSettings.AssertOnlyEnabled)
        {
            Directory.CreateDirectory(directory);
        }

        // Recorded here rather than alongside the files, so that a test counts as existing even when
        // it produces none: an inline snapshot, a verification that throws, or one whose targets are
        // all excluded. Everything the naming appends after this point - parameters, uniqueness,
        // target name, index - varies per run and per case, so none of it identifies the test.
        DanglingSnapshotsCheck.TrackPrefix(Path.Combine(directory, settings.FileName ?? typeAndMethod));

        if (settings.UniqueDirectory)
        {
            if (settings.inline != null)
            {
                throw new("Inline is not compatible with UseUniqueDirectory.");
            }

            InitForDirectoryConvention(namer, typeAndMethod, verifiedParameters);
        }
        else
        {
            InitForFileConvention(namer, typeAndMethod, receivedParameters, verifiedParameters);
        }
    }

    /// <summary>
    /// An inline snapshot is one literal at one call site, so it cannot hold a different value for
    /// each test case. The global switch declines such a test in <c>ResolveInline</c>, but an
    /// explicit <c>Snapshot(...)</c> is a stated intent that cannot be honoured, so it throws.
    /// </summary>
    void ThrowIfInlineAndParameterised(Action<StringBuilder>? verifiedParameters)
    {
        if (!verifiedHasParameters ||
            settings.inline is null ||
            settings.notInline)
        {
            return;
        }

        var builder = new StringBuilder();
        verifiedParameters?.Invoke(builder);
        throw new(
            $"""
             Inline snapshots are not compatible with parameterised tests. The literal lives at a single call site, so it cannot hold a different value for each test case.
             Parameters: {builder}
             Use parameters or inline, not both:
               * Remove the `Snapshot(...)` call, or add `NotInline()`, to keep this test on verified files.
               * If every case is expected to produce the same snapshot, drop the parameters from the verified name with `IgnoreParameters()`, `IgnoreParametersForVerified()` or `IgnoreConstructorParameters()`.
             """);
    }

    internal static string MapSourceFile(string file)
    {
        var mapped = IoHelpers.GetMappedBuildPath(file);
        if (ContinuousTestingDetector.IsNCrunch)
        {
            var sourceFileDirectory = IoHelpers.ResolveDirectoryFromSourceFile(mapped);
            var projectDirectory = ProjectDirectoryFinder.Find(sourceFileDirectory);
            mapped = mapped.Replace(projectDirectory, ContinuousTestingDetector.NCrunchOriginalProjectDirectory);
        }

        return mapped;
    }

    /// <summary>
    /// Initialize a new instance of the <see cref="InnerVerifier" /> class for verifying the entire file (not just a specific type)
    /// </summary>
    /// <remarks>This constructor is used by 3rd party clients</remarks>
    public InnerVerifier(string directory, string name, VerifySettings? settings = null)
    {
        Ensure.NotEmpty(directory);
        Ensure.NotEmpty(name);
        VerifierSettings.ThrowIfEnvironmentVariableInvalid();
        if (settings == null)
        {
            this.settings = new();
        }
        else
        {
            if (settings.Directory != null ||
                settings.FileName != null ||
                settings.TypeName != null ||
                settings.MethodName != null ||
                settings.parametersText != null ||
                settings.UniqueDirectory ||
                settings.inline != null ||
                settings.UseUniqueDirectorySplitMode == true)
            {
                throw new(
                    $"""
                     The following VerifySettings are not supported by this API:
                       * {nameof(VerifySettings.UseDirectory)}
                       * {nameof(VerifySettings.UseFileName)}
                       * {nameof(VerifySettings.UseTypeName)}
                       * {nameof(VerifySettings.UseMethodName)}
                       * {nameof(VerifySettings.UseTextForParameters)}
                       * {nameof(VerifySettings.UseUniqueDirectory)}
                       * {nameof(VerifySettings.UseUniqueDirectorySplitMode)}
                       * {nameof(VerifySettings.Snapshot)}
                     """);
            }

            this.settings = settings;
        }

        // Dispose runs the after callbacks unconditionally, so the before callbacks have
        // to run here too. Otherwise an OnVerify(before, after) pair registered by a
        // consumer of this API has its after half executed unbalanced, leaving whatever
        // the pair pushes, sets or counts in the wrong state.
        this.settings.RunBeforeCallbacks();

        SetVerifyHasBeenRun(name);

        this.directory = directory;

        counter = StartCounter(this.settings);

        if (!VerifierSettings.AssertOnlyEnabled)
        {
            Directory.CreateDirectory(directory);
        }

        var prefix = Path.Combine(directory, name);
        DanglingSnapshotsCheck.TrackPrefix(prefix);
        ValidatePrefix(this.settings, prefix);

        findVerifiedFiles = () => MatchingFileFinder.FindVerified(name, directory);

        getFileNames = target =>
        {
            if (target.Name is null)
            {
                return new(
                    target.Extension,
                    $"{prefix}.received.{target.Extension}",
                    $"{prefix}.verified.{target.Extension}",
                    target.IsString);
            }

            // As the file convention names it. Without the name, every named target that is the
            // only one of its name was written to the one file: each page of a document
            return new(
                target.Extension,
                $"{prefix}#{target.Name}.received.{target.Extension}",
                $"{prefix}#{target.Name}.verified.{target.Extension}",
                target.IsString);
        };

        getIndexedFileNames = (target, index) =>
        {
            if (target.Name is null)
            {
                return new(
                    target.Extension,
                    $"{prefix}#{index}.received.{target.Extension}",
                    $"{prefix}#{index}.verified.{target.Extension}",
                    target.IsString);
            }

            return new(
                target.Extension,
                $"{prefix}#{target.Name}.{index}.received.{target.Extension}",
                $"{prefix}#{target.Name}.{index}.verified.{target.Extension}",
                target.IsString);
        };
    }

    static void SetVerifyHasBeenRun(string name)
    {
        if (verifyHasBeenRun)
        {
            return;
        }

        verifyHasBeenRun = true;
        verifyHasBeenRunBy = name;
    }

    static Counter StartCounter(VerifySettings settings) =>
        Counter.Start(
            settings is {DateCountingEnable: true, ScrubbersEnabled: true},
            settings.serialization.ScrubDateTimes.GetValueOrDefault(true) && settings.ScrubbersEnabled,
            settings.serialization.ScrubGuids.GetValueOrDefault(true) && settings.ScrubbersEnabled,
            settings.serialization.ScrubNumericIds.GetValueOrDefault(false) && settings.ScrubbersEnabled,
#if NET6_0_OR_GREATER
            settings.namedDates,
            settings.namedTimes,
#endif
            settings.namedDateTimes,
            settings.namedGuids,
            settings.namedDateTimeOffsets
        );

    void InitForDirectoryConvention(Namer namer, string typeAndMethod, Action<StringBuilder>? verifiedParameters)
    {
        var verifiedPrefix = PrefixForDirectoryConvention(namer, typeAndMethod, verifiedParameters);

        var directoryPrefix = Path.Combine(directory, verifiedPrefix);

        var receivedUniqueness = ReceivedUniquenessForDirectoryConvention(namer);

        if (ShouldUseUniqueDirectorySplitMode(settings))
        {
            var verifiedDirectory = $"{directoryPrefix}.verified";
            var receivedDirectory = $"{directoryPrefix}{receivedUniqueness}.received";
            if (!VerifierSettings.AssertOnlyEnabled)
            {
                Directory.CreateDirectory(verifiedDirectory);
            }

            findVerifiedFiles = () => IoHelpers.Files(verifiedDirectory, "*");

            getFileNames = target =>
            {
                var fileName = $"{target.NameOrTarget}.{target.Extension}";
                return new(
                    target.Extension,
                    Path.Combine(receivedDirectory, fileName),
                    Path.Combine(verifiedDirectory, fileName),
                    target.IsString);
            };
            getIndexedFileNames = (target, index) =>
            {
                var fileName = $"{target.NameOrTarget}#{index}.{target.Extension}";
                return new(
                    target.Extension,
                    Path.Combine(receivedDirectory, fileName),
                    Path.Combine(verifiedDirectory, fileName),
                    target.IsString);
            };

            if (!VerifierSettings.AssertOnlyEnabled)
            {
                IoHelpers.DeleteDirectory(receivedDirectory);
            }
        }
        else
        {
            if (!VerifierSettings.AssertOnlyEnabled)
            {
                Directory.CreateDirectory(directoryPrefix);
            }

            findVerifiedFiles = () => IoHelpers.Files(directoryPrefix, "*.verified.*");

            getFileNames = target =>
                new(
                    target.Extension,
                    Path.Combine(directoryPrefix, $"{target.NameOrTarget}{receivedUniqueness}.received.{target.Extension}"),
                    Path.Combine(directoryPrefix, $"{target.NameOrTarget}.verified.{target.Extension}"),
                    target.IsString);
            getIndexedFileNames = (target, index) =>
                new(
                    target.Extension,
                    Path.Combine(directoryPrefix, $"{target.NameOrTarget}#{index}{receivedUniqueness}.received.{target.Extension}"),
                    Path.Combine(directoryPrefix, $"{target.NameOrTarget}#{index}.verified.{target.Extension}"),
                    target.IsString);

            if (!VerifierSettings.AssertOnlyEnabled)
            {
                IoHelpers.DeleteFiles(directoryPrefix, $"*{receivedUniqueness}.received.*");
            }
        }
    }

    // The directory convention derives both the received and the verified paths from the verified
    // prefix, so, unlike the file convention, the received paths are shared by every target framework.
    // When multiple frameworks are targeted, scope the received side to the runtime and version so the
    // runs of each framework do not delete or overwrite each others received output. The verified paths
    // are deliberately left alone, so accepting is unaffected. If the test already opted into
    // UniqueForRuntimeAndVersion then the prefix separates the frameworks and nothing is needed.
    static string ReceivedUniquenessForDirectoryConvention(Namer namer)
    {
        if (!VerifierSettings.TargetsMultipleFramework ||
            namer.ResolveUniqueForRuntimeAndVersion())
        {
            return string.Empty;
        }

        return $".{Namer.RuntimeAndVersion}";
    }

    string PrefixForDirectoryConvention(Namer namer, string typeAndMethod, Action<StringBuilder>? verifiedParameters)
    {
        var uniquenessVerified = GetUniquenessVerified(PrefixUnique.SharedUniqueness(namer), namer);

        if (settings.FileName is not null)
        {
            return $"{settings.FileName}{uniquenessVerified}";
        }

        if (settings.ignoreParametersForVerified)
        {
            return $"{typeAndMethod}{uniquenessVerified}";
        }

        var builder = new StringBuilder(typeAndMethod);
        verifiedParameters?.Invoke(builder);
        builder.Append(uniquenessVerified);
        return builder.ToString();
    }

    static bool ShouldUseUniqueDirectorySplitMode(VerifySettings settings) =>
        settings.UseUniqueDirectorySplitMode
            .GetValueOrDefault(VerifierSettings.UseUniqueDirectorySplitMode);

    void InitForFileConvention(Namer namer, string typeAndMethod, Action<StringBuilder>? receivedParameters, Action<StringBuilder>? verifiedParameters)
    {
        var (receivedPrefix, verifiedPrefix) = PrefixForFileConvention(namer, typeAndMethod, receivedParameters, verifiedParameters);

        var pathPrefixReceived = Path.Combine(directory, receivedPrefix);
        var pathPrefixVerified = Path.Combine(directory, verifiedPrefix);
        this.pathPrefixReceived = pathPrefixReceived;
        // Inline verifies have no file prefix to collide on, and multiple inline
        // verifies per test method are legal, so skip prefix uniqueness
        if (settings.inline is null)
        {
            // intentionally do not validate filePathPrefixVerified
            ValidatePrefix(settings, pathPrefixReceived);
        }

        findVerifiedFiles = () => MatchingFileFinder.FindVerified(verifiedPrefix, directory);

        getFileNames = target =>
        {
            if (target.Name is null)
            {
                return new(
                    target.Extension,
                    $"{pathPrefixReceived}.received.{target.Extension}",
                    $"{pathPrefixVerified}.verified.{target.Extension}",
                    target.IsString);
            }

            return new(
                target.Extension,
                $"{pathPrefixReceived}#{target.Name}.received.{target.Extension}",
                $"{pathPrefixVerified}#{target.Name}.verified.{target.Extension}",
                target.IsString);
        };
        getIndexedFileNames = (target, index) =>
        {
            if (target.Name is null)
            {
                return new(
                    target.Extension,
                    $"{pathPrefixReceived}#{index}.received.{target.Extension}",
                    $"{pathPrefixVerified}#{index}.verified.{target.Extension}",
                    target.IsString);
            }

            return new(
                target.Extension,
                $"{pathPrefixReceived}#{target.Name}.{index}.received.{target.Extension}",
                $"{pathPrefixVerified}#{target.Name}.{index}.verified.{target.Extension}",
                target.IsString);
        };

        if (!VerifierSettings.AssertOnlyEnabled)
        {
            MatchingFileFinder.DeleteReceived(receivedPrefix, directory);
        }
    }

    (string receivedPrefix, string verifiedPrefix) PrefixForFileConvention(Namer namer, string typeAndMethod, Action<StringBuilder>? receivedParameters, Action<StringBuilder>? verifiedParameters)
    {
        var sharedUniqueness = PrefixUnique.SharedUniqueness(namer);
        var uniquenessVerified = GetUniquenessVerified(sharedUniqueness, namer);
        var uniquenessReceived = GetUniquenessReceived(sharedUniqueness, uniquenessVerified);

        if (settings.FileName is not null)
        {
            return (
                $"{settings.FileName}{uniquenessReceived}",
                $"{settings.FileName}{uniquenessVerified}");
        }

        var receivedBuilder = new StringBuilder(typeAndMethod);
        receivedParameters?.Invoke(receivedBuilder);
        receivedBuilder.Append(uniquenessReceived);
        var receivedPrefix = receivedBuilder.ToString();
        if (settings.ignoreParametersForVerified)
        {
            return (
                receivedPrefix,
                $"{typeAndMethod}{uniquenessVerified}");
        }

        var verifiedBuilder = new StringBuilder(typeAndMethod);
        verifiedParameters?.Invoke(verifiedBuilder);
        verifiedBuilder.Append(uniquenessVerified);
        return (
            receivedPrefix,
            verifiedBuilder.ToString());
    }

    // When multiple frameworks are targeted, the received file uses the runtime and version, so that
    // the concurrent runs of each framework do not overwrite each others received files. Otherwise
    // only one runtime is in play, so the received file can use the same uniqueness as the verified
    // file. Keeping the two aligned allows tooling to pair a received file with its verified file.
    // Mutates sharedUniqueness, so GetUniquenessVerified, which takes a copy, has to be called first.
    static UniquenessList GetUniquenessReceived(UniquenessList sharedUniqueness, UniquenessList uniquenessVerified)
    {
        if (!VerifierSettings.TargetsMultipleFramework)
        {
            return uniquenessVerified;
        }

        sharedUniqueness.Add(Namer.RuntimeAndVersion);
        return sharedUniqueness;
    }

    static UniquenessList GetUniquenessVerified(UniquenessList sharedUniqueness, Namer namer)
    {
        var uniquenessVerified = new UniquenessList(sharedUniqueness);

        if (namer.ResolveUniqueForRuntimeAndVersion())
        {
            uniquenessVerified.Add(Namer.RuntimeAndVersion);
        }
        else
        {
            if (namer.ResolveUniqueForRuntime())
            {
                uniquenessVerified.Add(Namer.Runtime);
            }
        }

        return uniquenessVerified;
    }

    static string ResolveDirectory(string sourceFile, VerifySettings settings, PathInfo pathInfo)
    {
        var sourceFileDirectory = IoHelpers.ResolveDirectoryFromSourceFile(sourceFile);
        var pathInfoDirectory = pathInfo.Directory;
        if (ContinuousTestingDetector.IsNCrunch)
        {
            var ncrunchProjectDirectory = ContinuousTestingDetector.NCrunchOriginalProjectDirectory;
            var projectDirectory = ProjectDirectoryFinder.Find(sourceFileDirectory);
            sourceFileDirectory = sourceFileDirectory.Replace(projectDirectory, ncrunchProjectDirectory);
            pathInfoDirectory = pathInfoDirectory?.Replace(projectDirectory, ncrunchProjectDirectory);
        }

        var settingsOrInfoDirectory = settings.Directory ?? pathInfoDirectory;

        if (settingsOrInfoDirectory is null)
        {
            return sourceFileDirectory;
        }

        var mappedSettingsOrInfoDirectory = IoHelpers.GetMappedBuildPath(settingsOrInfoDirectory);
        var directory = Path.Combine(sourceFileDirectory, mappedSettingsOrInfoDirectory);
        if (!VerifierSettings.AssertOnlyEnabled)
        {
            Directory.CreateDirectory(directory);
        }

        return directory;
    }

    public Task<VerifyResult> Verify(object? target, IEnumerable<Target> rawTargets) =>
        VerifyInner(target, null, rawTargets, true, false);

    public Task<VerifyResult> Verify(Target target) =>
        VerifyInner([target]);

    public Task<VerifyResult> Verify(IEnumerable<Target> targets) =>
        VerifyInner(targets);

    static void ValidatePrefix(VerifySettings settings, string filePathPrefix)
    {
        if (VerifierSettings.AssertOnlyEnabled ||
            settings.UniquePrefixDisabled ||
            VerifierSettings.UniquePrefixDisabled)
        {
            return;
        }

        PrefixUnique.CheckPrefixIsUnique(filePathPrefix);
    }

    public void Dispose()
    {
        settings.RunAfterCallbacks();

        counter.Dispose();
    }
}
