using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MatDesk.Core.Platform;

/// <summary>
/// What macOS allows this program: to show the screen and to use mouse and keys. <paramref name="NeedsRestart"/>: the screen is allowed, but this process was started before that - macOS tells a running program
/// what it was allowed when it started.
/// </summary>
public sealed record MacAccessState(bool Screen, bool Input, bool NeedsRestart = false)
{
    public bool IsComplete => this is { Screen: true, Input: true, NeedsRestart: false };
}

/// <summary>
/// The two permissions a Mac's screen needs ("Bildschirm- &amp; Systemaudioaufnahme", "Bedienungshilfen"). A person gives them in System Settings, no program can. While this computer is shared
/// (<see cref="Watch"/>) the state is asked every few seconds by a process of its own - macOS answers for the program responsible for it, which is this app. Other systems: <see cref="State"/> stays null.
/// </summary>
public static partial class MacAccess
{
    /// <summary>The argument of the process that is asked: it prints the state and ends (first of all in Main, before any window).</summary>
    public const string Argument = "--mac-access";

    private static readonly TimeSpan WhileMissing = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WhileComplete = TimeSpan.FromMinutes(2);
    private static readonly object Gate = new();
    private static CancellationTokenSource? _watching;

    /// <summary>What is known; null = nothing (not a Mac, not shared, not answered yet).</summary>
    public static MacAccessState? State { get; private set; }

    /// <summary>Another state (any thread).</summary>
    public static event Action? Changed;

    /// <summary>Starts or stops looking: on while this computer is shared by this very program.</summary>
    public static void Watch(bool wanted)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        lock (Gate)
        {
            if (wanted == _watching is not null)
            {
                return;
            }

            if (wanted)
            {
                _watching = new CancellationTokenSource();
                _ = LookAsync(_watching.Token);
                return;
            }

            _watching!.Cancel();
            _watching = null;
        }

        Set(null);
    }

    /// <summary>Tests and pictures: the state as if macOS had said it.</summary>
    public static void Set(MacAccessState? state)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        Changed?.Invoke();
    }

    /// <summary>What the asked process prints.</summary>
    public static string Print(MacAccessState state) => $"screen {(state.Screen ? "yes" : "no")}, input {(state.Input ? "yes" : "no")}";

    /// <summary>The other way round; null for anything else.</summary>
    public static MacAccessState? Parse(string said) => said.Trim() switch
    {
        "screen yes, input yes" => new(true, true),
        "screen yes, input no" => new(true, false),
        "screen no, input yes" => new(false, true),
        "screen no, input no" => new(false, false),
        _ => null,
    };

    /// <summary>Main of the asked process.</summary>
    public static int Answer()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return 1;
        }

        Console.WriteLine(Print(new MacAccessState(CGPreflightScreenCaptureAccess() != 0, AXIsProcessTrusted() != 0)));
        return 0;
    }

    /// <summary>Asks macOS for the screen or for mouse and keys, which also puts the program into the list there, and opens that list in System Settings.</summary>
    public static void Request(bool screen)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        if (screen)
        {
            _ = CGRequestScreenCaptureAccess();
        }
        else
        {
            AskForInput();
        }

        Open("x-apple.systempreferences:com.apple.preference.security?" + (screen ? "Privacy_ScreenCapture" : "Privacy_Accessibility"));
    }

    /// <summary>The app as Finder shows it, to drag it into a list; null when it runs from a place that only macOS knows (a download it moved aside) or not from a bundle.</summary>
    public static string? Bundle(string? program)
    {
        var end = program?.IndexOf(".app/Contents/", StringComparison.Ordinal) ?? -1;
        return end < 0 || program!.Contains("/AppTranslocation/", StringComparison.Ordinal) ? null : program[..(end + 4)];
    }

    /// <summary>Shows the app in Finder.</summary>
    public static void Reveal(string bundle) => Open("-R", bundle);

    private static async Task LookAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var state = await FreshAsync(stop).ConfigureAwait(false);
                lock (Gate)
                {
                    stop.ThrowIfCancellationRequested();
                }

                if (state is not null)
                {
                    Set(state);
                }

                await Task.Delay(State is { IsComplete: true } ? WhileComplete : WhileMissing, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Not shared any more.
        }
    }

    private static async Task<MacAccessState?> FreshAsync(CancellationToken stop)
    {
        if (!OperatingSystem.IsMacOS() || Environment.ProcessPath is not { } program)
        {
            return null;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, [Argument]) { UseShellExecute = false, RedirectStandardOutput = true });
            if (process is null)
            {
                return null;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var state = Parse(await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false));
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                return state is { Screen: true } ? state with { NeedsRestart = CGPreflightScreenCaptureAccess() == 0 } : state;
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                stop.ThrowIfCancellationRequested();
                return null;
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // The moment an update replaces the program.
            return null;
        }
    }

    private static void Open(params string[] what)
    {
        try
        {
            Process.Start(new ProcessStartInfo("/usr/bin/open", what) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Nothing opened: the card says where it is.
        }
    }

    // macOS' own question, once; afterwards only the list.
    [SupportedOSPlatform("macos")]
    private static void AskForInput()
    {
        var foundation = NativeLibrary.Load(CoreFoundation);
        var key = CFStringCreateWithCString(0, "AXTrustedCheckOptionPrompt", Utf8);
        var value = Marshal.ReadIntPtr(NativeLibrary.GetExport(foundation, "kCFBooleanTrue"));
        var options = CFDictionaryCreate(0, [key], [value], 1, NativeLibrary.GetExport(foundation, "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(foundation, "kCFTypeDictionaryValueCallBacks"));
        _ = AXIsProcessTrustedWithOptions(options);
        CFRelease(options);
        CFRelease(key);
    }

    private const uint Utf8 = 0x08000100;
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    [LibraryImport(CoreGraphics)]
    private static partial byte CGPreflightScreenCaptureAccess();

    [LibraryImport(CoreGraphics)]
    private static partial byte CGRequestScreenCaptureAccess();

    [LibraryImport(ApplicationServices)]
    private static partial byte AXIsProcessTrusted();

    [LibraryImport(ApplicationServices)]
    private static partial byte AXIsProcessTrustedWithOptions(nint options);

    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);

    [LibraryImport(CoreFoundation)]
    private static partial nint CFDictionaryCreate(nint allocator, nint[] keys, nint[] values, nint count, nint keyCallBacks, nint valueCallBacks);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint value);
}
