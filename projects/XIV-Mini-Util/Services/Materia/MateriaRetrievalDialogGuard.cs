using FFXIVClientStructs.FFXIV.Client.Game;

namespace XivMiniUtil.Services.Materia;

internal sealed class MateriaRetrievalDialogGuard
{
    private (InventoryType Container, int Slot, uint ItemId)? _target;
    private int _unanswered;
    private nint _dialog;
    private bool _abandoned;

    internal bool Observed => _dialog != 0 && !_abandoned;
    internal bool Closed { get; private set; }
    internal bool HasAbandonedRequests => _abandoned && (_unanswered != 0 || _dialog != 0);

    internal bool TryIssue(InventoryType container, int slot, uint itemId)
    {
        var target = (container, slot, itemId);
        if (HasAbandonedRequests || _dialog != 0 || (_unanswered != 0 && _target != target))
        {
            return false;
        }

        _abandoned = false;
        _target = target;
        _unanswered++;
        Closed = false;
        return true;
    }

    internal void Observe(nint address, bool requestWaiting)
    {
        if (address == 0 || _unanswered == 0 || _dialog == address)
        {
            return;
        }

        if (_dialog != 0 || Closed && !_abandoned)
        {
            Closed = true;
            _abandoned = true;
            return;
        }

        // The addon exposes no request ID. Never transfer an unanswered request to another run.
        if (!requestWaiting)
        {
            _abandoned = true;
        }

        _dialog = address;
        _unanswered--;
    }

    internal bool Owns(nint address) => Observed && address == _dialog;

    internal bool OwnsTarget(nint address, (InventoryType Container, int Slot, uint ItemId)? dialogTarget)
        => Owns(address) && dialogTarget.HasValue && dialogTarget == _target;

    internal void Close(nint address)
    {
        if (address != 0 && address == _dialog)
        {
            _dialog = 0;
            Closed = true;
        }
    }

    internal void EndRun() => _abandoned = true;

    internal void Reset()
    {
        _target = null;
        _unanswered = 0;
        _dialog = 0;
        _abandoned = false;
        Closed = false;
    }
}
