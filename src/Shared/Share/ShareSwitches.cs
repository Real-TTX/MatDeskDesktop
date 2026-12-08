namespace ThixDesk.Share;

/// <summary>What the person lets the one who watches do besides looking and steering: the clipboard, files into the Downloads folder, the sound. Shared by QuickDesk and "Diesen PC freigeben".</summary>
public sealed record ShareSwitches(bool Clipboard, bool Files, bool Audio)
{
    /// <summary>All three allowed - the start; every use of them is told to the person (nothing happens unnoticed).</summary>
    public static readonly ShareSwitches All = new(true, true, true);
}
