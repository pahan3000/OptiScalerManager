using System;
using System.Windows.Input;
using Playnite.SDK;

namespace OptiScalerInjector
{
    /// <summary>
    /// Minimal ICommand implementation for binding buttons in the per-game
    /// settings window. Nothing fancy — just wraps an Action (and optionally
    /// a CanExecute check) so XAML can bind to it directly.
    /// </summary>
    public class RelayCommand : ICommand
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly Action execute;
        private readonly Func<bool> canExecute;

        public RelayCommand(Action execute, Func<bool> canExecute = null)
        {
            this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
            this.canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => canExecute?.Invoke() ?? true;

        public void Execute(object parameter)
        {
            try { execute(); }
            catch (Exception ex) { logger.Error(ex, "OptiScaler Injector: command failed"); }
        }
    }
}
