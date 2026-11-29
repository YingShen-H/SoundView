using AFMedia.Layout.Models;
using AFMedia.Models;

namespace AFMedia.Services;

public readonly record struct NoMediaPresentationState(
    bool IsNoMedia,
    bool ShowArtwork,
    bool ShowMiddleContainer,
    bool ShowTrailingContainer)
{
    public bool UseCustomContent { get; init; }
    public bool TriggerMiddleContainer { get; init; }
}

/// <summary>
/// Resolves no-media visibility and derives a runtime-only profile without changing saved layout data.
/// </summary>
public static class NoMediaPresentationService
{
    public const string MiddleContainerId = LayoutContainerInstanceIds.Middle;
    public const string TrailingContainerId = LayoutContainerInstanceIds.Trailing;

    public static WindowSettings NormalizeSettings(WindowSettings settings) => settings with
    {
        HideMiddleContainerWhenNoMedia = !settings.NoMediaStateEnabled &&
            settings.HideMiddleContainerWhenNoMedia
    };

    public static NoMediaPresentationState Resolve(
        WindowSettings settings,
        bool hasMediaSession)
    {
        var noMedia = !hasMediaSession;
        return new NoMediaPresentationState(
            noMedia,
            !noMedia || !settings.HideArtworkWhenNoMedia,
            !noMedia || settings.NoMediaStateEnabled ||
                !settings.HideMiddleContainerWhenNoMedia,
            !noMedia || !settings.HideTrailingContainerWhenNoMedia)
        {
            UseCustomContent = noMedia && settings.NoMediaStateEnabled &&
                settings.NoMediaMode == NoMediaPresentationMode.CustomContent,
            TriggerMiddleContainer = noMedia && settings.NoMediaStateEnabled &&
                settings.NoMediaMode == NoMediaPresentationMode.TriggeredContainer
        };
    }

    public static LayoutProfile ApplyRuntimeVisibility(
        LayoutProfile profile,
        WindowSettings settings,
        bool hasMediaSession,
        IReadOnlySet<string>? applicationTriggeredContainerIds = null)
    {
        if (hasMediaSession)
        {
            return profile;
        }

        var state = Resolve(settings, hasMediaSession);
        var containers = new List<LayoutContainerElement>(profile.Containers.Count);
        foreach (var container in profile.Containers)
        {
            if ((!state.ShowMiddleContainer && container.InstanceId == MiddleContainerId) ||
                (!state.ShowTrailingContainer && container.InstanceId == TrailingContainerId))
            {
                if (applicationTriggeredContainerIds?.Contains(container.InstanceId) != true)
                {
                    continue;
                }
            }

            var updated = state.ShowArtwork
                ? container
                : RemoveArtworkWidgets(container);
            if (updated is not null)
            {
                containers.Add(updated);
            }
        }

        return profile with { Containers = containers };
    }

    public static IReadOnlyList<int> ResolveVisibleSlotIndexes(
        bool pointerNear,
        bool applicationTriggered,
        bool noMediaTriggered = false)
    {
        if (pointerNear)
        {
            return [1];
        }

        if (applicationTriggered || noMediaTriggered)
        {
            return [2];
        }

        return [0];
    }

    private static LayoutContainerElement? RemoveArtworkWidgets(LayoutContainerElement container)
    {
        var primary = RemoveArtworkWidgets(container.PrimarySlot, out var primaryRemoved);
        var secondary = RemoveArtworkWidgets(container.SecondarySlot, out var secondaryRemoved);
        var triggeredRemoved = false;
        var triggered = container.TriggeredSlot is { } triggerSlot
            ? RemoveArtworkWidgets(triggerSlot, out triggeredRemoved)
            : LayoutSlot.Empty("triggered");

        if (!primaryRemoved && !secondaryRemoved &&
            (container.TriggeredSlot is null || !triggeredRemoved))
        {
            return container;
        }

        var updated = container with
        {
            PrimarySlot = primary,
            SecondarySlot = secondary,
            TriggeredSlot = container.TriggeredSlot is null ? null : triggered
        };
        return updated.EnumerateContentSlots().Any(slot => slot.Children.Any(child => child.Enabled))
            ? updated
            : null;
    }

    private static LayoutSlot RemoveArtworkWidgets(LayoutSlot slot, out bool removed)
    {
        var children = slot.Children
            .Where(child => child is not LayoutWidgetElement
            {
                TypeId: "builtin.artwork"
            })
            .ToArray();
        removed = children.Length != slot.Children.Count;
        return removed ? slot with { Children = children } : slot;
    }
}
