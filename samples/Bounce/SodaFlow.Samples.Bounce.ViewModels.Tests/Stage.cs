using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Time;

namespace SodaFlow.Samples.Bounce.ViewModels.Tests;

/// <summary>
///     The view model on a clock that the test moves. The scheduler is immediate,
///     thus each bindable has its new value when a call returns.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class Stage : IDisposable
{
    private readonly ManualClock clock = new();

    private readonly TimerSystem<double> timers;

    internal Stage()
    {
        this.timers =
            new TimerSystem<double>(
                implementation: this.clock,
                handleException: static exception => ExceptionDispatchInfo.Capture(exception).Throw());

        this.ViewModel =
            BounceViewModel.Create(
                bindableFactory: new BindableFactory(BindingScheduler.Immediate),
                timers: this.timers);
    }

    internal IBounceViewModel ViewModel { get; }

    /// <summary>The scene where a user can hold a ball.</summary>
    internal IInteractiveScene GrabScene => this.ViewModel.Scenes.OfType<IInteractiveScene>().Single();

    /// <inheritdoc />
    public void Dispose()
    {
        this.ViewModel.Dispose();
        this.timers.Dispose();
    }

    internal void Advance(double seconds) => this.clock.Advance(seconds);

    /// <summary>
    ///     Moves the clock in steps of one frame, and gives the largest distance of a
    ///     ball outside the box in those frames. The result is zero when each ball
    ///     stays in the box.
    /// </summary>
    internal double LargestDistanceOutside(IScene scene, double seconds)
    {
        const double frame = 1.0 / 60.0;
        double largest = 0.0;

        for (int i = 0; i < seconds / frame; i++)
        {
            this.Advance(frame);
            largest = Math.Max(val1: largest, val2: DistanceOutside(scene));
        }

        return largest;
    }

    private static double DistanceOutside(IScene scene)
    {
        IReadOnlyList<(double X, double Y)> positions = scene.SamplePositions();

        return scene
            .Balls
            .Zip(
                second: positions,
                resultSelector: (ball, position) =>
                    Math.Max(
                        val1: DistanceOutside(position: position.X, radius: ball.Radius, size: scene.Width),
                        val2: DistanceOutside(position: position.Y, radius: ball.Radius, size: scene.Height)))
            .Max();
    }

    private static double DistanceOutside(double position, double radius, double size) =>
        Math.Max(val1: 0.0, val2: Math.Max(val1: radius - position, val2: position - (size - radius)));
}
