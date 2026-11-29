using System.ComponentModel;
using System.Runtime.CompilerServices;
using SoundView.Core.Models;
using Microsoft.UI.Xaml;

namespace SoundView.App.ViewModels;

public sealed class MonitorBrightnessViewModel : INotifyPropertyChanged
{
    private readonly Action<MonitorBrightnessViewModel, double> _valueChanged;
    private double? _percent;
    private bool _isSupported;
    private bool _hasFreshValue;
    private string? _statusMessage;
    private bool _isWritePending;
    private bool _hasWriteError;

    internal MonitorBrightnessViewModel(
        MonitorBrightnessState state,
        Action<MonitorBrightnessViewModel, double> valueChanged)
    {
        Id = state.Id;
        DisplayName = state.DisplayName;
        _percent = state.Percent;
        _isSupported = state.IsSupported;
        _hasFreshValue = state.HasFreshValue;
        _statusMessage = state.StatusMessage;
        LastConfirmedValue = state.Percent ?? 0d;
        _valueChanged = valueChanged;
    }

    public string Id { get; }

    public string DisplayName { get; private set; }

    public double? Percent
    {
        get => _percent;
        set
        {
            if (Nullable.Equals(_percent, value))
            {
                return;
            }

            _percent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(IsAdjustable));
            OnPropertyChanged(nameof(AdjustableIndicatorVisibility));
            OnPropertyChanged(nameof(UnavailableIndicatorVisibility));
            OnPropertyChanged(nameof(DisplayStatusSuffix));
        }
    }

    public double Value => Percent ?? 0d;

    public void SetUserValue(double value)
    {
        var normalized = Math.Clamp(double.IsFinite(value) ? value : 0d, 0d, 100d);
        if (Percent is { } current && Math.Abs(current - normalized) < 0.01d)
        {
            return;
        }

        Percent = normalized;
        _valueChanged(this, normalized);
    }

    public string PercentText => Percent is { } value ? $"{Math.Round(value):0}%" : "不可用";

    public bool IsSupported
    {
        get => _isSupported;
        private set
        {
            if (_isSupported == value)
            {
                return;
            }

            _isSupported = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSliderEnabled));
            OnPropertyChanged(nameof(IsAdjustable));
            OnPropertyChanged(nameof(AdjustableIndicatorVisibility));
            OnPropertyChanged(nameof(UnavailableIndicatorVisibility));
            OnPropertyChanged(nameof(DisplayStatusSuffix));
        }
    }

    public bool HasFreshValue
    {
        get => _hasFreshValue;
        private set
        {
            if (_hasFreshValue == value)
            {
                return;
            }

            _hasFreshValue = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSliderEnabled));
            OnPropertyChanged(nameof(IsAdjustable));
            OnPropertyChanged(nameof(AdjustableIndicatorVisibility));
            OnPropertyChanged(nameof(UnavailableIndicatorVisibility));
            OnPropertyChanged(nameof(DisplayStatusSuffix));
        }
    }

    public bool IsSliderEnabled => IsSupported && Percent.HasValue;

    public bool IsAdjustable => IsSliderEnabled;

    public Visibility AdjustableIndicatorVisibility => IsAdjustable
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility UnavailableIndicatorVisibility => IsAdjustable
        ? Visibility.Collapsed
        : Visibility.Visible;

    public string DisplayStatusSuffix => !IsAdjustable
        ? string.IsNullOrWhiteSpace(_statusMessage)
            ? "无法读取或不支持硬件亮度控制"
            : _statusMessage
        : _hasWriteError
            ? _statusMessage ?? string.Empty
            : string.Empty;

    public string StatusMessage => _statusMessage ?? (IsSupported ? "可调" : "此显示器不支持硬件亮度控制");

    public bool IsWritePending
    {
        get => _isWritePending;
        internal set
        {
            if (_isWritePending == value)
            {
                return;
            }

            _isWritePending = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSliderEnabled));
        }
    }

    internal double LastConfirmedValue { get; private set; }

    internal double? RetryTarget { get; set; }

    internal void UpdateFromState(MonitorBrightnessState state, bool preserveValue)
    {
        if (!string.Equals(DisplayName, state.DisplayName, StringComparison.Ordinal))
        {
            DisplayName = state.DisplayName;
            OnPropertyChanged(nameof(DisplayName));
        }

        IsSupported = state.IsSupported || (!state.HasFreshValue && IsSupported);
        HasFreshValue = state.HasFreshValue;
        if (!_hasWriteError)
        {
            _statusMessage = state.StatusMessage;
            OnPropertyChanged(nameof(StatusMessage));
            OnPropertyChanged(nameof(DisplayStatusSuffix));
        }

        if (!preserveValue)
        {
            Percent = state.Percent;
            if (state.Percent is { } value)
            {
                LastConfirmedValue = value;
            }
        }
    }

    internal void SetStatus(string? message)
    {
        _statusMessage = message;
        _hasWriteError = message?.StartsWith("亮度写入失败：", StringComparison.Ordinal) == true;
        OnPropertyChanged(nameof(StatusMessage));
        OnPropertyChanged(nameof(IsAdjustable));
        OnPropertyChanged(nameof(AdjustableIndicatorVisibility));
        OnPropertyChanged(nameof(UnavailableIndicatorVisibility));
        OnPropertyChanged(nameof(DisplayStatusSuffix));
    }

    internal void MarkReadFailure(string message)
    {
        HasFreshValue = false;
        SetStatus(message);
    }

    internal void SetLastConfirmed(double value)
    {
        LastConfirmedValue = Math.Clamp(value, 0d, 100d);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
