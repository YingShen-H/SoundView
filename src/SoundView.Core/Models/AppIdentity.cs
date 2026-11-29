namespace SoundView.Core.Models;

public sealed record AppIdentity(
    string StableId,
    string DisplayName,
    string? ExecutablePath,
    string? PackageFamilyName);
