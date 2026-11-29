using AFMedia.Layout.Models;

namespace AFMedia.Layout.Editing;

/// <summary>
/// Resolves the persisted local frame of a slot while keeping older layouts
/// compatible with the original parent-container frame.
/// </summary>
public static class LayoutSlotGeometry
{
    public static LayoutGridRect ResolveBounds(this LayoutSlot slot, LayoutGridRect ownerBounds) =>
        slot.GridBounds ?? new LayoutGridRect(0, 0, ownerBounds.Width, ownerBounds.Height);

    public static bool IsIndependent(LayoutSlotKind slotKind) =>
        slotKind is LayoutSlotKind.Secondary or LayoutSlotKind.Triggered;

    public static string GetSelectionId(string containerId, LayoutSlotKind slotKind) =>
        $"{containerId}::slot::{slotKind.ToString().ToLowerInvariant()}";

    public static bool TryParseSelectionId(
        string instanceId,
        out string containerId,
        out LayoutSlotKind slotKind)
    {
        containerId = string.Empty;
        slotKind = LayoutSlotKind.Primary;
        const string marker = "::slot::";
        var separator = instanceId.IndexOf(marker, StringComparison.Ordinal);
        if (separator <= 0 || separator + marker.Length >= instanceId.Length)
        {
            return false;
        }

        var value = instanceId[(separator + marker.Length)..];
        if (!Enum.TryParse(value, ignoreCase: true, out slotKind) ||
            !IsIndependent(slotKind))
        {
            return false;
        }

        containerId = instanceId[..separator];
        return true;
    }
}
