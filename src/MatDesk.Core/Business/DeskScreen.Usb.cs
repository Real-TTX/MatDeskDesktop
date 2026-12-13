using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business.Usb;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>Whether this session may offer USB devices now, and why not (<see cref="Why"/>, a sentence) - for the session's "USB" button.</summary>
public sealed record DeskUsbAvailability(bool Available, string? Why)
{
    public static readonly DeskUsbAvailability Yes = new(true, null);
}

// Step 14 B: the viewer's USB devices at the steered PC (Windows <-> Windows). The rule for viewers (docs/thixdesk-plan.md, "Kern Host"): offer when the server LISTS "usb" and the
// host did not say DeskSessionFeatures { usb: false } - a host before step 14 says nothing about usb and answers an offer with "blocked"; then nothing more is offered for the session.
public sealed partial class DeskScreen
{
    private DeskUsbViewer? _usb;
    private bool? _hostUsb;
    private string? _hostUsbReason;

    /// <summary>Tests: how the session reaches usbipd (a fake usbipd).</summary>
    internal static Func<CancellationToken, Task<Stream>>? UsbConnectForTests { get; set; }

    /// <summary>Tests: offering is allowed on any system (the bridge itself runs everywhere).</summary>
    internal static bool UsbOnAnySystemForTests { get; set; }

    /// <summary>The session's USB devices (created when first asked).</summary>
    public DeskUsbViewer Usb
    {
        get
        {
            if (_usb is { } usb)
            {
                return usb;
            }

            var made = new DeskUsbViewer(() => _session, SendAsync, UsbConnectForTests);
            made.Changed += () => _callbacks.UsbChanged?.Invoke();
            made.Message += text => _callbacks.UsbMessage?.Invoke(text);
            return Interlocked.CompareExchange(ref _usb, made, null) ?? made;
        }
    }

    /// <summary>The host's word on USB (<c>screen.desk.features</c>): true/false, or null when it never said (a host before step 14).</summary>
    public bool? HostUsb => _hostUsb;

    /// <summary>Why the host said no (<see cref="DeskUsbReasons"/>), or <c>installable</c> (yes, after its driver is installed).</summary>
    public string? HostUsbReason => _hostUsbReason;

    /// <summary>Whether the "USB" button may offer devices now, and why not.</summary>
    public DeskUsbAvailability UsbAvailability
    {
        get
        {
            if (!OperatingSystem.IsWindows() && !UsbOnAnySystemForTests)
            {
                return new(false, UsbWords.OnlyWindows);
            }

            if (_target.Anonymous)
            {
                return new(false, UsbWords.BlockedText(DeskUsbReasons.Anonymous));
            }

            if (!ServerLists(DeskApi.FeatureUsb))
            {
                return new(false, UsbWords.ServerHasNoUsb);
            }

            if (_hostUsb == false)
            {
                return new(false, UsbWords.BlockedText(_hostUsbReason) ?? UsbWords.HostHasNoUsb);
            }

            if (IsViewOnly)
            {
                return new(false, UsbWords.BlockedText(DeskUsbReasons.ViewOnly));
            }

            if (Phase != DeskPhase.Open)
            {
                return new(false, null);
            }

            return _usb?.SessionRefusal is { } refused ? new(false, UsbWords.BlockedText(refused) ?? UsbWords.HostHasNoUsb) : DeskUsbAvailability.Yes;
        }
    }

    /// <summary>The PC asks about one of this session's USB devices: it holds mouse and keys back meanwhile ("Eingaben pausiert, bis der Kunde antwortet."), so nothing is sent.</summary>
    public bool UsbQuestionOpen => _usb?.QuestionOpen == true;

    /// <summary>Offers a device (bound at usbipd before) to the PC. <see cref="BusinessException"/> when this session may not.</summary>
    public Task<DeskUsbOffered> OfferUsbAsync(UsbDeviceInfo device)
    {
        var availability = UsbAvailability;
        if (!availability.Available)
        {
            throw new BusinessException(availability.Why ?? UsbWords.HostHasNoUsb);
        }

        return Usb.OfferAsync(device);
    }

    /// <summary>"Trennen" for one device.</summary>
    public Task DetachUsbAsync(string id) => _usb?.DetachAsync(id) ?? Task.CompletedTask;

    // screen.desk.features: what the host says of USB (read from the JSON: an older host has no "usb" there, which is not a "no").
    private void ApplyUsbFeature(JsonObject data)
    {
        var before = (_hostUsb, _hostUsbReason);
        _hostUsb = data["usb"] is JsonValue value && value.TryGetValue<bool>(out var usb) ? usb : null;
        _hostUsbReason = Text(data, "usbReason") is { Length: > 0 } reason ? reason : null;
        if (_hostUsb == true)
        {
            _usb?.HostAllows();
        }

        if (before != (_hostUsb, _hostUsbReason))
        {
            _callbacks.UsbChanged?.Invoke();
        }
    }

    private void HandleUsb(string op, JsonObject data, ReadOnlyMemory<byte> payload) => _usb?.Handle(op, data, payload);

    // The session is over: every device ends here (the host detaches them on its own).
    private void EndUsb()
    {
        _usb?.EndAll();
        _callbacks.UsbChanged?.Invoke();
    }
}
