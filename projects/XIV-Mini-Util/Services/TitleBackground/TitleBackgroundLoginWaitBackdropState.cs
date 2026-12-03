namespace XivMiniUtil.Services.TitleBackground;

internal enum TitleBackgroundLoginDialogKind { None, Confirmation, Queue }

internal sealed class TitleBackgroundLoginWaitBackdropState
{
    private bool _confirmationPromptsLoaded;
    private ushort? _promptLoadAttemptDialogId;

    public uint DialogAddonId { get; private set; }
    public TitleBackgroundLoginDialogKind Kind { get; private set; }
    public bool SuppressionObserved { get; private set; }
    public List<TitleBackgroundLoginConfirmationPrompt> ConfirmationPrompts { get; } = [];

    public void LoadConfirmationPrompts(ushort dialogId, Action<List<TitleBackgroundLoginConfirmationPrompt>> load)
    {
        if (_confirmationPromptsLoaded || _promptLoadAttemptDialogId == dialogId)
            return;

        _promptLoadAttemptDialogId = dialogId;
        var prompts = new List<TitleBackgroundLoginConfirmationPrompt>();
        load(prompts);
        ConfirmationPrompts.AddRange(prompts);
        _confirmationPromptsLoaded = true;
    }

    public void ObserveDialog(uint id, TitleBackgroundLoginDialogKind kind = TitleBackgroundLoginDialogKind.Queue)
    {
        DialogAddonId = id is > 0 and <= ushort.MaxValue && kind != TitleBackgroundLoginDialogKind.None ? id : 0;
        Kind = DialogAddonId == 0 ? TitleBackgroundLoginDialogKind.None : kind;
    }

    public bool TryObserveConfirmation(uint id, string addonName, string prompt)
    {
        if (addonName != "SelectYesno" || !ConfirmationPrompts.Any(template => template.Matches(prompt)))
        {
            if (Kind == TitleBackgroundLoginDialogKind.Confirmation)
                ForgetDialog(id);
            return false;
        }
        ObserveDialog(id, TitleBackgroundLoginDialogKind.Confirmation);
        return DialogAddonId != 0;
    }

    public bool IsObservedQueue(uint id) => id != 0 && DialogAddonId == id && Kind == TitleBackgroundLoginDialogKind.Queue;

    public void MarkSuppressed() => SuppressionObserved = true;

    public void ForgetDialog(uint id)
    {
        if (_promptLoadAttemptDialogId == id)
            _promptLoadAttemptDialogId = null;
        if (DialogAddonId == id)
            ObserveDialog(0);
    }

    public void Reset()
    {
        ObserveDialog(0);
        _promptLoadAttemptDialogId = null;
        SuppressionObserved = false;
    }

    public bool CanSuppress(uint currentDialogId, bool dialogVisible, int activeFilters,
        int activeSystemFilters, ReadOnlySpan<uint> requestingAddonIds)
    {
        if (DialogAddonId == 0 || currentDialogId != DialogAddonId || !dialogVisible
            || activeFilters != 1 || activeSystemFilters != 0)
            return false;

        var matches = 0;
        foreach (var id in requestingAddonIds)
        {
            if (id == 0)
                continue;
            if (id != DialogAddonId)
                return false;
            matches++;
        }

        return matches == 1;
    }
}
