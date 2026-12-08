using Matgate.Agent.Desk;
using ThixDesk.Share;

namespace QuickDesk.Business;

/// <summary>What the support did with the clipboard, the sound or files, in words for the person at the screen (nothing of it happens unnoticed): the words are the share's (<see cref="ShareNotices"/>).</summary>
public static class QuickDeskNotices
{
    /// <summary>One line, German. <paramref name="viewer"/> is who is watching (null: "Ihr Support").</summary>
    public static string Describe(DeskNotice notice, string? viewer = null) => ShareNotices.Describe(notice, viewer);
}
