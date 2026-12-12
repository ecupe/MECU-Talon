using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace MecuTalon.ViewModels;

/// <summary>
/// Base de todos los ViewModels. Implementa INotifyPropertyChanged: cada vez que cambia
/// una propiedad, avisa a la interfaz para que se actualice sola (eso es el "binding").
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Cambia el campo y avisa solo si el valor es distinto. Devuelve true si cambió.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>
/// Comando simple para los botones: qué hacer (execute) y cuándo está habilitado (canExecute).
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    // WPF vuelve a preguntar "¿está habilitado?" cuando cambia algo en la ventana.
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);

    /// <summary>Fuerza a WPF a revisar el estado de todos los botones.</summary>
    public static void Refresh() => CommandManager.InvalidateRequerySuggested();
}
