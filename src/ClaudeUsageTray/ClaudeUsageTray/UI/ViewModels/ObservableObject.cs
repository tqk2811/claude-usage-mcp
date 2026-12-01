using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>Minimal <see cref="INotifyPropertyChanged"/> base for the task monitor view models.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
