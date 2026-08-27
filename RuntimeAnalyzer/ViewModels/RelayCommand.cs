using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
namespace RuntimeAnalyzer.ViewModels;
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> execute; private readonly Func<bool>? canExecute; private bool running;
    public RelayCommand(Func<Task> execute, Func<bool>? canExecute = null) { this.execute = execute; this.canExecute = canExecute; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !running && (canExecute?.Invoke() ?? true);
    // ICommand is synchronous by contract, so this is the one intentional async-void boundary.
    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return; running = true; RaiseCanExecuteChanged();
        try { await execute(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Runtime Analyzer command error: " + ex); MessageBox.Show(ex.Message, "Runtime Analyzer", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { running = false; RaiseCanExecuteChanged(); }
    }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
