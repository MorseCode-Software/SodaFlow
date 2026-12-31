using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Samples.Bounce.ViewModels.Tests;

public sealed class BounceViewModelTests
{
    [Test]
    [Arguments(false, 1.0)]
    [Arguments(true, 0.7)]
    [Arguments(true, 1.1)]
    public async Task EachBallStaysInTheBox(bool isDampingEnabled, double damping)
    {
        using Stage stage = new();
        stage.ViewModel.DampingEnabled.Value = isDampingEnabled;
        stage.ViewModel.Damping.Value = damping;

        foreach (IScene scene in stage.ViewModel.Scenes)
        {
            await Assert
                .That(stage.LargestDistanceOutside(scene: scene, seconds: 10.0))
                .IsLessThan(0.01)
                .Because(scene.Name);
        }
    }

    [Test]
    public async Task TheSummaryAndTheDampingControlsFollowTheSelection()
    {
        using Stage stage = new();

        foreach (IScene scene in stage.ViewModel.Scenes.Reverse())
        {
            stage.ViewModel.SelectedScene.Value = scene;

            await Assert.That(stage.ViewModel.SelectedSummary.Value).IsEqualTo(scene.Summary);

            // Only the first scene has no damping.
            await Assert
                .That(stage.ViewModel.IsDampingAvailable.Value)
                .IsEqualTo(!ReferenceEquals(objA: scene, objB: stage.ViewModel.Scenes[0]))
                .Because(scene.Name);
        }
    }

    [Test]
    public async Task TheSelectionOfATabStartsItsSceneAgain()
    {
        using Stage stage = new();
        IScene scene = stage.ViewModel.Scenes[1];
        IReadOnlyList<(double X, double Y)> initial = scene.SamplePositions();
        stage.Advance(0.7);

        await Assert.That(scene.SamplePositions().SequenceEqual(initial)).IsFalse();

        stage.ViewModel.SelectedScene.Value = scene;

        await Assert.That(scene.SamplePositions().SequenceEqual(initial)).IsTrue();
    }
}
