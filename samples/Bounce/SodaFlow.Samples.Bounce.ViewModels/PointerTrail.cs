namespace SodaFlow.Samples.Bounce.ViewModels;

/// <summary>
///     The last two positions of the pointer in one grab, and their times.
/// </summary>
/// <remarks>
///     This is sufficient to give the speed of the pointer at the release, and
///     that speed makes a correct throw. There are two samples and not one,
///     because a velocity needs a difference.
///     There are not more samples, because a longer window gives a lower speed
///     than the true speed of a fast move.
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
internal readonly record struct PointerTrail
{
    /// <summary>
    ///     The time without a move after which the pointer is still. A pointer that
    ///     does not move sends nothing, thus only the time shows that it stopped.
    /// </summary>
    private const double StillAfter = 0.1;

    private PointerTrail(
        bool hasPrevious,
        double previousTime,
        double previousX,
        double previousY,
        double time,
        double x,
        double y)
    {
        this.HasPrevious = hasPrevious;
        this.PreviousTime = previousTime;
        this.PreviousX = previousX;
        this.PreviousY = previousY;
        this.Time = time;
        this.X = x;
        this.Y = y;
    }

    public static PointerTrail Empty => default;

    private bool HasPrevious { get; }

    private double PreviousTime { get; }

    private double PreviousX { get; }

    private double PreviousY { get; }

    private double Time { get; }

    public double X { get; }

    public double Y { get; }

    /// <summary>
    ///     The horizontal speed at <paramref name="time" />, in units per second. It is
    ///     the speed across the last interval, or zero when the pointer is still.
    /// </summary>
    public double VelocityXAt(double time) => this.VelocityAt(time: time, delta: this.X - this.PreviousX);

    /// <summary>
    ///     The vertical speed at <paramref name="time" />, in units per second. It is
    ///     the speed across the last interval, or zero when the pointer is still.
    /// </summary>
    public double VelocityYAt(double time) => this.VelocityAt(time: time, delta: this.Y - this.PreviousY);

    /// <summary>The trail at the start of a grab. It has one position, thus it has no speed.</summary>
    public static PointerTrail StartingAt(double time, double x, double y) =>
        new(
            hasPrevious: false,
            previousTime: 0.0,
            previousX: 0.0,
            previousY: 0.0,
            time: time,
            x: x,
            y: y);

    public PointerTrail Add(double time, double x, double y) =>
        new(
            hasPrevious: true,
            previousTime: this.Time,
            previousX: this.X,
            previousY: this.Y,
            time: time,
            x: x,
            y: y);

    private double VelocityAt(double time, double delta)
    {
        double dt = this.Time - this.PreviousTime;

        // A pointer that is still, that has one position, or that has two positions at the same
        // instant has no usable speed. A release then lets the ball fall.
        return !this.HasPrevious || dt <= 0.0 || time - this.Time > StillAfter ? 0.0 : delta / dt;
    }
}
