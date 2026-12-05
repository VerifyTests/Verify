namespace VerifyTests;

public static partial class VerifierSettings
{
    internal static bool omitContentFromException;

    public static void OmitContentFromException() =>
        omitContentFromException = true;

    internal static bool AssertOnlyEnabled { get; private set; } = ParseEnvironmentVariable("Verify_AssertOnly");

    /// <summary>
    /// Run Verify in pure read-only assertion mode with zero disk or IPC side effects.
    /// No received files, directories, intermediate maps, source edits, diff tools,
    /// attachments, or review/accept callbacks are executed. Overrides AutoVerify.
    /// Can also be enabled via the <c>Verify_AssertOnly</c> environment variable.
    /// </summary>
    public static void AssertOnly()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        AssertOnlyEnabled = true;
    }

    internal static bool FailFastEnabled { get; private set; } = ParseEnvironmentVariable("Verify_FailFast");

    /// <summary>
    /// Short-circuit verification on the first mismatch or missing snapshot,
    /// deferring verified-file directory scans until all targets match and throwing
    /// a minimal exception without diff computation.
    /// Can also be enabled via the <c>Verify_FailFast</c> environment variable.
    /// </summary>
    public static void FailFast()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        FailFastEnabled = true;
    }

    internal static void ReadEnvironmentVariables()
    {
        AssertOnlyEnabled = ParseEnvironmentVariable("Verify_AssertOnly");
        FailFastEnabled = ParseEnvironmentVariable("Verify_FailFast");
    }

    internal static bool ParseEnvironmentVariable(string name) =>
        ParseEnvironmentVariable(name, Environment.GetEnvironmentVariable(name));

    internal static bool ParseEnvironmentVariable(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        // Parse leniently and never throw: this runs from static initialization,
        // so throwing would poison the type and surface as a TypeInitializationException
        // that masks the actual snapshot diff on every failing test.
        // ReSharper disable once RedundantSuppressNullableWarningExpression
        switch (value!.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "yes":
            case "on":
                return true;
            case "false":
            case "0":
            case "no":
            case "off":
                return false;
            default:
                Trace.WriteLine($"Could not convert `{name}` environment variable to a bool. Value: {value}. Treating as false.");
                return false;
        }
    }

    internal static TextDiffFormat? textDiffFormat = TextDiffFormat.Compact;

    /// <summary>
    /// The format of the line diff shown in the exception message when a text file does not match
    /// and no string comparer supplied a message. Defaults to <see cref="TextDiffFormat.Compact"/>.
    /// </summary>
    public static void UseTextDiffFormat(TextDiffFormat format)
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        textDiffFormat = format;
    }

    /// <summary>
    /// Show the full received and verified text in the exception message, instead of a line diff,
    /// when a text file does not match. Does not affect launching a diff tool.
    /// </summary>
    public static void DisableTextDiff()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        textDiffFormat = null;
    }

    /// <summary>
    /// Automatically accept the results of all tests.
    /// </summary>
    // ReSharper disable once UnusedParameter.Global
    public static void AutoVerify(bool includeBuildServer = true, bool throwException = false) =>
        AutoVerify((_, _, _) => true, includeBuildServer, throwException);

    /// <summary>
    /// Automatically accept the results of all tests.
    /// </summary>
    // ReSharper disable once UnusedParameter.Global
    public static void AutoVerify(GlobalAutoVerify autoVerify, bool includeBuildServer = true, bool throwException = false)
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        if (!includeBuildServer && BuildServerDetector.Detected)
        {
            return;
        }

        VerifierSettings.autoVerify = autoVerify;
        VerifierSettings.throwException = throwException;
    }

    internal static GlobalAutoVerify? autoVerify;
    internal static bool throwException;

    internal static bool fixNewlinesOnRead;

    /// <summary>
    /// Normalize `\r\n` and `\r` to `\n` when reading verified files, instead of rejecting a
    /// verified file that contains a carriage return.
    /// Has side effects. See https://github.com/VerifyTests/Verify/blob/main/docs/newline-tolerance.md
    /// </summary>
    public static void FixNewlinesOnRead()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        fixNewlinesOnRead = true;
    }

    internal static bool ignoreTrailingNewline;

    /// <summary>
    /// Treat a verified file that has a single trailing `\n`, where that newline is the only
    /// difference, as equal to the received content.
    /// Has side effects, and can mask a real change in trailing newlines. See
    /// https://github.com/VerifyTests/Verify/blob/main/docs/newline-tolerance.md
    /// </summary>
    public static void IgnoreTrailingNewline()
    {
        InnerVerifier.ThrowIfVerifyHasBeenRun();
        ignoreTrailingNewline = true;
    }

    public static void UseUtf8NoBom() =>
        Encoding = new UTF8Encoding(false, true);

    public static void UseEncoding(Encoding encoding) =>
        Encoding = encoding;

    static Encoding encoding = new UTF8Encoding(true, true);

    internal static Encoding Encoding
    {
        get => encoding;
        private set
        {
            InnerVerifier.ThrowIfVerifyHasBeenRun();
            encoding = value;
        }
    }
}