using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using XivMiniUtil.Services.CharaSelect;

namespace XivMiniUtil.Services.TitleBackground;

public sealed unsafe partial class TitleScreenBackgroundService
{
    private readonly TitleBackgroundLoginWaitBackdropState _loginWaitBackdrop = new();
    private readonly IAddonLifecycle _backdropAddonLifecycle;
    private bool _backdropRegistered;
    private uint _rejectedConfirmationDialogAddonId;

    private void LoadLoginConfirmationPrompts()
    {
        // Game-owned localized login confirmations: normal, world visit, DC visit, appearance edit.
        foreach (var id in new uint[] { 25, 95, 96, 629 })
        {
            var row = _dataManager.GetExcelSheet<Lobby>().GetRowOrDefault(id);
            if (row is { } entry && TitleBackgroundLoginConfirmationPrompt.Create(entry.Text) is { } prompt)
                _loginWaitBackdrop.ConfirmationPrompts.Add(prompt);
        }
    }

    private void RegisterLoginWaitBackdrop()
    {
        _backdropRegistered = true;
        _backdropAddonLifecycle.RegisterListener(AddonEvent.PreDraw, "Filter", OnLoginWaitBackdropDraw);
        _backdropAddonLifecycle.RegisterListener(AddonEvent.PreHide, OnLoginWaitDialogClosed);
        _backdropAddonLifecycle.RegisterListener(AddonEvent.PreClose, OnLoginWaitDialogClosed);
        _backdropAddonLifecycle.RegisterListener(AddonEvent.PreFinalize, OnLoginWaitDialogClosed);
        _charaSelectService.SetLoginWaitDialogObserver(OnLoginWaitDialogOpened);
    }

    private void DisposeLoginWaitBackdrop()
    {
        _rejectedConfirmationDialogAddonId = 0;
        if (!_backdropRegistered)
            return;

        _backdropRegistered = false;
        _charaSelectService.SetLoginWaitDialogObserver(null);
        _backdropAddonLifecycle.UnregisterListener(OnLoginWaitBackdropDraw, OnLoginWaitDialogClosed);
    }

    private bool CanRemoveLoginWaitBackdrop()
        => _scene is { } scene && CanWriteScene(scene);

    private void OnLoginWaitDialogOpened(uint addonId)
    {
        _loginWaitBackdrop.ObserveDialog(CanRemoveLoginWaitBackdrop() ? addonId : 0);
    }

    private void OnLoginWaitDialogClosed(AddonEvent _, AddonArgs args)
    {
        if (!IsPreLogin())
        {
            _loginWaitBackdrop.Reset();
            _rejectedConfirmationDialogAddonId = 0;
            return;
        }
        if (args.Addon.IsNull)
            return;
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon->Id == _rejectedConfirmationDialogAddonId)
            _rejectedConfirmationDialogAddonId = 0;
        if (_loginWaitBackdrop.DialogAddonId != 0)
            _loginWaitBackdrop.ForgetDialog(addon->Id);
    }

    private void OnLoginWaitBackdropDraw(AddonEvent _, AddonArgs args)
    {
        if (!CanRemoveLoginWaitBackdrop())
        {
            _loginWaitBackdrop.Reset();
            _rejectedConfirmationDialogAddonId = 0;
            return;
        }

        var agent = AgentLobby.Instance();
        if (agent == null || agent->IsLoggedIn || agent->DialogAddonId is 0 or > ushort.MaxValue)
        {
            _loginWaitBackdrop.Reset();
            _rejectedConfirmationDialogAddonId = 0;
            return;
        }

        var stage = AtkStage.Instance();
        if (stage == null || stage->RaptureAtkUnitManager == null || args.Addon.IsNull)
            return;
        var manager = stage->RaptureAtkUnitManager;
        var filter = (AddonFilter*)args.Addon.Address;
        if (filter != manager->AddonFilter)
            return;
        var dialog = manager->GetAddonById((ushort)agent->DialogAddonId);
        if (agent->DialogAddonId != _loginWaitBackdrop.DialogAddonId)
        {
            if (agent->DialogAddonId == _rejectedConfirmationDialogAddonId)
                return;
            _loginWaitBackdrop.Reset();
            if (!TryObserveLoginConfirmation(dialog))
            {
                if (dialog != null && dialog->IsVisible)
                    _rejectedConfirmationDialogAddonId = agent->DialogAddonId;
                return;
            }
            _rejectedConfirmationDialogAddonId = 0;
        }
        var suppress = _loginWaitBackdrop.CanSuppress(agent->DialogAddonId,
            dialog != null && dialog->IsVisible, stage->Filter.NumActiveFilters,
            stage->Filter.NumActiveSystemFilters, filter->RequestingAddonIds);
        if (!suppress)
            return;

        // Skip only the backdrop's draw. Keep modal ownership, collisions and the dialog intact.
        args.PreventOriginal();
        if (!_loginWaitBackdrop.SuppressionObserved)
            RecordDevEvent("login-backdrop-suppressed");
        _loginWaitBackdrop.MarkSuppressed();
    }

    private bool TryObserveLoginConfirmation(AtkUnitBase* dialog)
    {
        if (dialog == null || !dialog->IsVisible || dialog->NameString != "SelectYesno")
            return false;
        var textNode = ((AddonSelectYesno*)dialog)->PromptText;
        if (textNode == null)
            return false;
        var text = textNode->NodeText.AsSpan();
        return text.Length <= 4096 && _loginWaitBackdrop.TryObserveConfirmation(
            dialog->Id, dialog->NameString, new ReadOnlySeString(text.ToArray()).ToString());
    }
}
