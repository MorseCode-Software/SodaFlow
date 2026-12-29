using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Samples.Bounce.ViewModels.Tests;

public sealed class GrabSceneTests
{
    /// <summary>The index of the ball that these tests hold.</summary>
    private const int Held = 2;

    private const double Tolerance = 0.001;

    [Test]
    public async Task AHeldBallFollowsThePointer()
    {
        using Stage stage = new();
        Grab(stage);
        stage.GrabScene.MoveTo(x: 200.0, y: 100.0);
        stage.Advance(1.0);

        await Assert.That(Position(stage)).IsEqualTo((200.0, 100.0));
    }

    [Test]
    public async Task AMovingPointerThrowsTheBall()
    {
        using Stage stage = new();
        Grab(stage);
        Move(stage: stage, x: 240.0, y: 160.0);
        Move(stage: stage, x: 245.0, y: 160.0);
        stage.GrabScene.Release();
        stage.Advance(0.01);

        // The pointer moved 5 in the last 0.01 seconds, and the horizontal axis keeps that speed.
        await Assert.That(Math.Abs(Position(stage).X - 250.0)).IsLessThan(Tolerance);
    }

    [Test]
    public async Task AClickLetsTheBallFall()
    {
        using Stage stage = new();
        stage.Advance(1.0);
        (double x, double y) = Position(stage);
        Grab(stage);
        stage.GrabScene.Release();
        stage.Advance(0.1);
        (double newX, double newY) = Position(stage);

        await Assert.That(Math.Abs(newX - x)).IsLessThan(Tolerance);
        await Assert.That(newY).IsGreaterThan(y);
    }

    [Test]
    public async Task AClickAfterAThrowDoesNotUseTheMovementBeforeIt()
    {
        using Stage stage = new();
        Grab(stage);
        Move(stage: stage, x: 240.0, y: 160.0);
        stage.GrabScene.Release();
        stage.Advance(0.05);
        double x = Position(stage).X;
        Grab(stage);
        stage.GrabScene.Release();
        stage.Advance(0.1);

        await Assert.That(Math.Abs(Position(stage).X - x)).IsLessThan(Tolerance);
    }

    [Test]
    public async Task AMovementBeforeTheGrabDoesNotThrowTheBall()
    {
        using Stage stage = new();
        (double x, double y) = Position(stage);
        Move(stage: stage, x: x - 10.0, y: y);
        stage.Advance(0.01);
        x = Position(stage).X;
        Grab(stage);
        stage.GrabScene.Release();
        stage.Advance(0.1);

        await Assert.That(Math.Abs(Position(stage).X - x)).IsLessThan(Tolerance);
    }

    [Test]
    public async Task ABallThatTheUserHoldsStillIsNotThrown()
    {
        using Stage stage = new();
        Grab(stage);
        Move(stage: stage, x: 240.0, y: 160.0);
        Move(stage: stage, x: 250.0, y: 160.0);
        stage.Advance(5.0);
        stage.GrabScene.Release();
        stage.Advance(0.05);

        await Assert.That(Math.Abs(Position(stage).X - 250.0)).IsLessThan(Tolerance);
    }

    [Test]
    [Arguments(360.0, 330.0)]
    [Arguments(500.0, 150.0)]
    [Arguments(-10.0, 150.0)]
    [Arguments(360.0, -10.0)]
    [Arguments(500.0, 330.0)]
    public async Task ABallThatIsThrownAtABoundStaysInTheBox(double x, double y)
    {
        using Stage stage = new();
        (double startX, double startY) = Position(stage);
        Grab(stage);
        Move(stage: stage, x: (startX + x) / 2.0, y: (startY + y) / 2.0);
        Move(stage: stage, x: x, y: y);
        stage.GrabScene.Release();

        await Assert.That(stage.LargestDistanceOutside(scene: stage.GrabScene, seconds: 10.0)).IsLessThan(0.01);
    }

    [Test]
    public async Task ABallThatIsLetGoOnTheFloorStaysThere()
    {
        using Stage stage = new();
        double floor = stage.GrabScene.Height - stage.GrabScene.Balls[Held].Radius;
        Grab(stage);
        Move(stage: stage, x: 240.0, y: stage.GrabScene.Height);
        stage.Advance(1.0);
        stage.GrabScene.Release();
        stage.Advance(5.0);

        await Assert.That(Position(stage)).IsEqualTo((240.0, floor));

        // The ball is now at rest, and a click on it must not move it.
        Grab(stage);
        stage.GrabScene.Release();
        stage.Advance(5.0);

        await Assert.That(Position(stage)).IsEqualTo((240.0, floor));
    }

    /// <summary>
    ///     The ball is so near to the floor that gravity brings it there in less than
    ///     the minimum time between two bounces.
    /// </summary>
    [Test]
    public async Task ABallThatIsLetGoAlmostAtTheFloorStaysInTheBox()
    {
        using Stage stage = new();
        double floor = stage.GrabScene.Height - stage.GrabScene.Balls[Held].Radius;
        Grab(stage);
        Move(stage: stage, x: 240.0, y: floor - 1e-12);
        stage.Advance(1.0);
        stage.GrabScene.Release();

        await Assert.That(stage.LargestDistanceOutside(scene: stage.GrabScene, seconds: 5.0)).IsLessThan(0.01);
    }

    /// <summary>
    ///     The pointer is below the floor and goes up slowly, thus the flight starts on
    ///     the floor and goes into the box. A reflection of that flight at its start
    ///     sends the ball out, because this damping gives it a speed above the rest
    ///     speed.
    /// </summary>
    [Test]
    public async Task ABallThatStartsSlowlyFromTheFloorStaysInTheBox()
    {
        using Stage stage = new();
        stage.ViewModel.DampingEnabled.Value = true;
        stage.ViewModel.Damping.Value = 1.1;
        double height = stage.GrabScene.Height;
        Grab(stage);
        Move(stage: stage, x: 240.0, y: height + 10.0);
        Move(stage: stage, x: 240.0, y: height + 9.76);
        stage.GrabScene.Release();

        await Assert.That(stage.LargestDistanceOutside(scene: stage.GrabScene, seconds: 5.0)).IsLessThan(0.01);
    }

    private static (double X, double Y) Position(Stage stage) => stage.GrabScene.SamplePositions()[Held];

    private static void Grab(Stage stage)
    {
        (double x, double y) = Position(stage);
        stage.GrabScene.Grab(x: x, y: y);
    }

    private static void Move(Stage stage, double x, double y)
    {
        stage.Advance(0.01);
        stage.GrabScene.MoveTo(x: x, y: y);
    }
}
