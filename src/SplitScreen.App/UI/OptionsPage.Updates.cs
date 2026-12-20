using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.UI;

/// <summary>Carte « Mises à jour » : chercher une nouvelle version, puis l'installer.</summary>
internal sealed partial class OptionsPage
{
    private readonly ToggleSwitch _checkUpdates;
    private readonly Label _updateText = Hint("");
    private readonly InfoBar _updateMsg = Message();
    private readonly FluentButton _look, _install, _cancel, _releasePage;
    private CancellationTokenSource? _download;
    private bool _updateFailed; // le lien vers GitHub reste proposé

    private CardPanel UpdateCard()
    {
        var card = Card(L.T("Mises à jour"));
        Add(card, _updateText);
        Add(card, Row(_install, _cancel, _look, _releasePage));
        Add(card, _updateMsg);
        Add(card, new SettingRow(L.T("Vérifier au démarrage"), L.T("Une fois par jour, SplitScreen demande à GitHub s'il existe une version plus récente."), _checkUpdates));
        ShowUpdate();
        return card;
    }

    /// <summary>Sans effet pendant un téléchargement : les boutons gardent son état.</summary>
    private void ShowUpdate()
    {
        if (_download is not null) return;
        var version = Updater.Waiting(Ctx.Config);
        _updateText.Text = version is null
            ? L.T("SplitScreen ne se connecte à Internet que pour chercher ou télécharger une nouvelle version, sur GitHub, quand vous le demandez ici.")
            : L.F("SplitScreen {0} est disponible.", version);
        _install.Visible = version is not null;
        _releasePage.Visible = version is not null || _updateFailed;
        _look.Visible = true;
        _cancel.Visible = false;
    }

    private async void LookForUpdate()
    {
        _look.Enabled = _updateFailed = false;
        _updateMsg.Text = "";
        try
        {
            var newer = await Updates.NewerAsync(Updater.Current);
            if (IsDisposed) return;
            Cmd.SetUpdateFound(newer);
            ShowUpdate();
            if (newer is null) ShowMessage(_updateMsg, L.T("Vous avez la dernière version."), false);
            _updateText.AccessibilityNotifyClientsPublic();
        }
        catch (UpdateException e) { if (!IsDisposed) UpdateFailed(e); }
        _look.Enabled = true;
    }

    private async void InstallUpdate()
    {
        if (Updater.Waiting(Ctx.Config) is not { } version) return;
        _updateMsg.Text = "";
        if (!Updater.CanReplace())
        {
            _updateMsg.Show(L.T("SplitScreen ne peut pas se remplacer dans ce dossier. Installez cette version à la main, depuis GitHub."), InfoBar.Kind.Warning);
            OpenReleasePage();
            return;
        }
        using var cancel = _download = new CancellationTokenSource();
        _cancel.Visible = true;
        _cancel.Focus(); // le bouton qui a le focus va disparaître
        _install.Visible = _look.Visible = _releasePage.Visible = false;
        _updateText.Text = L.F("Téléchargement de SplitScreen {0}…", version);
        _updateText.AccessibilityNotifyClientsPublic();
        bool ready = false;
        try
        {
            await Updater.PrepareAsync(version, Program.Relaunch, p => _updateText.Text = L.F("Téléchargement de SplitScreen {0} : {1} %", version, p), () =>
            {
                _cancel.Visible = false;
                _updateText.Text = L.T("SplitScreen va se fermer, puis se rouvrir à jour.");
                _updateText.AccessibilityNotifyClientsPublic();
            }, cancel.Token);
            ready = true;
        }
        catch (OperationCanceledException) { }
        catch (UpdateException e) { if (!IsDisposed) UpdateFailed(e); }
        _download = null;
        if (ready) Cmd.Exit();
        else if (!IsDisposed) { ShowUpdate(); _install.Focus(); }
    }

    private void UpdateFailed(UpdateException e)
    {
        Log.Error("Mise à jour", e);
        ShowMessage(_updateMsg, e.Message, true);
        _updateMsg.AccessibilityNotifyClientsPublic();
        _releasePage.Visible = _updateFailed = true;
    }

    private void OpenReleasePage()
    {
        var page = Updates.PageOf(Updater.Waiting(Ctx.Config));
        OpenLink(page, page);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _download?.Cancel(); // la nouvelle version lancée, il n'y a plus rien à annuler
        base.Dispose(disposing);
    }
}
