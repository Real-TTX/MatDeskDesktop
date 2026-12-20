using Matgate.Agent.Desk;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Share;

/// <summary>What the support did with the clipboard, the sound or files, in words for the person at the screen (nothing of it happens unnoticed). Shared by QuickDesk and "Diesen PC freigeben".</summary>
public static class ShareNotices
{
    /// <summary>One line, German or English. <paramref name="viewer"/> is who is watching (null: "Ihr Support").</summary>
    public static string Describe(DeskNotice notice, string? viewer = null)
    {
        var who = string.IsNullOrWhiteSpace(viewer) ? T("Ihr Support", "Your support") : viewer;
        var what = notice.Detail == "image" ? T("ein Bild", "an image") : T("Text", "text");
        return notice.Kind switch
        {
            DeskNoticeKind.ClipboardFromViewer => F("{0} hat {1} in Ihre Zwischenablage gelegt.", "{0} put {1} on your clipboard.", who, what),
            DeskNoticeKind.ClipboardToViewer => F("{0} aus Ihrer Zwischenablage ging an {1}.", "{0} from your clipboard went to {1}.", notice.Detail == "image" ? T("Ein Bild", "An image") : T("Text", "Text"), who),
            DeskNoticeKind.FileIncoming => notice.Count == 1
                ? F("{0} sendet die Datei „{1}“ ({2}) in Ihren Ordner Downloads.", "{0} is sending the file “{1}” ({2}) to your Downloads folder.", who, notice.Detail, Size(notice.Size))
                : F("{0} sendet {1} Dateien ({2}) in Ihren Ordner Downloads.", "{0} is sending {1} files ({2}) to your Downloads folder.", who, notice.Count, Size(notice.Size)),
            DeskNoticeKind.FileReceived => F("Datei gespeichert: „{0}“ im Ordner Downloads.", "File saved: “{0}” in the Downloads folder.", notice.Detail),
            DeskNoticeKind.FileRefused => notice.Detail switch
            {
                DeskFileRefusals.Off => T("Eine Datei von Ihrem Support wurde abgewiesen – Sie haben Dateien ausgeschaltet.", "A file from your support was refused – you have switched files off."),
                DeskFileRefusals.TooLarge => T("Eine Datei war zu groß und wurde abgewiesen.", "A file was too large and was refused."),
                DeskFileRefusals.TooMany => T("Es waren zu viele Dateien auf einmal – nichts wurde gespeichert.", "There were too many files at once – nothing was saved."),
                _ => T("Eine Datei konnte nicht gespeichert werden – nichts wurde behalten.", "A file could not be saved – nothing was kept."),
            },
            DeskNoticeKind.SoundStarted => F("{0} hört den Ton Ihres Computers mit.", "{0} is listening to your computer’s sound.", who),
            DeskNoticeKind.SoundStopped => F("{0} hört den Ton nicht mehr mit.", "{0} is no longer listening to the sound.", who),
            _ => UsbHostWords.Notice(notice, who) ?? "",
        };
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} KB",
        _ => F("{0} Byte", "{0} bytes", bytes),
    };
}
