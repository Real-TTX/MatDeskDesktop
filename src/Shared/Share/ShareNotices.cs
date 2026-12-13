using Matgate.Agent.Desk;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Share;

/// <summary>What the support did with the clipboard, the sound or files, in words for the person at the screen (nothing of it happens unnoticed). Shared by QuickDesk and "Diesen PC freigeben".</summary>
public static class ShareNotices
{
    /// <summary>One line, German. <paramref name="viewer"/> is who is watching (null: "Ihr Support").</summary>
    public static string Describe(DeskNotice notice, string? viewer = null)
    {
        var who = string.IsNullOrWhiteSpace(viewer) ? "Ihr Support" : viewer;
        var what = notice.Detail == "image" ? "ein Bild" : "Text";
        return notice.Kind switch
        {
            DeskNoticeKind.ClipboardFromViewer => $"{who} hat {what} in Ihre Zwischenablage gelegt.",
            DeskNoticeKind.ClipboardToViewer => $"{(notice.Detail == "image" ? "Ein Bild" : "Text")} aus Ihrer Zwischenablage ging an {who}.",
            DeskNoticeKind.FileIncoming => notice.Count == 1
                ? $"{who} sendet die Datei „{notice.Detail}“ ({Size(notice.Size)}) in Ihren Ordner Downloads."
                : $"{who} sendet {notice.Count} Dateien ({Size(notice.Size)}) in Ihren Ordner Downloads.",
            DeskNoticeKind.FileReceived => $"Datei gespeichert: „{notice.Detail}“ im Ordner Downloads.",
            DeskNoticeKind.FileRefused => notice.Detail switch
            {
                DeskFileRefusals.Off => "Eine Datei von Ihrem Support wurde abgewiesen – Sie haben Dateien ausgeschaltet.",
                DeskFileRefusals.TooLarge => "Eine Datei war zu groß und wurde abgewiesen.",
                DeskFileRefusals.TooMany => "Es waren zu viele Dateien auf einmal – nichts wurde gespeichert.",
                _ => "Eine Datei konnte nicht gespeichert werden – nichts wurde behalten.",
            },
            DeskNoticeKind.SoundStarted => $"{who} hört den Ton Ihres Computers mit.",
            DeskNoticeKind.SoundStopped => $"{who} hört den Ton nicht mehr mit.",
            _ => UsbHostWords.Notice(notice, who) ?? "",
        };
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} KB",
        _ => $"{bytes} Byte",
    };
}
