using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App;

// Workaround for a MainViewModel bug (see tests\RtxEnhancer.App.Tests\CommandThreadTests.cs): the view model raises
// CanExecuteChanged on the thread that changed its state, which can be a background thread, and WPF throws there.
// The window binds to these wrappers instead. They re-raise the notification on the UI thread; Execute and CanExecute
// go straight to the view model's commands. Remove them when the view model notifies on its captured context.
public sealed class UiCommands : INotifyPropertyChanged
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand? Process { get; private set; }

    public ICommand? Cancel { get; private set; }

    public ICommand? GeneratePreview { get; private set; }

    public ICommand? ResetOutputPath { get; private set; }

    public ICommand? Preset { get; private set; }

    // Called once, on the UI thread, when the view model exists.
    public void Attach(MainViewModel viewModel)
    {
        Process = Wrap(viewModel.ProcessCommand);
        Cancel = Wrap(viewModel.CancelCommand);
        GeneratePreview = Wrap(viewModel.GeneratePreviewCommand);
        ResetOutputPath = Wrap(viewModel.ResetOutputPathCommand);
        Preset = Wrap(viewModel.PresetCommand);
        foreach (string name in new[] { nameof(Process), nameof(Cancel), nameof(GeneratePreview), nameof(ResetOutputPath), nameof(Preset) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private UiCommand Wrap(ICommand inner) => new(inner, _dispatcher);
}

public sealed class UiCommand : ICommand
{
    private readonly ICommand _inner;

    public UiCommand(ICommand inner, Dispatcher dispatcher)
    {
        _inner = inner;
        _inner.CanExecuteChanged += (_, _) => _ = dispatcher.BeginInvoke(() => CanExecuteChanged?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _inner.CanExecute(parameter);

    public void Execute(object? parameter) => _inner.Execute(parameter);
}
