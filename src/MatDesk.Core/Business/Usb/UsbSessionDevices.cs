using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business.Usb;

/// <summary>
/// Which USB rules apply to a session (the devices a computer remembers, <c>DeskConnectionSettings.Usb</c>: offered at once when marked "automatisch anbieten"). The saved computers and
/// their profiles (step 14 A) fill it; until then - and for a computer without rules - there are none.
/// </summary>
public interface IDeskUsbRules
{
    IReadOnlyList<DeskUsbRule> For(DeskTarget target);
}

public static class DeskUsbRules
{
    private sealed class None : IDeskUsbRules
    {
        public IReadOnlyList<DeskUsbRule> For(DeskTarget target) => [];
    }

    // The rules of the saved computer (its own settings over its profiles, step 14 A) on a server that keeps the list; none elsewhere.
    private sealed class SavedComputers : IDeskUsbRules
    {
        public IReadOnlyList<DeskUsbRule> For(DeskTarget target) => DeskComputerBooks.EffectiveFor(target.ServerId, target.DeskId)?.Usb ?? [];
    }

    /// <summary>The source of the rules: the saved computers (step 14 A); tests may set another.</summary>
    public static IDeskUsbRules Provider { get; set; } = new SavedComputers();

    /// <summary>Tests: back to no rules.</summary>
    internal static void ResetForTests() => Provider = new None();

    public static IReadOnlyList<DeskUsbRule> For(DeskTarget target)
    {
        try
        {
            return Provider.For(target);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Warning("USB rules: " + exception.Message);
            return [];
        }
    }
}

/// <summary>
/// The viewer's USB devices of one session as the person picks them (step 14 B): a device usbipd does not share yet is bound first (<c>usbipd bind</c>, administrator rights - once per
/// device, ever: usbipd keeps the binding over restarts, the device stays usable on this PC until somebody attaches it, and usbipd is reached from this PC only - see
/// <see cref="UsbipdFirewall"/>; the same elevated step disables the MSI's firewall rule when it is still enabled), then offered to the PC (<see cref="DeskScreen.OfferUsbAsync"/>). Nothing is
/// unbound at the session's end ("Freigabe aufheben" in Einstellungen › USB does that). Devices a rule of the computer marks "Auto" are offered without a click once the session may
/// (<see cref="AutoOfferAsync"/>).
/// </summary>
public sealed class UsbSessionDevices
{
    private readonly DeskScreen _screen;
    private readonly DeskTarget _target;
    private readonly object _gate = new();
    private bool _autoDone;

    public UsbSessionDevices(DeskScreen screen, DeskTarget target)
    {
        _screen = screen;
        _target = target;
    }

    /// <summary>Binds the device when usbipd does not share it yet, then offers it. <see cref="BusinessException"/> when it cannot be (rights declined, the session may not, …).</summary>
    public async Task<DeskUsbOffered> AttachAsync(UsbDeviceInfo device, CancellationToken cancellationToken = default)
    {
        if (device.BlockedReason is { } blocked)
        {
            throw new BusinessException(blocked);
        }

        var availability = _screen.UsbAvailability;
        if (!availability.Available)
        {
            throw new BusinessException(availability.Why ?? UsbWords.HostHasNoUsb);
        }

        if (device.State == UsbShareState.NotShared)
        {
            if (!await UsbipdWin.BindAsync(device.BusId, cancellationToken))
            {
                throw new BusinessException(UsbWords.BindDeclined);
            }
        }

        return await _screen.OfferUsbAsync(device);
    }

    /// <summary>
    /// Offers, once per session, every device of this PC that a rule of the computer marks "Auto" (and that the PC would not refuse anyway). Nothing when there are no such rules or the session
    /// may not offer. Returns what was offered; what failed is logged (the person sees the device in the list and can try by hand).
    /// </summary>
    /// <remarks>The PC takes one question at a time: each next device is offered only when the PC answered about the one before (never retried after a no).</remarks>
    public async Task<IReadOnlyList<DeskUsbOffered>> AutoOfferAsync(IReadOnlyList<UsbDeviceInfo>? devices = null, CancellationToken cancellationToken = default)
    {
        var rules = DeskUsbRules.For(_target).Where(rule => rule.Auto).ToList();
        lock (_gate)
        {
            if (_autoDone || rules.Count == 0 || !_screen.UsbAvailability.Available || !UsbipdWin.IsInstalled)
            {
                return [];
            }

            _autoDone = true;
        }

        devices ??= await UsbipdWin.ListAsync(cancellationToken: cancellationToken);
        var offered = new List<DeskUsbOffered>();
        foreach (var device in devices.Where(device => !device.IsBlocked && device.State != UsbShareState.Attached && rules.Any(device.Matches)))
        {
            try
            {
                await WhileQuestionOpenAsync(cancellationToken);
                if (!_screen.UsbAvailability.Available)
                {
                    break;
                }

                offered.Add(await AttachAsync(device, cancellationToken));
            }
            catch (BusinessException exception)
            {
                Log.Info($"USB auto offer of {device.VidPid}: {exception.Message}");
            }
        }

        return offered;
    }

    /// <summary>How long an automatic offer waits for the PC's answer about the one before (the PC gives its person two minutes, plus the driver).</summary>
    internal static TimeSpan AnswerWait { get; set; } = TimeSpan.FromMinutes(4);

    private async Task WhileQuestionOpenAsync(CancellationToken cancellationToken)
    {
        var until = DateTime.UtcNow + AnswerWait;
        while (_screen.UsbQuestionOpen && DateTime.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }
}
