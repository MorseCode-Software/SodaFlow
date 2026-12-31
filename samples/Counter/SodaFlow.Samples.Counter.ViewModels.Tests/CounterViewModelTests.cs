using System.Threading.Tasks;
using System.Windows.Input;
using SodaFlow.Bindable.ObjectModel;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Samples.Counter.ViewModels.Tests;

public sealed class CounterViewModelTests
{
    [Test]
    public async Task TheCountStartsAtZeroWithResetDisabled()
    {
        using ICounterViewModel viewModel = Create();

        await Assert.That(viewModel.Count.Value).IsEqualTo(0);
        await Assert.That(viewModel.CountText.Value).IsEqualTo("0");
        await Assert.That(CanClick(viewModel.Reset)).IsFalse();
    }

    [Test]
    public async Task EachClickChangesTheCountAndEnablesReset()
    {
        using ICounterViewModel viewModel = Create();
        Click(viewModel.Increment);
        Click(viewModel.Increment);
        Click(viewModel.Increment);
        Click(viewModel.Decrement);

        await Assert.That(viewModel.Count.Value).IsEqualTo(2);
        await Assert.That(viewModel.CountText.Value).IsEqualTo("2");
        await Assert.That(CanClick(viewModel.Reset)).IsTrue();
    }

    [Test]
    public async Task ResetIsEnabledBelowZeroToo()
    {
        using ICounterViewModel viewModel = Create();
        Click(viewModel.Decrement);

        await Assert.That(viewModel.Count.Value).IsEqualTo(-1);
        await Assert.That(CanClick(viewModel.Reset)).IsTrue();
    }

    [Test]
    public async Task ResetGoesToZeroAndDisablesItself()
    {
        using ICounterViewModel viewModel = Create();
        Click(viewModel.Increment);
        Click(viewModel.Increment);
        Click(viewModel.Reset);

        await Assert.That(viewModel.Count.Value).IsEqualTo(0);
        await Assert.That(CanClick(viewModel.Reset)).IsFalse();
    }

    // After its disposal, a command sends nothing and cannot execute. A second disposal does nothing.
    [Test]
    public async Task AClickAfterTheDisposalDoesNothing()
    {
        ICounterViewModel viewModel = Create();
        Click(viewModel.Increment);
        viewModel.Dispose();
        viewModel.Dispose();
        Click(viewModel.Increment);

        await Assert.That(viewModel.Count.Value).IsEqualTo(1);
        await Assert.That(CanClick(viewModel.Increment)).IsFalse();
        await Assert.That(CanClick(viewModel.Decrement)).IsFalse();
        await Assert.That(CanClick(viewModel.Reset)).IsFalse();
    }

    // The scheduler is immediate, thus each bindable has its new value when a click returns.
    private static ICounterViewModel Create() =>
        CounterViewModel.Create(new BindableFactory(BindingScheduler.Immediate));

    private static void Click(ICommand command) => command.Execute(null);

    private static bool CanClick(ICommand command) => command.CanExecute(null);
}
