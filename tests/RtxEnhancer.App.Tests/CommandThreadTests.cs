using System.Collections.Concurrent;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

public sealed class CommandThreadTests
{
    // Reported bug in MainViewModel (not fixed here): RelayCommand.CanExecuteChanged is raised directly from
    // background continuations (Refresh after InitializeAsync, OpenAsync and ProcessAsync). RelayCommand's own
    // comment says the owner raises it "through its own dispatch", as PropertyChanged does. Without that, WPF
    // throws "el subproceso que realiza la llamada no puede obtener acceso a este objeto" when the buttons update.
    [Fact]
    public async Task Command_changes_are_raised_on_the_captured_context()
    {
        var fake = Samples.NewFake();
        var context = new QueueContext();
        MainViewModel vm;
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            vm = new MainViewModel(fake, _ => false, TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await using (vm)
        {
            var onCapturedContext = new ConcurrentBag<bool>();
            vm.ProcessCommand.CanExecuteChanged += (_, _) =>
                onCapturedContext.Add(ReferenceEquals(SynchronizationContext.Current, context));

            await vm.InitializeAsync();
            context.Pump();

            Assert.NotEmpty(onCapturedContext);
            Assert.All(onCapturedContext, raisedOnContext => Assert.True(raisedOnContext,
                "CanExecuteChanged se publicó fuera del contexto de la interfaz."));
        }
    }
}
