// xunit truncates theory arguments longer than 50 characters with three middle dots (U+00B7). On net48 the
// Testing Platform writes that raw into its JSON-RPC messages, and Rider before 2026.3.1 counts
// Content-Length in characters, so discovery hangs (RSRP-504962). printMaxStringLength in
// xunit.runner.json or on the command line never reaches discovery in xunit 4.0.x, so set the
// environment variable xunit reads directly, before any test name is formatted.
public static class XunitPrintMaxStringLength
{
    [ModuleInitializer]
    public static void Init() =>
        Environment.SetEnvironmentVariable("XUNIT_PRINT_MAX_STRING_LENGTH", "0");
}
