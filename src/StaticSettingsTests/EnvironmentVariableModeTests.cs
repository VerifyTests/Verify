using System.Diagnostics;

// Lives here, rather than in Verify.Tests, since ReadEnvironmentVariables mutates static
// VerifierSettings state, and this project runs serially with BaseTest resetting between tests.
public class EnvironmentVariableModeTests :
    BaseTest
{
    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData(" True ")]
    [InlineData("1")]
    [InlineData(" 1 ")]
    [InlineData("yes")]
    [InlineData("YES")]
    [InlineData("on")]
    [InlineData("ON")]
    public void ParseEnvironmentVariable_TrueValues(string value) =>
        Assert.True(VerifierSettings.ParseEnvironmentVariable("Verify_AssertOnly", value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("false")]
    [InlineData("FALSE")]
    [InlineData(" False ")]
    [InlineData("0")]
    [InlineData("no")]
    [InlineData("NO")]
    [InlineData("off")]
    [InlineData("OFF")]
    public void ParseEnvironmentVariable_FalseValues(string? value) =>
        Assert.False(VerifierSettings.ParseEnvironmentVariable("Verify_AssertOnly", value));

    [Theory]
    [InlineData("invalid")]
    [InlineData("2")]
    [InlineData("maybe")]
    [InlineData("tru")]
    [InlineData("nope")]
    public void ParseEnvironmentVariable_InvalidValuesReturnFalseWithoutThrowing(string value)
    {
        Assert.False(VerifierSettings.ParseEnvironmentVariable("Verify_AssertOnly", value));
        Assert.False(VerifierSettings.ParseEnvironmentVariable("Verify_FailFast", value));
    }

    [Fact]
    public async Task ReadEnvironmentVariablesActivatesAssertOnlyAndFailFast()
    {
        var originalAssertOnly = Environment.GetEnvironmentVariable("Verify_AssertOnly");
        var originalFailFast = Environment.GetEnvironmentVariable("Verify_FailFast");
        try
        {
            Environment.SetEnvironmentVariable("Verify_AssertOnly", "yes");
            Environment.SetEnvironmentVariable("Verify_FailFast", "1");
            VerifierSettings.ReadEnvironmentVariables();

            Assert.True(VerifierSettings.AssertOnlyEnabled);
            Assert.True(VerifierSettings.FailFastEnabled);

            using var temp = new TempDirectory();
            var verified = temp.BuildPath("EnvTest.verified.txt");
            await File.WriteAllTextAsync(verified, "expected");
            var settings = new VerifySettings();
            settings.UseDirectory(temp);
            settings.UseFileName("EnvTest");

            var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", settings));

            Assert.Contains("NotEqual", exception.Message);
            Assert.DoesNotContain(".received.", exception.Message);
            Assert.DoesNotContain("FileContent:", exception.Message);
            Assert.Equal([verified], Directory.GetFiles(temp.Path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Verify_AssertOnly", originalAssertOnly);
            Environment.SetEnvironmentVariable("Verify_FailFast", originalFailFast);
        }
    }

    [Fact]
    public async Task Verify_AssertOnly_EnvVarActivatesEndToEndInSubprocess() =>
        await RunSubprocessProbe("AssertOnly", assertOnly: "true", failFast: null);

    [Fact]
    public async Task Verify_FailFast_EnvVarActivatesEndToEndInSubprocess() =>
        await RunSubprocessProbe("FailFast", assertOnly: null, failFast: "1");

    [Fact]
    public async Task Verify_BothEnvVarsActivateEndToEndInSubprocess() =>
        await RunSubprocessProbe("Both", assertOnly: "yes", failFast: "on");

    [Fact]
    public async Task InvalidEnvVarsDoNotThrowDuringStaticInitInSubprocess() =>
        await RunSubprocessProbe("Invalid", assertOnly: "bogus", failFast: "not-a-bool");

    static async Task RunSubprocessProbe(string mode, string? assertOnly, string? failFast)
    {
        var assemblyPath = typeof(EnvironmentVariableModeTests).Assembly.Location;
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(assemblyPath);
        startInfo.ArgumentList.Add("-method");
        startInfo.ArgumentList.Add($"*{nameof(EnvironmentVariableSubprocessProbe)}.{nameof(EnvironmentVariableSubprocessProbe.Probe)}*");
        startInfo.Environment["Verify_TestSubprocessMode"] = mode;
        if (assertOnly is null)
        {
            startInfo.Environment.Remove("Verify_AssertOnly");
        }
        else
        {
            startInfo.Environment["Verify_AssertOnly"] = assertOnly;
        }

        if (failFast is null)
        {
            startInfo.Environment.Remove("Verify_FailFast");
        }
        else
        {
            startInfo.Environment["Verify_FailFast"] = failFast;
        }

        using var process = Process.Start(startInfo)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        Assert.True(
            process.ExitCode == 0,
            $"Subprocess probe '{mode}' failed with exit code {process.ExitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
    }
}

// Does not inherit BaseTest so VerifierSettings.Reset() is NOT called before asserting
// the values loaded during static initialization from process environment variables.
public class EnvironmentVariableSubprocessProbe
{
    [Fact]
    public async Task Probe()
    {
        var mode = Environment.GetEnvironmentVariable("Verify_TestSubprocessMode");
        if (string.IsNullOrEmpty(mode))
        {
            return;
        }

        switch (mode)
        {
            case "AssertOnly":
                Assert.True(VerifierSettings.AssertOnlyEnabled);
                Assert.False(VerifierSettings.FailFastEnabled);
                using (var temp = new TempDirectory())
                {
                    var settings = new VerifySettings();
                    settings.UseDirectory(temp);
                    var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", settings));
                    Assert.DoesNotContain("Received:", exception.Message);
                    Assert.DoesNotContain(".received.", exception.Message);
                    Assert.Empty(Directory.GetFiles(temp.Path));
                }

                break;

            case "FailFast":
                Assert.False(VerifierSettings.AssertOnlyEnabled);
                Assert.True(VerifierSettings.FailFastEnabled);
                using (var temp = new TempDirectory())
                {
                    var verified = temp.BuildPath($"{nameof(EnvironmentVariableSubprocessProbe)}.{nameof(Probe)}.verified.txt");
                    await File.WriteAllTextAsync(verified, "expected");
                    var settings = new VerifySettings();
                    settings.UseDirectory(temp);
                    settings.DisableDiff();
                    var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", settings));
                    Assert.Contains("NotEqual", exception.Message);
                    Assert.DoesNotContain("FileContent:", exception.Message);
                }

                break;

            case "Both":
                Assert.True(VerifierSettings.AssertOnlyEnabled);
                Assert.True(VerifierSettings.FailFastEnabled);
                using (var temp = new TempDirectory())
                {
                    var verified = temp.BuildPath($"{nameof(EnvironmentVariableSubprocessProbe)}.{nameof(Probe)}.verified.txt");
                    await File.WriteAllTextAsync(verified, "expected");
                    var settings = new VerifySettings();
                    settings.UseDirectory(temp);
                    var exception = await Assert.ThrowsAsync<VerifyException>(() => Verify("actual", settings));
                    Assert.Contains("NotEqual", exception.Message);
                    Assert.DoesNotContain(".received.", exception.Message);
                    Assert.DoesNotContain("FileContent:", exception.Message);
                    Assert.Equal([verified], Directory.GetFiles(temp.Path));
                }

                break;

            case "Invalid":
                Assert.False(VerifierSettings.AssertOnlyEnabled);
                Assert.False(VerifierSettings.FailFastEnabled);
                break;

            default:
                throw new($"Unknown probe mode: {mode}");
        }
    }
}
