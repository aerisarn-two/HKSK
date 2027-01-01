namespace HKSK.Simulation;

/// <summary>Persistent motion used by serial integration and the type-3 sleep pass.
/// Radius is the motion radius at +C0, in Havok units.</summary>
public sealed class IslandMotion(FreeMotion motion, float radius)
{
    public FreeMotion Motion { get; set; } = motion;
    public float Radius { get; internal set; } = radius;

    // B869C0: compare with the peak of the longer history. On a tie
    // use the slow history, ignoring the upper selection and count bits.
    internal bool CanSleep()
    {
        var m = Motion;
        var reference = (m.Fast.Counter & 127) > (m.Slow.Counter & 127) ? m.Fast : m.Slow;
        float score = MotionReference.SpeedSquared(m.Linear,m.Angular,Radius);
        return .25f*score - .1f*.1f <= reference.Peak;
    }

    // C02DC0 uses a polynomial estimate for the midpoint and normalizes
    // only after interpolating in the selected half of the sweep.
    internal void Sleep(float time)
    {
        Motion = Motion with { Frame = Freeze(Motion.Frame,time), Linear = default, Angular = default };
    }

    // C02DC0 changes the frame only. Simple TOI handling retains the
    // velocities written by the preceding contact response.
    internal static RagdollBodyFrame Freeze(RagdollBodyFrame frame, float time)
    {
        var s = frame.Sweep!.Value;
        float start = Math.Max(time,s.BaseTime);
        float t = (start-s.BaseTime)*s.InverseDelta;
        var sum = s.From+s.To;
        float square = MotionClip.Dot4(sum,sum);
        float k = .75f-.125f*square;
        var middle = sum*((1.5f-.5f*square*k*k)*k);
        float u = t < .5f ? t*2 : t*2-1;
        var q = MotionClip.Unit(t < .5f ? s.From*(1-u)+middle*u : middle*(1-u)+s.To*u);
        var center = s.Start*(1-t)+s.End*t;
        var current = ControllerRotation.Basis(q);
        current.Translation = center-MovementArbiter.Rotate(s.LocalCenter,current);
        return new(current,new SweptBody(center,start,center,0,q,q,s.LocalCenter));
    }

    // B5EBAA: the fast counter compares the low two phase bits,
    // the slow counter compares the entire byte, including phase 255.
    internal void Wake(PhysicsSelection selection)
    {
        var m = Motion;
        var sweep = m.Frame.Sweep!.Value with { BaseTime = 0, InverseDelta = 0 };
        Motion = ResetCounters(m,selection) with { Frame = new(m.Frame.Current,sweep) };
    }

    // B4B028 also resets a single writer before the island wakes,
    // without touching its sweep or the other bodies.
    internal static FreeMotion ResetCounters(FreeMotion m, PhysicsSelection selection)
    {
        int fast = (selection.Phase&3) < (m.Phase&3) ? ~selection.Fast : selection.Fast;
        int slow = selection.Phase < m.Phase ? ~selection.Slow : selection.Slow;
        return m with
        {
            Fast = m.Fast with { Counter = (ushort)((fast&3)<<14) },
            Slow = m.Slow with { Counter = (ushort)((slow&3)<<14) }
        };
    }
}

/// <summary>World step start, current solver selection and stable body
/// records. Changed observes the world notification before wake promotion.</summary>
public readonly record struct IslandActivity<T>(float Time, PhysicsSelection Selection,
    Func<T,IslandMotion> Motion, Action<RigidIsland<T>>? Changed = null) where T : class;
