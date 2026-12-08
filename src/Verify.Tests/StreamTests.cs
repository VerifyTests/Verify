public class StreamTests
{
    [Fact]
    public Task Stream() =>
        Verify(
            new MemoryStream(
            [
                1
            ]));

#pragma warning disable IDE0017
    [Fact]
    public Task MemoryStreamNotAtStart()
    {
        var stream = new MemoryStream(
        [
            1
        ]);
        stream.Position = 1;
        return Verify(stream);
    }

    [Fact]
    public Task MemoryStreamWithExtensionNotAtStart()
    {
        var stream = new MemoryStream(
        [
            1
        ]);
        stream.Position = 1;
        return Verify(stream, extension: "bin");
    }
#pragma warning restore IDE0017

    class LengthNotSupportedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override long Length =>
            throw new NotSupportedException();
    }

    [Fact]
    public Task LengthNotSupportedException() =>
        Verify(
            new LengthNotSupportedStream(
            [
                1
            ]));

    [Fact]
    public Task StreamTask() =>
        Verify(
            Task.FromResult(
                new MemoryStream(
                [
                    1
                ])));

    [Fact]
    public Task ByteArray() =>
        Verify(
        [
            1
        ]);

    [Fact]
    public Task ByteArrayTask() =>
        Verify(
            Task.FromResult(
                new byte[]
                {
                    1
                }));

    [Fact]
    public Task ByteArrayWithExtension() =>
        Verify(
            [
                1
            ],
            "bin");

    [Fact]
    public Task StreamMember()
    {
        var stream = new MemoryStream("value"u8.ToArray());
        return Verify(
            new
            {
                stream
            });
    }

    [Fact]
    public Task VerifyBytes() =>
        Verify(ProjectFiles.sample_jpg.ReadAllBytes(), "jpg");

    [Fact]
    public async Task EmptyBinary()
    {
        var exception = await Assert.ThrowsAsync<Exception>(() => Verify([], "bin"));
        Assert.StartsWith("Empty data is not allowed. Path: ", exception.InnerException!.Message);
    }

    [Fact]
    public Task NestedByteArray() =>
        Verify(
            new
            {
                bytes = new byte[]
                {
                    1
                }
            });

    // The docs snippets below show plain System.IO calls, not the ProjectFiles API
#pragma warning disable PROJFILES009

    #region StreamWithExtension

    [Fact]
    public Task StreamWithExtension()
    {
        var stream = new MemoryStream(File.ReadAllBytes("sample.png"));
        return Verify(stream, "png");
    }

    #endregion

    #region FileStream

    [Fact]
    public Task FileStream() =>
        Verify(File.OpenRead("sample.txt"));

    #endregion

#pragma warning restore PROJFILES009

    [Fact]
    public Task FileStreamTask() =>
        Verify(Task.FromResult(ProjectFiles.sample_txt.OpenRead()));

    [Fact]
    public Task StreamNotAtStart()
    {
        var stream = new MemoryStream(
        [
            1,
            2,
            3,
            4
        ])
        {
            Position = 2
        };
        return Verify(stream);
    }

    [Fact]
    public Task StreamNotAtStartAsText()
    {
        var stream = new MemoryStream("foo"u8.ToArray())
        {
            Position = 2
        };
        return Verify(stream, "txt");
    }

    [Fact]
    public Task NoLengthStream()
    {
        var stream = new NoLengthStream(
        [
            1
        ]);

        return Verify(stream);
    }

    [Fact]
    public Task Streams() =>
        Verify(
            new List<Stream>
            {
                new MemoryStream(
                [
                    1
                ]),
                new MemoryStream(
                [
                    2
                ])
            },
            "bin");

    [Fact]
    public Task StreamsWithInfo() =>
        Verify(
            new List<Stream>
            {
                new MemoryStream(
                [
                    1
                ]),
                new MemoryStream(
                [
                    2
                ])
            },
            "bin",
            info: "info");

    [Fact]
    public Task VerifyBytesAsync() =>
        Verify(File.ReadAllBytesAsync(ProjectFiles.sample_jpg), "jpg");

    #region VerifyFile

    [Fact]
    public Task VerifyFilePath() =>
        VerifyFile("sample.txt");

    #endregion

    #region VerifyFileExtension

    [Fact]
    public Task VerifyFilePathWithExtension() =>
        VerifyFile("sample.txt", extension: "csv");

    #endregion

#if NET6_0_OR_GREATER
    [Fact]
    public async Task VerifyFileNotLocked()
    {
        await VerifyFile(ProjectFiles.sampleNotLocked_txt.Path);
        Assert.False(FileEx.IsFileLocked(ProjectFiles.sampleNotLocked_txt));
    }

#endif

    #region VerifyFileWithInfo

    [Fact]
    public Task VerifyFileWithInfo() =>
        VerifyFile(
            "sample.txt",
            info: "the info");

    #endregion

    [Fact]
    public Task VerifyFileWithAppend() =>
        VerifyFile(ProjectFiles.sample_txt.Path)
            .AppendValue("key", "value");

    [Fact]
    public Task OnlyExtension() =>
        VerifyFile(ProjectFiles._sample.Path);

    [Fact]
    public async Task OnlyExtensionAppendFile() =>
        await VerifyFile(ProjectFiles.sample_txt.Path)
            .AppendFile(ProjectFiles._sample.Path);

    [Fact]
    public async Task OnlyExtensionAppendTextFile() =>
        await VerifyFile(ProjectFiles.sample_txt.Path)
            .AppendFile(ProjectFiles._txt.Path);
}