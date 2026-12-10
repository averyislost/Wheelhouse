namespace Wheelhouse.SelfTest;

/// <summary>
/// Gives a test run its own temp folder. The iPod writer lock lives in %TEMP% and is keyed by the iPod, and every test
/// uses the same made-up GUID, so two runs at the same time would otherwise lock each other out ("Already syncing this
/// iPod…"). Only this process's TMP/TEMP change; the real lock works as before. The folder is removed on exit.
/// </summary>
internal static class TestTemp
{
    public static void Isolate()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-testrun-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        Environment.SetEnvironmentVariable("TMP", folder);
        Environment.SetEnvironmentVariable("TEMP", folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a file still in use; the OS cleans %TEMP% */ }
        };
    }
}
