using MatDesk.Core.Business.Usb;

namespace MatDesk.Tests;

/// <summary>usbipd-win, msiexec and the user account control as the tests have them: what was run, with which arguments; the answers a test gives. Nothing real is ever run.</summary>
internal sealed class FakeUsbipdRunner : IUsbipdRunner
{
    public Dictionary<string, (int Code, string Output)> Answers { get; } = [];

    public List<(string Program, string[] Arguments)> Plain { get; } = [];

    public List<(string Program, string[] Arguments)> Elevated { get; } = [];

    public int? ElevatedCode { get; set; } = 0;

    public Action<string[]>? OnElevated { get; set; }

    /// <summary>The PowerShell script of an elevated call (<c>-EncodedCommand</c>, UTF-16LE base64); null when the call is not one.</summary>
    public static string? Script((string Program, string[] Arguments) call)
    {
        var at = Array.IndexOf(call.Arguments, "-EncodedCommand");
        return call.Program.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase) && at >= 0 && at + 1 < call.Arguments.Length
            ? System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(call.Arguments[at + 1]))
            : null;
    }

    public Task<(int Code, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        Plain.Add((program, [.. arguments]));
        return Task.FromResult(Answers.TryGetValue(arguments[0], out var answer) ? answer : (1, ""));
    }

    public Task<int?> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        Elevated.Add((program, [.. arguments]));
        if (ElevatedCode == 0)
        {
            OnElevated?.Invoke([.. arguments]);
        }

        return Task.FromResult(ElevatedCode);
    }
}
