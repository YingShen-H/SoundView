using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Audio;

public sealed record InputDeviceSettings(int ButtonSizeDip = 24) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.InputDevice;
}
