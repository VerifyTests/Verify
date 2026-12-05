namespace VerifyTests;

static class Comparer
{
    public static async Task<EqualityResult> Text(FilePair filePair, StringBuilder received, VerifySettings settings, bool bypassComparer = false)
    {
        if (VerifierSettings.AssertOnlyEnabled)
        {
            var info = new FileInfo(filePair.VerifiedPath);
            if (!info.Exists ||
                info.Length == 0)
            {
                return new(Equality.New, null, received, null);
            }
        }
        else
        {
            IoHelpers.DeleteFileIfEmpty(filePair.VerifiedPath);
            if (!File.Exists(filePair.VerifiedPath))
            {
                IoHelpers.WriteText(filePair.ReceivedPath, received);
                return new(Equality.New, null, received, null);
            }
        }

        // Read with the configured encoding so a BOM-less non-UTF8 UseEncoding
        // round-trips (writes go through the same encoding).
        var verified = await File.ReadAllTextAsync(filePair.VerifiedPath, VerifierSettings.Encoding);
        if (verified.Contains('\r'))
        {
            if (!VerifierSettings.fixNewlinesOnRead)
            {
                // Write received before throwing. Otherwise the run produces no output at all,
                // which reads as "verify silently did nothing" rather than a line ending problem.
                // Accepting the received file also rewrites verified with \n endings.
                if (!VerifierSettings.AssertOnlyEnabled)
                {
                    IoHelpers.WriteText(filePair.ReceivedPath, received);
                }

                throw new VerifiedLineEndingException(filePair.VerifiedPath, filePair.Extension);
            }

            verified = verified
                .Replace("\r\n", "\n")
                .Replace('\r', '\n');
        }

        // The tolerance applies to what is compared, not to what is reported: the result carries
        // the verified text as the file holds it
        var result = await CompareStrings(
            filePair.Extension,
            received,
            ApplyTrailingNewlineTolerance(verified, received.Length),
            settings,
            bypassComparer);
        if (result.IsEqual)
        {
            return new(Equality.Equal, null, received, verified);
        }

        if (!VerifierSettings.AssertOnlyEnabled)
        {
            IoHelpers.WriteText(filePair.ReceivedPath, received);
        }

        return new(Equality.NotEqual, result.Message, received, verified);
    }

    /// <summary>
    /// Only a single trailing \n, and only where it is the sole difference in length. An editor
    /// adding a final newline to verified is tolerated, a genuine content change is not.
    /// <para>
    /// Applied by the caller rather than inside the comparison, because an inline snapshot reports
    /// what it compared against and so has to know what that turned out to be.
    /// </para>
    /// </summary>
    internal static string ApplyTrailingNewlineTolerance(string verified, int receivedLength) =>
        VerifierSettings.ignoreTrailingNewline &&
        verified.Length - 1 == receivedLength &&
        verified[^1] == '\n'
            ? verified[..^1]
            : verified;

    /// <summary>
    /// Ordinal, then whatever string comparer the settings register for the extension. Shared with
    /// the inline path, which used to compare ordinally and stop there.
    /// </summary>
    internal static Task<CompareResult> CompareStrings(string extension, StringBuilder received, string verified, VerifySettings settings, bool bypassComparer)
    {
        var isEqual = received.Equals(verified.AsSpan());
        if (!isEqual &&
            !bypassComparer &&
            settings.TryFindStringComparer(extension, out var compare))
        {
            return compare(received.ToString(), verified, settings.Context);
        }

        return Task.FromResult(new CompareResult(isEqual));
    }
}
