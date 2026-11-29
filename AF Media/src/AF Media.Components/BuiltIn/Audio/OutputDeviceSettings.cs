using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Audio;

public sealed record OutputDeviceSettings(int ButtonSizeDip = 24) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.OutputDevice;
}
