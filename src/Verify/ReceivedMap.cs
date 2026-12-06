namespace VerifyTests;

/// <summary>
/// Records which verified file a received file belongs to.
///
/// The verified name cannot be reliably derived from the received name. Multi targeted projects add
/// the runtime and version to the received name only, and ignored parameters are kept in the received
/// name but dropped from the verified name. In process consumers get both paths from
/// <see cref="FilePair" />, but out of process tooling (accept/review tools) only sees files on disk.
/// So the mapping is recorded for that tooling to read.
///
/// Maps are written to the intermediate (obj) directory rather than next to the snapshots, so that
/// they do not clutter the directory holding the code and snapshots, and so that they are not picked
/// up by the `*.received.*` globs tooling uses to find snapshots.
///
/// The file name is derived from the received path, so a re run overwrites the same map instead of
/// accumulating. Stale maps, for example from a deleted test, are never read, since tooling looks up
/// maps by the received files that actually exist. They are removed whenever obj is cleaned.
///
/// A map is a line each: the received path, the verified path, and, for a file a converter derived
/// from a document that is itself pending, the received path of that document. The third line is
/// what lets tooling treat a document and its pages as one change to accept. It is absent for a
/// file that stands alone, and a reader from before it existed reads the first two lines of a map
/// that has it.
/// </summary>
static class ReceivedMap
{
    const string directoryName = "VerifyReceived";

    public static void Write(in FilePair file, string? source)
    {
        if (VerifierSettings.AssertOnlyEnabled ||
            BuildServerDetector.Detected)
        {
            // Maps exist for local tooling to accept snapshots. A build server has nothing to consume
            // them, and the paths recorded do not apply off the agent.
            return;
        }

        var intermediate = VerifierSettings.IntermediateDir;
        if (intermediate is null)
        {
            // The project does not consume Verify's build props, so the obj directory is unknown.
            return;
        }

        try
        {
            var directory = Path.Combine(intermediate, directoryName);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"{Fnv1a.Hash(file.ReceivedPath)}.txt");
            var content = $"{file.ReceivedPath}{Environment.NewLine}{file.VerifiedPath}";
            if (source is not null)
            {
                content = $"{content}{Environment.NewLine}{source}";
            }

            File.WriteAllText(path, content);
        }
        catch
        {
            // The map is an auxiliary artifact for tooling, so failing to write it must not change
            // the test outcome.
        }
    }

}
