using AFMedia.Layout.Models;

namespace AFMedia.Layout.Editing;

public enum LayoutSlotKind
{
    Primary = 0,
    Secondary = 1,
    Expanded = 2,
    Triggered = 3
}

public static class LayoutContainerSlotExtensions
{
    public static LayoutSlot GetSlot(this LayoutContainerElement container, LayoutSlotKind slotKind) =>
        slotKind switch
        {
            LayoutSlotKind.Secondary => container.SecondarySlot,
            LayoutSlotKind.Triggered => container.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
            _ => container.PrimarySlot
        };

    public static IEnumerable<LayoutSlot> EnumerateContentSlots(this LayoutContainerElement container)
    {
        yield return container.PrimarySlot;
        if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
        {
            yield return container.SecondarySlot;
            yield return container.TriggeredSlot ?? LayoutSlot.Empty("triggered");
        }
    }
}
