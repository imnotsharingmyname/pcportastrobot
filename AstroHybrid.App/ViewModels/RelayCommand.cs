using System;
using System.Windows.Input;

namespace AstroHybrid.App.ViewModels
{
    // Non-generic RelayCommand
    public class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool>? _canExecute;

        public RelayCommand(Action execute, Func<bool>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

        public void Execute(object? parameter) => _execute();

        public void RaiseCanExecuteChanged() => CommandManager.InvalidateRequerySuggested();
    }

    // Generic RelayCommand<T>
    public class RelayCommand<T> : ICommand
    {
        private readonly Action<T> _execute;
        private readonly Func<T, bool>? _canExecute;

        public RelayCommand(Action<T> execute, Func<T, bool>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter)
        {
            if (TryParameter(parameter, out var typedParameter))
                return _canExecute?.Invoke(typedParameter) ?? true;
            return false;
        }

        public void Execute(object? parameter)
        {
            if (TryParameter(parameter, out var typedParameter))
                _execute(typedParameter);
        }

        private static bool TryParameter(object? parameter, out T value)
        {
            if (parameter is T typed) { value = typed; return true; }
            // XAML CommandParameter="Installation" is a string, whereas navigation uses
            // RelayCommand<LauncherPage>. Radio buttons happened to navigate via their
            // separate IsChecked binding; the footer Install button silently did nothing.
            if (typeof(T).IsEnum && parameter is string name && Enum.IsDefined(typeof(T), name)) {
                value = (T)Enum.Parse(typeof(T), name); return true;
            }
            value = default!; return false;
        }
    }
}
