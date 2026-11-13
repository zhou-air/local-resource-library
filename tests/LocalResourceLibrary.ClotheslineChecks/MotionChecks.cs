using LocalResourceLibrary.Clothesline;

namespace LocalResourceLibrary.ClotheslineChecks;

internal static partial class Program
{
    private static void RevealTiming()
    {
        var reveal = new ShelfReveal();
        reveal.Hover(true, 0);
        Assert(reveal.Phase == RevealPhase.Peek && !reveal.Interactive, "hover starts peek in the same call");
        reveal.Advance(.08);
        Assert(reveal.Height > 3 && reveal.Height < 32 && reveal.Contents == 0, "rope-only preview animates immediately");
        reveal.Advance(.2);
        Assert(reveal.Height == 32 && !reveal.Interactive, "peek stops at 32 DIP without controls");
        reveal.Hover(true, .749);
        Assert(reveal.Phase == RevealPhase.Peek, "749ms never opens");
        reveal.Hover(true, .750);
        Assert(reveal.Phase == RevealPhase.Opening && !reveal.Interactive, "750ms begins opening without enabling controls");
        reveal.Advance(1.02);
        Assert(!reveal.Interactive, "controls remain disabled during opening");
        reveal.Advance(1.031);
        Assert(reveal.Interactive && reveal.Height == 238 && reveal.Contents == 1, "completed opening enables controls");
    }

    private static void RevealCancellation()
    {
        var reveal = new ShelfReveal();
        reveal.Hover(true, 0); reveal.Advance(.2); reveal.Hover(false, .7);
        Assert(reveal.Phase == RevealPhase.Closing, "leaving immediately starts withdrawal");
        reveal.Hover(true, .72); reveal.Advance(.9); reveal.Hover(true, 1.469);
        Assert(reveal.Phase == RevealPhase.Peek, "re-entry does not inherit previous dwell");
        reveal.Hover(true, 1.471);
        Assert(reveal.Phase == RevealPhase.Opening, "new continuous dwell completes");
        reveal.Reset(); reveal.Hover(true, 4); reveal.Open(4.01);
        Assert(reveal.Phase == RevealPhase.Opening, "valid drag/manual reveal bypasses peek delay");
        reveal.Advance(4.3); reveal.Close(4.31); reveal.Advance(4.4); reveal.Hover(true, 4.4); reveal.Advance(4.7);
        Assert(reveal.Interactive, "closing can reverse to full reveal");
        reveal.Reset();
        Assert(reveal.Phase == RevealPhase.Hidden && reveal.Height == 3 && !reveal.Moving, "fullscreen reset removes stale animation and dwell");
        reveal.Hover(true, 10); reveal.Advance(10.1); reveal.Hover(false, 10.1); reveal.Advance(10.32);
        Assert(reveal.Phase == RevealPhase.Hidden, "brief pass never opens controls");
    }

    private static void RevealContinuity()
    {
        var tween = new MotionTween(3);
        tween.To(238, 0, .28); tween.Advance(.12);
        var position = tween.Value; var velocity = tween.Velocity;
        tween.To(3, .12, .21);
        Assert(Math.Abs(tween.Value - position) < 1e-8 && Math.Abs(tween.Velocity - velocity) < 1e-8, "reversal preserves both position and velocity");
        tween.Advance(.12001);
        Assert(Math.Abs((tween.Value - position) / .00001 - velocity) < 2, "next sample continues the previous trajectory");
        tween.Advance(10);
        Assert(tween.Value == 3 && !tween.Moving && tween.Velocity == 0, "long pause lands exactly on target");
    }

    private static void Settle(RopeMotion rope, double seconds = 2)
    {
        for (var i = 0; i < seconds / RopeMotion.StepSeconds; i++) rope.Step(RopeMotion.StepSeconds);
    }

    private static void RopeLoads()
    {
        var rope = new RopeMotion();
        var empty = rope.At(.5);
        rope.SetLoads([.5], false);
        Assert(rope.At(.5) == empty, "mount preserves current position instead of jumping");
        rope.Impulse(.5, 180);
        var peak = empty;
        for (var i = 0; i < 480; i++) { rope.Step(RopeMotion.StepSeconds); peak = Math.Max(peak, rope.At(.5)); }
        var loaded = rope.At(.5);
        Assert(loaded > empty + 1 && !rope.Moving, "weight lowers rope and settles");
        Assert(peak > loaded + .3 && peak < empty + 5, "mount has a perceptible but bounded rebound beyond equilibrium");
        rope.SetLoads([], false); rope.Impulse(.5, -180); rope.Step(RopeMotion.StepSeconds);
        Assert(rope.At(.5) < loaded, "unmount immediately accelerates upward");
        var trough = loaded;
        for (var i = 0; i < 480; i++) { rope.Step(RopeMotion.StepSeconds); trough = Math.Min(trough, rope.At(.5)); }
        Assert(trough < empty - .3 && trough > empty - 2, "release rebounds slightly above the unloaded baseline");
        Assert(Math.Abs(rope.At(.5) - empty) < .02 && !rope.Moving, "unloaded rope returns to baseline");
        rope.Impulse(.5, 60);
        Settle(rope, .1);
        Assert(Math.Abs(rope.At(.25) - empty * .75) > .005, "local disturbance propagates along rope");
        Settle(rope);
        Assert(!rope.Moving, "impulse decays to idle");
    }

    private static void RopeStability()
    {
        var rope = new RopeMotion();
        var positions = Enumerable.Range(1, 12).Select(i => i / 13d).ToArray();
        rope.SetLoads(positions, false);
        for (var i = 0; i < 720; i++)
        {
            rope.Step(RopeMotion.StepSeconds);
            Assert(double.IsFinite(rope.At(.5)) && rope.At(.5) is > -5 and < 65, "batch load remains bounded");
            Assert(rope.At(0) == 0 && rope.At(1) == 0, "anchors stay fixed");
        }
        Assert(!rope.Moving, "batch load reaches idle");
        var settled = rope.At(.5);
        rope.SetLoads(positions, false); rope.Step(RopeMotion.StepSeconds);
        Assert(Math.Abs(rope.At(.5) - settled) < .001 && !rope.Moving, "same metadata refresh injects no movement");
        rope.SetLoads([], true);
        Assert(!rope.Moving && rope.At(.5) < settled, "hidden synchronization settles without replay");
    }
}
