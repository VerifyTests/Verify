#pragma warning disable InnerVerifyChecks
public class VerifyChecksTests
{
    static readonly string invalidDirectory;
    static readonly string partialDirectory;

    static List<string> extensions =
    [
        "txt",
        "json",
        "bin"
    ];

    static List<string> editorConfigExtensions = extensions.Except("bin").ToList();

    static VerifyChecksTests()
    {
        invalidDirectory = GetDirectory("Invalid");
        partialDirectory = GetDirectory("Partial");
        Assert.True(Directory.Exists(invalidDirectory));
        Assert.True(Directory.Exists(partialDirectory));
    }

    [Fact]
    public Task Superset() =>
        InnerVerifyChecks.Run(GetDirectory("Superset"));

    [Fact]
    public Task Valid() =>
        InnerVerifyChecks.Run(GetDirectory("Valid"));

    [Fact]
    public Task Invalid() =>
        ThrowsTask(() => InnerVerifyChecks.Run(invalidDirectory));

    [Fact]
    public Task GetExtensions() =>
        Verify(InnerVerifyChecks.GetExtensions(ProjectFiles.SolutionDirectory));

    [Fact]
    public Task IncorrectlyImportedSnapshots() =>
        ThrowsTask(() => InnerVerifyChecks.CheckIncorrectlyImportedSnapshots(invalidDirectory));

    [Fact]
    public Task GitIgnore() =>
        ThrowsTask(() => InnerVerifyChecks.CheckGitIgnore(invalidDirectory));

    [Fact]
    public Task GitAttributes() =>
        ThrowsTask(() => InnerVerifyChecks.CheckGitAttributes(invalidDirectory, extensions));

    [Fact]
    public Task EditorConfig() => ThrowsTask(() =>
        InnerVerifyChecks.CheckEditorConfig(invalidDirectory, editorConfigExtensions));

    [Fact]
    public Task PartialEditorConfig() =>
        ThrowsTask(() => InnerVerifyChecks.CheckEditorConfig(partialDirectory, editorConfigExtensions));

    [Fact]
    public Task PartialGitAttributes() =>
        ThrowsTask(() => InnerVerifyChecks.CheckGitAttributes(partialDirectory, extensions));

    [Fact]
    public Task MissingIndentEditorConfig() =>
        ThrowsTask(() => InnerVerifyChecks.CheckEditorConfig(
            GetDirectory("MissingIndent"),
            ["html", "txt"]));

    // The solution directory's .editorconfig has no Verify section and is not marked root, so the parent's applies.
    [Fact]
    public Task InheritedEditorConfig() =>
        InnerVerifyChecks.CheckEditorConfig(
            Path.Combine(GetDirectory("Inherited"), "Solution"),
            ["html", "txt"]);

    [Fact]
    public Task InheritedPartialEditorConfig() =>
        ThrowsTask(() => InnerVerifyChecks.CheckEditorConfig(
            Path.Combine(GetDirectory("Inherited"), "Solution"),
            ["html", "txt", "xml"]));

    // The solution directory's .editorconfig is marked root, so the parent's Verify section does not apply.
    [Fact]
    public Task RootEditorConfigStopsTheSearch() =>
        ThrowsTask(() => InnerVerifyChecks.CheckEditorConfig(
            Path.Combine(GetDirectory("RootStops"), "Solution"),
            ["html", "txt"]));

    [Fact]
    public Task BuildIndentSectionHeader_SingleExtension() =>
        Verify(InnerVerifyChecks.BuildIndentSectionHeader(["html", "txt"]));

    [Fact]
    public Task BuildIndentSectionHeader_MultipleExtensions() =>
        Verify(InnerVerifyChecks.BuildIndentSectionHeader(["json", "xml", "html", "txt"]));

    [Fact]
    public Task BuildIndentSectionHeader_NoIndentExtensions() =>
        Verify(InnerVerifyChecks.BuildIndentSectionHeader(["txt", "md"]));

    static string GetDirectory(string suffix) =>
        ProjectFiles.ProjectDirectory + "InnerVerifyChecksTests" + suffix;
}