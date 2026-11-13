namespace LocalResourceLibrary.Clothesline;

internal enum RevealPhase { Hidden, Peek, Opening, Open, Closing }

// Time is supplied by the caller so hover boundaries and interruptions are deterministic.
internal sealed class ShelfReveal
{
    internal RevealPhase Phase { get; private set; }
    internal double Height => Math.Clamp(height.Value, 3, 238);
    internal double Contents => Math.Clamp(contents.Value, 0, 1);
    internal bool Interactive => Phase == RevealPhase.Open;
    internal bool Moving => height.Moving || contents.Moving;
    private readonly MotionTween height = new(3), contents = new(0);
    private double? entered;

    internal void Hover(bool inside, double now)
    {
        if (Phase is RevealPhase.Open or RevealPhase.Opening) return;
        if (!inside)
        {
            entered = null;
            if (Phase == RevealPhase.Peek) Close(now);
            return;
        }
        if (Phase == RevealPhase.Closing && Contents > .001) { Open(now); return; }
        if (Phase != RevealPhase.Peek)
        {
            entered = now;
            Phase = RevealPhase.Peek;
            height.To(32, now, .16); contents.To(0, now, .16);
        }
        if (entered.HasValue && now - entered.Value >= .750) Open(now);
    }

    internal void Open(double now)
    {
        if (Phase is RevealPhase.Open or RevealPhase.Opening) return;
        entered = null;
        Phase = RevealPhase.Opening;
        height.To(238, now, .28); contents.To(1, now, .28);
    }

    internal void Close(double now)
    {
        entered = null;
        if (Phase is RevealPhase.Hidden or RevealPhase.Closing) return;
        Phase = RevealPhase.Closing;
        height.To(3, now, .21); contents.To(0, now, .21);
    }

    internal void Advance(double now)
    {
        height.Advance(now); contents.Advance(now);
        if (!Moving && Phase == RevealPhase.Opening) Phase = RevealPhase.Open;
        if (!Moving && Phase == RevealPhase.Closing) Phase = RevealPhase.Hidden;
    }

    internal void Reset()
    {
        entered = null; Phase = RevealPhase.Hidden;
        height.Reset(3); contents.Reset(0);
    }
}

// Hermite transitions preserve velocity when a reveal is reversed mid-flight.
internal sealed class MotionTween(double initial)
{
    internal double Value { get; private set; } = initial;
    internal double Velocity { get; private set; }
    internal bool Moving { get; private set; }
    private double start, from, velocity, target, duration;
    internal void Reset(double value) { Value = value; Velocity = 0; Moving = false; }
    internal void To(double value, double now, double seconds)
    {
        Advance(now);
        from = Value; velocity = Velocity; target = value; start = now; duration = seconds; Moving = true;
    }
    internal void Advance(double now)
    {
        if (!Moving) return;
        var t = Math.Clamp((now - start) / duration, 0, 1);
        var t2 = t * t; var t3 = t2 * t;
        Value = (2 * t3 - 3 * t2 + 1) * from + (t3 - 2 * t2 + t) * duration * velocity + (-2 * t3 + 3 * t2) * target;
        Velocity = ((6 * t2 - 6 * t) * from + (3 * t2 - 4 * t + 1) * duration * velocity + (-6 * t2 + 6 * t) * target) / duration;
        if (t >= 1) { Value = target; Velocity = 0; Moving = false; }
    }
}

internal sealed class MotionSpring(double value = 0)
{
    internal double Value = value, Velocity, Target = value;
    internal bool Moving => Math.Abs(Value - Target) > .015 || Math.Abs(Velocity) > .05;
    internal void Step(double dt, double stiffness = 180, double damping = 20)
    {
        Velocity += ((Target - Value) * stiffness - Velocity * damping) * dt;
        Value += Velocity * dt;
        if (!Moving) { Value = Target; Velocity = 0; }
    }
}

// Fixed-end transverse string. Equal visual loads represent the visible cards, not bytes on disk.
internal sealed class RopeMotion
{
    internal const int Count = 25;
    internal const double StepSeconds = 1d / 240;
    private const double Tension = 5000, Damping = 10, Gravity = 1250;
    private readonly double[] y = new double[Count], velocity = new double[Count], force = new double[Count], rest = new double[Count];
    internal bool Moving { get; private set; }
    internal double At(double fraction)
    {
        var at = Math.Clamp(fraction, 0, 1) * (Count - 1);
        var index = Math.Min(Count - 2, (int)at);
        return y[index] + (y[index + 1] - y[index]) * (at - index);
    }
    internal RopeMotion() => SetLoads([], true);
    internal void SetLoads(IEnumerable<double> positions, bool settle)
    {
        Array.Fill(force, Gravity);
        foreach (var position in positions)
        {
            var at = Math.Clamp(position, .01, .99) * (Count - 1);
            var i = Math.Min(Count - 2, (int)at);
            force[i] += 2300 * (1 - (at - i)); force[i + 1] += 2300 * (at - i);
        }
        // Exact discrete equilibrium (Green's function of the fixed-end string).
        Array.Clear(rest);
        for (var i = 1; i < Count - 1; i++)
            for (var j = 1; j < Count - 1; j++)
                rest[i] += force[j] / Tension * Math.Min(i, j) * (Count - 1 - Math.Max(i, j)) / (Count - 1);
        if (settle) { Array.Copy(rest, y, Count); Array.Clear(velocity); Moving = false; }
        else Moving = true;
    }
    internal void Impulse(double fraction, double speed)
    {
        velocity[Math.Clamp((int)Math.Round(fraction * (Count - 1)), 1, Count - 2)] += speed;
        Moving = true;
    }
    internal void Step(double dt)
    {
        if (!Moving) return;
        for (var i = 1; i < Count - 1; i++)
            velocity[i] += (Tension * (y[i - 1] - 2 * y[i] + y[i + 1]) + force[i] - Damping * velocity[i]) * dt;
        for (var i = 1; i < Count - 1; i++) y[i] += velocity[i] * dt;
        Moving = Enumerable.Range(1, Count - 2).Any(i => Math.Abs(y[i] - rest[i]) > .015 || Math.Abs(velocity[i]) > .05);
        if (!Moving) { Array.Copy(rest, y, Count); Array.Clear(velocity); }
    }
}
