using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Look;

namespace MatDesk.Pages;

/// <summary>
/// "Gültige Einladungen" under the tiles of the start page: the QuickDesk invitations of the signed-in user on the chosen server that still count (feature "invites"), newest first, one line each -
/// code, note, until when -, with "Anzeigen" (the card with the links again) and "Löschen" (after a question: the code and its links stop working; a PC that already waits with it stays).
/// Hidden without a sign-in, on a server without the feature and while there is none.
/// </summary>
public sealed class InvitesPanel : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private CancellationTokenSource? _loading;
    private DeskServerAccount? _account;
    private IReadOnlyList<InviteResponse> _invites = [];

    public InvitesPanel()
    {
        IsVisible = false;
        _count.Themed("MatText.Muted");
        var title = new TextBlock { Text = T("Gültige Einladungen", "Valid invitations"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 6), Children = { title, _count } };
        var card = DeskLook.Card(new StackPanel { Children = { head, _rows } }, new Thickness(18, 12, 14, 12));
        card.Margin = new Thickness(0, 16, 0, 0);
        Content = card;
    }

    /// <summary>The card of an invitation is asked for ("Anzeigen").</summary>
    public event Action<DeskServerAccount, InviteResponse>? ShowRequested;

    /// <summary>An invitation was deleted (its code): the page puts its card away when it shows it.</summary>
    public event Action<string>? Deleted;

    /// <summary>Something to say on the page (a deletion, a problem).</summary>
    public event Action<string, InfoSeverity>? Told;

    /// <summary>The invitations shown now (tests).</summary>
    public IReadOnlyList<InviteResponse> Invites => _invites;

    /// <summary>The lines of the list (tests).</summary>
    public StackPanel Rows => _rows;

    /// <summary>Asks the server for the invitations of the account (null or not signed in: hidden). A problem keeps what was shown; the waiting list says why the server is not reached.</summary>
    public async Task LoadAsync(DeskServerAccount? account)
    {
        _loading?.Cancel();
        if (account is not { IsSignedIn: true })
        {
            Show(account, []);
            return;
        }

        var loading = _loading = new CancellationTokenSource();
        try
        {
            var invites = await DeskClient.InvitesAsync(account.Id, loading.Token);
            if (!loading.IsCancellationRequested)
            {
                Show(account, invites);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessException)
        {
            if (!loading.IsCancellationRequested && _account?.Id != account.Id)
            {
                Show(account, []);
            }
        }
    }

    private void Show(DeskServerAccount? account, IReadOnlyList<InviteResponse> invites)
    {
        _account = account;
        _invites = invites;
        _rows.Children.Clear();
        IsVisible = account is not null && invites.Count > 0;
        _count.Text = invites.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        if (account is null)
        {
            return;
        }

        foreach (var invite in invites)
        {
            _rows.Children.Add(RowOf(account, invite));
        }
    }

    private Control RowOf(DeskServerAccount account, InviteResponse invite)
    {
        var code = new SelectableTextBlock { Text = invite.Code, FontWeight = FontWeight.SemiBold, LetterSpacing = 2, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace") }
            .Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        AutomationProperties.SetName(code, T("Code der Einladung", "Invitation code"));
        var note = new TextBlock { Text = invite.Note is { Length: > 0 } text ? text : T("Ohne Notiz", "No note"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        if (invite.Note is not { Length: > 0 })
        {
            note.Themed("MatText.Muted");
        }

        ToolTip.SetTip(note, invite.Note);
        var until = Ui.Colored(F("gültig bis {0}", "valid until {0}", Formats.When(invite.Expires)), "Mat.TextMuted", 12.5);
        until.VerticalAlignment = VerticalAlignment.Center;
        until.Margin = new Thickness(12, 0, 0, 0);
        var label = invite.Note is { Length: > 0 } named ? $"{invite.Code} ({named})" : invite.Code;
        var show = Menus.IconButton("link", F("Links der Einladung {0} anzeigen", "Show the links of invitation {0}", label), T("Links anzeigen", "Show links"));
        show.Click += (_, _) => ShowRequested?.Invoke(account, invite);
        var delete = Menus.IconButton("trash", F("Einladung {0} löschen", "Delete invitation {0}", label), T("Löschen", "Delete"));
        delete.Click += async (_, _) => await DeleteAsync(account, invite, delete);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), MinHeight = 34 };
        row.Children.Add(Ui.Cell(code, 0, 0));
        row.Children.Add(Ui.Cell(note, 0, 1));
        row.Children.Add(Ui.Cell(until, 0, 2));
        row.Children.Add(Ui.Cell(new Border { Margin = new Thickness(10, 0, 0, 0), Child = show }, 0, 3));
        row.Children.Add(Ui.Cell(new Border { Margin = new Thickness(2, 0, 0, 0), Child = delete }, 0, 4));
        return row;
    }

    /// <summary>"Löschen": asks first, then has the server take the invitation back and draws the list again.</summary>
    internal async Task DeleteAsync(DeskServerAccount account, InviteResponse invite, Button? button = null)
    {
        var named = invite.Note is { Length: > 0 } note ? F("„{0}“ ({1})", "“{0}” ({1})", note, invite.Code) : invite.Code;
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Einladung löschen?", "Delete invitation?"),
                F("Die Einladung {0} gilt danach nicht mehr: Ihr Code und ihre QuickDesk-Links funktionieren nicht mehr. Ein PC, der damit schon wartet, bleibt in der Liste.", "Invitation {0} stops counting: its code and its QuickDesk links no longer work. A PC that already waits with it stays in the list.", named),
                T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        if (button is not null)
        {
            button.IsEnabled = false;
        }

        try
        {
            var deleted = await DeskClient.DeleteInviteAsync(account.Id, invite.Code);
            Told?.Invoke(deleted ? F("Die Einladung {0} ist gelöscht.", "Invitation {0} is deleted.", invite.Code) : F("Die Einladung {0} gilt schon nicht mehr.", "Invitation {0} no longer counts anyway.", invite.Code), deleted ? InfoSeverity.Success : InfoSeverity.Info);
            Deleted?.Invoke(invite.Code);
        }
        catch (BusinessException exception)
        {
            Told?.Invoke(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            if (button is not null)
            {
                button.IsEnabled = true;
            }
        }

        await LoadAsync(account);
    }
}
