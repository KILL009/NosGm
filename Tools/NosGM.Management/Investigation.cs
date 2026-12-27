using NosGm.Data.Management;

namespace NosGM.Management;

internal sealed record InventorySignal(string Reason, short Slot, short ItemVNum, int Amount, Guid Id);

internal static class Investigation
{
    internal static InventorySignal[] Inspect(IEnumerable<ManagementInventoryItem> items)
    {
        var ids = new HashSet<Guid>();
        var slots = new HashSet<short>();
        var signals = new List<InventorySignal>();
        foreach (var item in items)
        {
            void Add(string reason) => signals.Add(new(reason, item.Slot, item.ItemVNum, item.Amount, item.Id));
            if (item.Amount <= 0) Add("NonPositive");
            if (item.Id == Guid.Empty) Add("MissingId");
            else if (!ids.Add(item.Id)) Add("RepeatedId");
            if (!slots.Add(item.Slot)) Add("RepeatedSlot");
        }
        return signals.ToArray();
    }
}
