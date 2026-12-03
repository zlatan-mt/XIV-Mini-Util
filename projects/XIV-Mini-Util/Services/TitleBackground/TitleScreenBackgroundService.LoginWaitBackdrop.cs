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
    private bool _queueObserverRegistered;
    private readonly HashSet<AddonEvent> _backdropListeners = [];

    private void LoadLoginConfirmationPrompts(ushort dialogId)
    {
        try
        {
            _loginWaitBackdrop.LoadConfirmationPrompts(dialogId, prompts =>
            {
                // Game-owned localized login confirmations: normal, world visit, DC visit, appearance edit.
                var sheet = _dataManager.GetExcelSheet<Lobby>();
                foreach (var id in new uint[] { 25, 95, 96, 629 })
                {
                    if (sheet.GetRowOrDefault(id) is { } row
                        && TitleBackgroundLoginConfirmationPrompt.Create(row.Text) is { } prompt)
                        prompts.Add(prompt);
                }
            });
        }
        catch (Exception ex)
        {
            RecordError(ex, "login-confirmation-prompts");
        }
    }

    private bool RegisterLoginWaitBackdrop()
    {
        RegisterBackdropListener(AddonEvent.PreDraw, "Filter", OnLoginWaitBackdropDraw);
        RegisterBackdropListener(AddonEvent.PreHide, null, OnLoginWaitDialogClosed);
        RegisterBackdropListener(AddonEvent.PreClose, null, OnLoginWaitDialogClosed);
        RegisterBackdropListener(AddonEvent.PreFinalize, null, OnLoginWaitDialogClosed);
        _queueObserverRegistered = true;
        return _charaSelectService.SetLoginWaitDialogObserver(OnLoginWaitDialogOpened);
    }

    private void RegisterBackdropListener(AddonEvent evt, string? addon, IAddonLifecycle.AddonEventDelegate listener)
    {
        if (_backdropListeners.Contains(evt))
            return;

        if (addon == null)
            _backdropAddonLifecycle.RegisterListener(evt, listener);
        else
            _backdropAddonLifecycle.RegisterListener(evt, addon, listener);
        _backdropListeners.Add(evt);
    }

    private void DisposeLoginWaitBackdrop()
    {
        if (_queueObserverRegistered)
        {
            _queueObserverRegistered = !_charaSelectService.SetLoginWaitDialogObserver(null);
        }
        UnregisterBackdropListener(AddonEvent.PreDraw, "Filter", OnLoginWaitBackdropDraw);
        UnregisterBackdropListener(AddonEvent.PreHide, null, OnLoginWaitDialogClosed);
        UnregisterBackdropListener(AddonEvent.PreClose, null, OnLoginWaitDialogClosed);
        UnregisterBackdropListener(AddonEvent.PreFinalize, null, OnLoginWaitDialogClosed);
    }

    private void UnregisterBackdropListener(AddonEvent evt, string? addon, IAddonLifecycle.AddonEventDelegate listener)
    {
        if (!_backdropListeners.Contains(evt))
            return;

        try
        {
            if (addon == null)
                _backdropAddonLifecycle.UnregisterListener(evt, listener);
            else
                _backdropAddonLifecycle.UnregisterListener(evt, addon, listener);
            _backdropListeners.Remove(evt);
        }
        catch (Exception ex)
        {
            RecordError(ex, "backdrop-listener-unregister");
        }
    }

    private bool CanRemoveLoginWaitBackdrop()
        => _scene is { } scene && CanWriteScene(scene);

    private void OnLoginWaitDialogOpened(uint addonId)
    {
        if (_scene.HasValue && IsPreLogin())
            _loginWaitBackdrop.ObserveDialog(addonId);
    }

    private void OnLoginWaitDialogClosed(AddonEvent _, AddonArgs args)
    {
        if (_scene.HasValue && !args.Addon.IsNull)
            _loginWaitBackdrop.ForgetDialog(((AtkUnitBase*)args.Addon.Address)->Id);
    }

    private void OnLoginWaitBackdropDraw(AddonEvent _, AddonArgs args)
    {
        if (!CanRemoveLoginWaitBackdrop())
            return;

        var agent = AgentLobby.Instance();
        if (agent == null || agent->IsLoggedIn || agent->DialogAddonId is 0 or > ushort.MaxValue)
            return;

        var stage = AtkStage.Instance();
        if (stage == null || stage->RaptureAtkUnitManager == null || args.Addon.IsNull)
            return;
        var manager = stage->RaptureAtkUnitManager;
        var filter = (AddonFilter*)args.Addon.Address;
        if (filter != manager->AddonFilter)
            return;
        var dialog = manager->GetAddonById((ushort)agent->DialogAddonId);
        if (!_loginWaitBackdrop.IsObservedQueue(agent->DialogAddonId) && !TryObserveLoginConfirmation(dialog))
            return;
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
        if (text.Length is 0 or > 4096)
            return false;
        LoadLoginConfirmationPrompts(dialog->Id);
        return _loginWaitBackdrop.ConfirmationPrompts.Count > 0 && _loginWaitBackdrop.TryObserveConfirmation(
            dialog->Id, dialog->NameString, new ReadOnlySeString(text.ToArray()).ToString());
    }
}
