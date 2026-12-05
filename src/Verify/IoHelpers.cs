namespace VerifyTests;

static class IoHelpers
{
    static IoHelpers()
    {
        DirectorySeparator = Path.DirectorySeparatorChar;
        if (DirectorySeparator == '/')
        {
            AltDirectorySeparator = '\\';
        }
        else
        {
            AltDirectorySeparator = '/';
        }
    }

    public static char DirectorySeparator { get; }
    public static char AltDirectorySeparator { get; }

    static readonly char[] separators =
    [
        '\\',
        '/'
    ];

    public static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }

    public static void DeleteFileIfEmpty(string path)
    {
        var info = new FileInfo(path);
        if (info is {Exists: true, Length: 0})
        {
            info.Delete();
        }
    }

    public static void DeleteFiles(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        DeleteFiles(Files(directory, pattern));
    }

    public static IEnumerable<string> Files(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories);
    }

    public static void DeleteFiles(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            DeleteFile(file);
        }
    }

    public static void DeleteFile(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch
        {
        }
    }

    [Conditional("DEBUG")]
    public static void ValidateOsPathSeparators(string path, [CallerArgumentExpression("path")] string argumentName = "")
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            if (path.Contains('/'))
            {
                throw new($"Path '{argumentName}' should not contain / on windows: {path}");
            }
        }
        else
        {
            if (path.Contains('\\'))
            {
                throw new($"Path '{argumentName}' should not contain \\ on mac/linux: {path}");
            }
        }
    }

    public static void MoveToStart(this Stream stream)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }
    }

    public static void ThrowIfEmpty(this Stream stream)
    {
        if (stream.Length == 0)
        {
            throw new("Empty data not supported.");
        }
    }

#if NET6_0_OR_GREATER
    public static async Task DisposeAsyncEx(this Stream stream) =>
        await stream.DisposeAsync();
#else
    public static Task DisposeAsyncEx(this Stream stream)
    {
        stream.Dispose();
        return Task.CompletedTask;
    }
#endif

    static FileStream OpenWrite(string path)
    {
        try
        {
            return new(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 4096, useAsync: true);
        }
        catch (IOException) when (FileLockKiller.Enabled)
        {
            FileLockKiller.KillProcessesLockingFile(path);
            return new(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 4096, useAsync: true);
        }
    }

    public static void CopyFile(string source, string destination)
    {
        try
        {
            File.Copy(source, destination, true);
        }
        catch (IOException) when (FileLockKiller.Enabled)
        {
            FileLockKiller.KillProcessesLockingFile(destination);
            File.Copy(source, destination, true);
        }
    }

    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);

    public static long Length(string file) =>
        new FileInfo(file).Length;

    public static async Task<StringBuilder> ReadStringBuilderWithFixedLines(this Stream stream)
    {
        stream.MoveToStart();
        using var reader = new StreamReader(stream);

        return await ReadStringBuilderWithFixedLines(reader);
    }

    internal static async Task<StringBuilder> ReadStringBuilderWithFixedLines(TextReader reader)
    {
        var contents = await reader.ReadToEndAsync();
        return contents.ToStringBuilderWithFixedLines();
    }

    internal static StringBuilder ToStringBuilderWithFixedLines(this string contents)
    {
        var builder = new StringBuilder(contents);
        if (contents.Contains('\r'))
        {
            builder.FixNewlines();
        }

        return builder;
    }

    internal static void WriteText(string path, StringBuilder text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new StreamWriter(path, false, VerifierSettings.Encoding);
        writer.Write(text);
    }

    public static string GetRelativePath(string directory, string file)
    {
        var fullPath = Path.Combine(directory, file);
        var last = directory[^1];
        if (last == Path.DirectorySeparatorChar ||
            last == Path.AltDirectorySeparatorChar)
        {
            return fullPath[directory.Length..];
        }

        return fullPath[(directory.Length + 1)..];
    }

    static VirtualizedRunHelper? virtualizedRunHelper;
    static ConcurrentDictionary<Assembly, VirtualizedRunHelper> virtualizedRunHelpers = [];

    internal static void MapPathsForCallingAssembly(Assembly assembly) =>
        virtualizedRunHelper = GetForAssembly(assembly);

    internal static string GetMappedBuildPath(string path)
    {
        if (virtualizedRunHelper == null)
        {
            return path;
        }

        return virtualizedRunHelper.GetMappedBuildPath(path);
    }

    internal static string GetMappedBuildPath(string path, Assembly assembly)
    {
        var helper = GetForAssembly(assembly);
        return helper.GetMappedBuildPath(path);
    }

    static VirtualizedRunHelper GetForAssembly(Assembly assembly) =>
        virtualizedRunHelpers.GetOrAdd(assembly, _ => new(_));

    /// <summary>
    /// Resolve directory path from a given source file path, this method will remap the path if the .dll was built on a
    /// system (e.g. Windows) and the tests are run on another one (e.g. Linux though WSL or docker)
    /// </summary>
    internal static string ResolveDirectoryFromSourceFile(string sourceFile)
    {
        var mappedFile = GetMappedBuildPath(sourceFile);

        var index = mappedFile.LastIndexOfAny(separators);
        if (index > 0)
        {
            return mappedFile[..index];
        }

        throw new($"Unable to resolve directory. sourceFile: {sourceFile}");
    }

    public static async Task WriteStream(string path, Stream stream)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (stream is FileStream fileStream)
        {
            if (fileStream.Length == 0)
            {
                throw new($"Empty data is not allowed. Path: {fileStream.Name}");
            }

            if (TryFileCopy(fileStream, path))
            {
                return;
            }

            // The fast path could not re-open the source by path; fall back to
            // copying through the existing handle. Reset first so the whole file
            // is written, matching File.Copy semantics.
            if (fileStream.CanSeek)
            {
                fileStream.MoveToStart();
            }
        }

        // keep using scope to stream is flushed
        // ReSharper disable once UseAwaitUsing
        using (var targetStream = OpenWrite(path))
        {
            await stream.SafeCopy(targetStream);
        }

        if (new FileInfo(path).Length == 0)
        {
            throw new($"Empty data is not allowed. Path: {path}");
        }
    }

    // Copies a FileStream by path (avoiding a read through the managed stream)
    // when safe. Returns false — so the caller falls back to a handle copy — for
    // handle-based streams (Name is not a rooted path) or when the source cannot
    // be re-opened because it is held with a conflicting mode (writable /
    // FileShare.None on Windows).
    static bool TryFileCopy(FileStream fileStream, string path)
    {
        var name = fileStream.Name;
        if (!Path.IsPathRooted(name))
        {
            return false;
        }

        try
        {
            File.Copy(name, path, true);
            return true;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}