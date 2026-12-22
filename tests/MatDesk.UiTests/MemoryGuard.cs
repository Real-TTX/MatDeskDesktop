using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MatDesk.UiTests;

/// <summary>
/// Stops the test host when it holds more memory than a test run of this project ever should: one host running all UI tests on a developer PC grew to
/// over 20 GB within minutes and then hung there for hours, filling the RAM of the whole PC (20.12.2026). The limit counts the private bytes of the
/// process (managed heap and native memory of Skia alike); <c>MATDESK_TEST_MEMORY_LIMIT_GB</c> sets it (default 8, <c>0</c> switches the guard off).
/// Run the UI tests in chunks of their own host instead of all in one (<c>scripts/test-ui-in-chunks.sh</c>, CLAUDE.md).
/// </summary>
internal static class MemoryGuard
{
    private const double DefaultLimitGb = 8;

    [ModuleInitializer]
    internal static void Start()
    {
        var limitGb = DefaultLimitGb;
        if (Environment.GetEnvironmentVariable("MATDESK_TEST_MEMORY_LIMIT_GB") is { Length: > 0 } text
            && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            limitGb = parsed;
        }

        if (limitGb <= 0)
        {
            return;
        }

        var limit = (long)(limitGb * 1024 * 1024 * 1024);
        var thread = new Thread(() => Watch(limit, limitGb)) { IsBackground = true, Name = "MemoryGuard", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    private static void Watch(long limit, double limitGb)
    {
        using var self = Process.GetCurrentProcess();
        while (true)
        {
            Thread.Sleep(2000);
            self.Refresh();
            var used = self.PrivateMemorySize64;
            if (used > limit)
            {
                var message = $"MemoryGuard: the test host holds {(used / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB, more than the limit of {limitGb.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} GB "
                    + "(MATDESK_TEST_MEMORY_LIMIT_GB) - stopped so that it does not fill the RAM of the computer. Run the UI tests in chunks: "
                    + "scripts/test-ui-in-chunks.sh tests/MatDesk.UiTests 12 TestResults";
                Console.Error.WriteLine(message);
                Environment.FailFast(message);
            }
        }
    }
}
