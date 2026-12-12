using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Audio;

public sealed class InputDeviceDefinition : ComponentDefinitionBase<InputDeviceSettings>
{
    public override ComponentMetadata Metadata { get; } = new(
        ComponentTypeIds.InputDevice, "Settings.LayoutWidget.InputDeviceTitle", "Settings.LayoutWidget.InputDeviceDescription",
        ComponentCategory.Audio, ComponentCapabilities.Display | ComponentCapabilities.Invoke | ComponentCapabilities.Popup,
        true, true, true, true, false, 24);

    public override InputDeviceSettings CreateDefault() => new();

    public override ComponentMeasureResult Measure(InputDeviceSettings settings, ComponentMeasureContext context)
    {
        var size = Math.Clamp(settings.ButtonSizeDip, 20, 96);
        var cells = ToCells(size, context.CellSizeDip);
        var minimum = ToCells(20, context.CellSizeDip);
        return Result(cells, cells, minimum, minimum, false, context);
    }

    public override IReadOnlyList<ComponentValidationIssue> Validate(InputDeviceSettings settings) =>
        settings.ButtonSizeDip is < 20 or > 96
            ? [new("InputDevice.InvalidButtonSize", "Component.Validation.InputDeviceButtonSize")]
            : [];
}
