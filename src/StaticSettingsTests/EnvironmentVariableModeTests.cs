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
    public void ParseEnvironmentVariable_TrueValues(string value)
    {
        Assert.True(VerifierSettings.TryParseEnvironmentVariable(value, out var result));
        Assert.True(result);
    }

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
    public void ParseEnvironmentVariable_FalseValues(string? value)
    {
        Assert.True(VerifierSettings.TryParseEnvironmentVariable(value, out var result));
        Assert.False(result);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("2")]
    [InlineData("maybe")]
    [InlineData("tru")]
    [InlineData("nope")]
    [InlineData("Y")]
    public void ParseEnvironmentVariable_InvalidValuesAreRejected(string value) =>
        Assert.False(VerifierSettings.TryParseEnvironmentVariable(value, out _));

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
            VerifierSettings.ReadEnvironmentVariables();
        }
    }

    [Fact]
    public async Task InvalidEnvironmentVariableFailsEveryVerification()
    {
        var original = Environment.GetEnvironmentVariable("Verify_AssertOnly");
        try
        {
            Environment.SetEnvironmentVariable("Verify_AssertOnly", "Y");
            VerifierSettings.ReadEnvironmentVariables();

            Assert.False(VerifierSettings.AssertOnlyEnabled);

            using var temp = new TempDirectory();
            var settings = new VerifySettings();
            settings.UseDirectory(temp);

            // Twice, since the point is that a misconfigured run cannot go on writing files
            for (var i = 0; i < 2; i++)
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() => Verify("actual", settings));
                Assert.Contains("Verify_AssertOnly", exception.Message);
                Assert.Contains("`Y`", exception.Message);
            }

            Assert.Empty(Directory.GetFiles(temp.Path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Verify_AssertOnly", original);
            VerifierSettings.ReadEnvironmentVariables();
        }
    }

    [Fact]
    public Task Verify_AssertOnly_EnvVarActivatesEndToEndInSubprocess() =>
        RunSubprocessProbe("AssertOnly", assertOnly: "true", failFast: null);

    [Fact]
    public Task Verify_FailFast_EnvVarActivatesEndToEndInSubprocess() =>
        RunSubprocessProbe("FailFast", assertOnly: null, failFast: "1");

    [Fact]
    public Task Verify_BothEnvVarsActivateEndToEndInSubprocess() =>
        RunSubprocessProbe("Both", assertOnly: "yes", failFast: "on");

    [Fact]
    public Task InvalidEnvVarsFailVerificationWithoutBreakingStaticInitInSubprocess() =>
        RunSubprocessProbe("Invalid", assertOnly: "bogus", failFast: "not-a-bool");

    static async Task RunSubprocessProbe(string mode, string? assertOnly, string? failFast)
    {
        using var temp = new TempDirectory();
        // Written by the probe once its assertions have passed. The exit code alone would also pass
        // a run whose filter matched nothing, so that no test ran at all
        var marker = Path.Combine(temp.Path, "probe-passed");

        var startInfo = BuildStartInfo();
        startInfo.ArgumentList.Add("-method");
        startInfo.ArgumentList.Add($"*{nameof(EnvironmentVariableSubprocessProbe)}.{nameof(EnvironmentVariableSubprocessProbe.Probe)}*");
        startInfo.Environment["Verify_TestSubprocessMode"] = mode;
        startInfo.Environment["Verify_TestSubprocessMarker"] = marker;
        SetOrRemove(startInfo, "Verify_AssertOnly", assertOnly);
        SetOrRemove(startInfo, "Verify_FailFast", failFast);

        using var process = Process.Start(startInfo)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();

        // Bounded, so a probe that hangs fails this test rather than stalling the serial suite
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new($"Subprocess probe '{mode}' did not exit within two minutes.");
        }

        var output = await outputTask;
        var error = await errorTask;

        Assert.True(
            process.ExitCode == 0,
            $"Subprocess probe '{mode}' failed with exit code {process.ExitCode}.\nSTDOUT:\n{output}\nSTDERR:\n{error}");
        Assert.True(
            File.Exists(marker),
            $"Subprocess probe '{mode}' exited without running the probe.\nSTDOUT:\n{output}\nSTDERR:\n{error}");
    }

    /// <summary>
    /// The probe runs on the host running this process, so on the same runtime, rather than on
    /// whatever dotnet is first on the PATH. Under dotnet test that host is the test application's
    /// own executable; under other runners it is the dotnet host, which is handed the assembly.
    /// </summary>
    static ProcessStartInfo BuildStartInfo()
    {
        var assemblyPath = typeof(EnvironmentVariableModeTests).Assembly.Location;
        var processPath = Environment.ProcessPath!;
        var processName = Path.GetFileNameWithoutExtension(processPath);
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        if (processName.Equals(Path.GetFileNameWithoutExtension(assemblyPath), StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = processPath;
            return startInfo;
        }

        startInfo.FileName = processName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? processPath : "dotnet";
        startInfo.ArgumentList.Add(assemblyPath);
        return startInfo;
    }

    static void SetOrRemove(ProcessStartInfo startInfo, string name, string? value)
    {
        if (value is null)
        {
            startInfo.Environment.Remove(name);
        }
        else
        {
            startInfo.Environment[name] = value;
        }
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
                // Reaching here at all says reading the values did not throw from the type
                // initializer, which would have failed every access to VerifierSettings
                Assert.False(VerifierSettings.AssertOnlyEnabled);
                Assert.False(VerifierSettings.FailFastEnabled);
                using (var temp = new TempDirectory())
                {
                    var settings = new VerifySettings();
                    settings.UseDirectory(temp);
                    var exception = await Assert.ThrowsAnyAsync<Exception>(() => Verify("actual", settings));
                    Assert.Contains("Verify_AssertOnly", exception.Message);
                    Assert.Empty(Directory.GetFiles(temp.Path));
                }

                break;

            default:
                throw new($"Unknown probe mode: {mode}");
        }

        if (Environment.GetEnvironmentVariable("Verify_TestSubprocessMarker") is { Length: > 0 } marker)
        {
            await File.WriteAllTextAsync(marker, "passed");
        }
    }
}
