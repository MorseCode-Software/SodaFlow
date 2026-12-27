using System;
using System.Collections.Generic;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Functional;
using SodaFlow.Time;

namespace SodaFlow.Samples.Bounce.ViewModels;

/// <summary>
///     The three scenes, the scene that shows now, and the clock of all of them.
/// </summary>
/// <remarks>
///     <para>
///         There is one timer system for the full sample. It is the source of
///         <see cref="ITimerSystem{T}.Time" />, and the position of each ball is a
///         function of that time. It holds a background thread that fires the
///         alarms of the bounces. That thread runs until the code that made the
///         timer system disposes it. For that cause there is one timer system, and
///         not one timer system for each scene. The startup of each head makes it,
///         gives it to <see cref="Create" />, and disposes it after the view model
///         at exit. Thus, the view model does not make a clock and does not dispose
///         one.
///     </para>
///     <para>
///         The heads give a <see cref="SecondsTimerSystem" />. It measures the
///         time in seconds from its construction, and that is necessary for a
///         simulation. <see cref="SystemClockTimerSystem" /> is the second timer
///         system in the library, and it gives a <see cref="DateTime" /> for a
///         schedule on true calendar times.
///     </para>
///     <para>
///         See which parts of this are bindable and which parts are not. The balls
///         are behaviors.
///         Code reads them with a sample, and they bind to nothing, because there
///         is no sequence of changes for a binding. The selected scene is a usual
///         value that changes, thus it is a usual cell and a usual bindable
///         property, as in the other samples.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
public sealed class BounceViewModel : IBounceViewModel
{
    private const double SmallestDamping = 0.1;

    private const double LargestDamping = 1.1;

    /// <summary>
    ///     The initial position of the slider. It has a large loss, thus damping shows
    ///     a result on the screen.
    /// </summary>
    private const double InitialDamping = 0.7;

    private readonly DisposableGroup disposables = new();

    private BounceViewModel(
        IReadOnlyList<IScene> scenes,
        ITwoWayBindableValue<IScene> selectedScene,
        IOneWayBindableValue<string> selectedSummary,
        IOneWayBindableValue<bool> isDampingAvailable,
        ITwoWayBindableValue<bool> dampingEnabled,
        ITwoWayBindableValue<double> damping)
    {
        this.Scenes = scenes;
        this.SelectedScene = this.disposables.Add(selectedScene);
        this.SelectedSummary = this.disposables.Add(selectedSummary);
        this.IsDampingAvailable = this.disposables.Add(isDampingAvailable);
        this.DampingEnabled = this.disposables.Add(dampingEnabled);
        this.Damping = this.disposables.Add(damping);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     The smallest scene is first, thus the sequence of the scenes is the
    ///     sequence of the idea.
    /// </remarks>
    public IReadOnlyList<IScene> Scenes { get; }

    /// <inheritdoc />
    /// <remarks>
    ///     There is no other method that also sets the selection. A second path is a
    ///     second item to keep in agreement with the first, and this library makes
    ///     that unnecessary. The bindable property is the path for a value, and a
    ///     bindable action is the path for an event.
    /// </remarks>
    public ITwoWayBindableValue<IScene> SelectedScene { get; }

    /// <inheritdoc />
    /// <remarks>
    ///     This shows that the selection is part of the graph and not a value that
    ///     only the view holds. This property is a function of the selection, thus no
    ///     code must see a change of tab and then update a label.
    /// </remarks>
    public IOneWayBindableValue<string> SelectedSummary { get; }

    /// <inheritdoc />
    public IOneWayBindableValue<bool> IsDampingAvailable { get; }

    /// <inheritdoc />
    public ITwoWayBindableValue<bool> DampingEnabled { get; }

    /// <inheritdoc />
    public ITwoWayBindableValue<double> Damping { get; }

    /// <inheritdoc />
    public double MinimumDamping => SmallestDamping;

    /// <inheritdoc />
    public double MaximumDamping => LargestDamping;

    /// <inheritdoc />
    /// <remarks>
    ///     Only the bindables use this. The scenes do not use it, because their balls
    ///     are behaviors and no code subscribes to a behavior.
    /// </remarks>
    public void Dispose() => this.disposables.Dispose();

    /// <param name="bindableFactory">The bindable factory.</param>
    /// <param name="timers">
    ///     The clock of all the scenes. The caller owns it, thus a test can give a
    ///     clock that it moves.
    /// </param>
    public static IBounceViewModel Create(IBindableFactory bindableFactory, ITimerSystem<double> timers) =>
        // There is one transaction for the full construction, thus each scene starts at the same
        // moment and not at the time of its own construction.
        Transaction.Run(() =>
        {
            // The checkbox and the slider are two values, and the physics uses one value: the
            // multiplier of a bounce. A state with no damping is the same as a multiplier of one,
            // thus the graph gives that value and the bounce does not read two values.
            CellSink<bool> dampingEnabledCellSink = Cell.CreateSink(false);
            CellSink<double> dampingCellSink = Cell.CreateSink(InitialDamping);

            Cell<double> restitutionCell =
                dampingEnabledCellSink.Lift(
                    cell2: dampingCellSink,
                    f: static (enabled, value) => enabled ? value : 1.0);

            // A scene starts again when its tab becomes the selected tab. That is a property of
            // the selection, and no view must remember to call it. This is necessary for a
            // damped scene, because below one each ball stops, and the selection of the tab starts
            // the scene again.
            //
            // The selection is not possible before the scenes, and the stream is necessary for
            // the scenes. Thus, this code loops the stream: it declares the stream now and defines
            // it after the selection is available. The index for each scene is its position in
            // the array below.
            return Stream.Loop<int>()
                .WithCaptures(activatedLoop =>
                {
                    IScene simple = SimpleScene.Create(timers: timers, restartsStream: ActivatedAt(0));

                    IScene walls =
                        WallsScene.Create(
                            timers: timers,
                            restitutionCell: restitutionCell,
                            restartsStream: ActivatedAt(1));

                    IScene grab =
                        GrabScene.Create(
                            timers: timers,
                            restitutionCell: restitutionCell,
                            restartsStream: ActivatedAt(2));

                    // This scene damps at the walls, as the other two scenes do, but it does not
                    // damp at the impacts between balls. Those impacts stay elastic at each
                    // position of the slider, because the conservation is the purpose of the
                    // scene. See CollisionScene.Reflected.
                    IScene ricochets =
                        CollisionScene.Create(
                            timers: timers,
                            restitutionCell: restitutionCell,
                            restartsStream: ActivatedAt(3));

                    IScene[] scenes = [simple, walls, grab, ricochets];

                    // This is the simplest two-way condition. The view is the only writer, and
                    // the sink holds the correct value. The two-way value gets its scheduler
                    // from bindableFactory, which the head makes at its start. Thus, the thread
                    // of this construction has no effect.
                    CellSink<IScene> selectedCellSink = Cell.CreateSink(scenes[0]);

                    // This uses the updates and not the cell, thus the scene at the start does
                    // not start again at its construction.
                    return
                    (
                        Stream: selectedCellSink.Updates().Map(scene => Array.IndexOf(array: scenes, value: scene)),
                        Captures: new BounceViewModel(
                            scenes: scenes,
                            selectedScene: bindableFactory.CreateTwoWay(selectedCellSink),
                            selectedSummary: bindableFactory.CreateOneWay(
                                selectedCellSink.Map(static scene => scene.Summary)),

                            // This code knows the scenes with damping, because this code gave the
                            // damping to them. Thus, the answer is the set of those scenes, and no
                            // scene holds a flag.
                            isDampingAvailable: bindableFactory.CreateOneWay(
                                selectedCellSink
                                    .Map(scene =>
                                        ReferenceEquals(objA: scene, objB: walls)
                                        || ReferenceEquals(objA: scene, objB: grab)
                                        || ReferenceEquals(objA: scene, objB: ricochets))),
                            dampingEnabled: bindableFactory.CreateTwoWay(dampingEnabledCellSink),
                            damping: bindableFactory.CreateTwoWay(dampingCellSink))
                    );

                    Stream<Unit> ActivatedAt(int index) =>
                        activatedLoop.Filter(i => i == index).Map(static _ => Unit.Value);
                })
                .Captures;
        });
}
