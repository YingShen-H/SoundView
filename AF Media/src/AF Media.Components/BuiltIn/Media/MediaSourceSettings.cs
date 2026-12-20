using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.System;

namespace AFMedia.Components.BuiltIn.Media;

public sealed record MediaSourceSettings(
    int FontSizeDip = 11,
    int MaxLines = 1,
    int FontWeight = 600) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.MediaSource;
}
