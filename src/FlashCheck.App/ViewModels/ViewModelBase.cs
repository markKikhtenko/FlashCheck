using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.App.ViewModels;

/// <summary>Базовый класс модели представления: реализация INotifyPropertyChanged.</summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>Цветовая схема состояний карты и вердиктов.</summary>
public static class UiColors
{
    public static Color Brush(RegionState state) => state switch
    {
        RegionState.Ok => Color.FromRgb(0x2F, 0xB5, 0x6B),
        RegionState.Written => Color.FromRgb(0x7F, 0xB3, 0xFF),
        RegionState.Corrupted => Color.FromRgb(0xF0, 0xA1, 0x3A),
        RegionState.Overwritten => Color.FromRgb(0xB0, 0x6A, 0xD4),
        RegionState.ReadError => Color.FromRgb(0xE5, 0x53, 0x4B),
        RegionState.WriteError => Color.FromRgb(0x8B, 0x00, 0x00),
        RegionState.WriteProtected => Color.FromRgb(0x98, 0xA2, 0xB3),
        _ => Color.FromRgb(0x4A, 0x54, 0x66),
    };

    public static Color Verdict(VerdictStatus verdict) => verdict switch
    {
        VerdictStatus.Pass => Color.FromRgb(0x2F, 0xB5, 0x6B),
        VerdictStatus.Warning => Color.FromRgb(0xE7, 0xB9, 0x3A),
        VerdictStatus.Fail => Color.FromRgb(0xE5, 0x53, 0x4B),
        VerdictStatus.Fake => Color.FromRgb(0xB0, 0x6A, 0xD4),
        _ => Color.FromRgb(0x8A, 0x93, 0xA6),
    };
}
