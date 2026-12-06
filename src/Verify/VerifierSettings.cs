namespace VerifyTests;

public static partial class VerifierSettings
{
    internal static bool omitContentFromException;

    public static void OmitContentFromException() =>
        omitContentFromException = true;

    internal static bool AssertOnlyEnabled { get; private set; } = ReadEnvironmentVariable("Verify_AssertOnly");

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

    internal static bool FailFastEnabled { get; private set; } = ReadEnvironmentVariable("Verify_FailFast");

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

    // A Verify_AssertOnly or Verify_FailFast value that is not a bool. Every verification throws it
    // (ThrowIfEnvironmentVariableInvalid) rather than treating the mode as off, since a typo would
    // otherwise drop a run that is meant to write nothing back to writing files, and say so
    // nowhere. Not thrown where it is read: that is the type initializer, and a throw there poisons
    // VerifierSettings with a TypeInitializationException.
    // No initializer, so the order the partial declarations initialize in cannot reset what the
    // property initializers above recorded.
    static string? invalidEnvironmentVariable;

    internal static void ReadEnvironmentVariables()
    {
        invalidEnvironmentVariable = null;
        AssertOnlyEnabled = ReadEnvironmentVariable("Verify_AssertOnly");
        FailFastEnabled = ReadEnvironmentVariable("Verify_FailFast");
    }

    static bool ReadEnvironmentVariable(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (TryParseEnvironmentVariable(value, out var result))
        {
            return result;
        }

        invalidEnvironmentVariable ??= $"Could not convert the `{name}` environment variable to a bool. Value: `{value}`. Expected one of: true, false, 1, 0, yes, no, on, off.";
        return false;
    }

    /// <summary>
    /// Case insensitive and trimmed. Unset or blank is false.
    /// </summary>
    internal static bool TryParseEnvironmentVariable(string? value, out bool result)
    {
        result = false;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        // ReSharper disable once RedundantSuppressNullableWarningExpression
        switch (value!.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "yes":
            case "on":
                result = true;
                return true;
            case "false":
            case "0":
            case "no":
            case "off":
                return true;
            default:
                return false;
        }
    }

    internal static void ThrowIfEnvironmentVariableInvalid()
    {
        if (invalidEnvironmentVariable is { } message)
        {
            throw new(message);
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