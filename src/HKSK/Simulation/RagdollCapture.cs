using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Body +1B0. Centers are in Havok world units. The last vector
/// is the center of mass in the body's local frame.</summary>
public readonly record struct SweptBody(Vector3 Start, float BaseTime, Vector3 End, float InverseDelta,
    Quaternion From, Quaternion To, Vector3 LocalCenter)
{
    /// <summary>B9A9C0 hard keyframe. The target is a body origin in
    /// Havok units. Use the end of the sweep and the new step's inverse
    /// delta, not the current interpolated origin or the sweep duration.</summary>
    public (Vector3 Linear, Vector3 Angular) Keyframe(Vector3 origin, Quaternion rotation, float inverseStep)
    {
        var linear = (Rotate(LocalCenter, rotation) + origin - End) * inverseStep;
        return (linear, Angular(To, rotation, inverseStep));
    }

    internal static Vector3 Angular(Quaternion from, Quaternion rotation, float inverseStep)
    {
        Vector3 u = new(from.X, from.Y, from.Z), v = new(rotation.X, rotation.Y, rotation.Z);
        var q = MotionClip.Unit(new(Cross(u, v) - u * rotation.W + v * from.W, MotionClip.Dot4(from, rotation)));
        Vector3 axis = new(q.X, q.Y, q.Z);
        float square = Dot(axis, axis);
        if (MathF.Sqrt(square) <= 1.1920928955078125e-7f) return Vector3.Zero;
        axis *= ReciprocalRoot(square);
        if (q.W < 0) axis = -axis;
        float angle = 2 * (float)Math.Acos(Math.Min(Math.Abs(q.W), 1));
        return axis * (angle * inverseStep);
    }

    /// <summary>C02200 extrapolates outside the step without changing quaternion signs.</summary>
    public Matrix4x4 Sample(float time)
    {
        float t = (time - BaseTime) * InverseDelta;
        return Frame(t,From * (1-t) + To * t);
    }

    /// <summary>C023C0: predictive collision interpolates through a
    /// refined midpoint, unlike the single blend used for capture.</summary>
    public Matrix4x4 SampleCollision(float time, float offset = 0)
    {
        // C02580 adds the substep offset after cancelling the base time.
        float t = ((time - BaseTime) + offset) * InverseDelta;
        return Frame(t,CollisionBlend(t));
    }

    // C02BD0 shortens the sweep before B8A530 advances its end again.
    // Unlike C023C0, it clamps the fraction away from zero.
    internal SweptBody Shorten(float time, out float fraction)
    {
        float t = Math.Max((time-BaseTime)*InverseDelta,1.1920929e-7f);
        fraction = t;
        return this with { End = Start*(1-t)+End*t, InverseDelta = InverseDelta/t,
            To = Normalize(CollisionBlend(t)) };
    }

    internal Matrix4x4 EndFrame()
    {
        var m = ControllerRotation.Basis(To);
        m.Translation = End - MovementArbiter.Rotate(LocalCenter,m);
        return m;
    }

    private Quaternion CollisionBlend(float t)
    {
        var mid = From + To;
        float square = Square(mid), scale = .75f - square*.125f;
        mid *= (1.5f - square*.5f*scale*scale)*scale;
        float f = t < .5f ? t*2 : t*2-1;
        return t < .5f ? From*(1-f) + mid*f : mid*(1-f) + To*f;
    }

    private static float Square(Quaternion q) => (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);

    private static Quaternion Normalize(Quaternion q)
    {
        float square = Square(q);
        if (!float.IsFinite(square)) throw new InvalidDataException("Invalid swept body rotation.");
        return square == 0 ? default : q * ReciprocalRoot(square);
    }

    private Matrix4x4 Frame(float t, Quaternion q)
    {
        var m = ControllerRotation.Basis(Normalize(q));
        m.Translation = Start * (1-t) + End * t - MovementArbiter.Rotate(LocalCenter, m);
        return m;
    }
}

public readonly record struct RagdollBodyFrame(Matrix4x4 Current, SweptBody? Sweep = null);

/// <summary>Ragdoll skeleton and body snapshots in Havok units. BoneToBody
/// maps skeleton indices to body slots; negative entries use reference locals.
/// Supply the first body's world time only for asynchronous capture.</summary>
public sealed record RagdollBodies(Skeleton Rig, int[] BoneToBody, RagdollBodyFrame?[] Bodies,
    float? WorldTime = null, int ModelMode = 0)
{
    private BoneTransform Read(int i, BoneTransform parent, float? time)
    {
        int slot = BoneToBody[i];
        if (slot >= Bodies.Length) throw new InvalidDataException("Ragdoll body index out of range.");
        if (slot < 0 || Bodies[slot] is not { } body) return Compose(parent, Rig.Bones[i].ReferencePose);
        var m = time is float t ? body.Sweep?.Sample(t) ??
            throw new InvalidDataException("Missing asynchronous body sweep.") : body.Current;
        ProxyStep.CheckFrame(m);
        var q = PoseMatcher.Frame(new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33));
        // BF2D40 multiplies leaf to root, even for an independently mapped body.
        var scale = Vector3.One;
        for (int j = i; j >= 0; j = Rig.Bones[j].ParentIndex) scale *= Rig.Bones[j].ReferencePose.Scale;
        return new(m.Translation, q, scale);
    }

    /// <summary>ACA000. Character is the absolute graph frame in game units.</summary>
    public RagdollCapture Capture(BoneTransform character)
    {
        if (Rig.Count == 0 || Rig.Count != BoneToBody.Length || Bodies.Length == 0 ||
            ModelMode is < 0 or > 4 || !float.IsFinite(character.Scale.X))
            throw new ArgumentException("Expected a mapped ragdoll and a valid character frame.");
        var raw = new BoneTransform[Rig.Count];
        var locals = new BoneTransform[Rig.Count];
        var world = new BoneTransform[Rig.Count];
        // Mode 4 always reads the current root (BF4DA0), even for a swept pose.
        if (Rig.Bones[0].ParentIndex != -1) throw new InvalidDataException("Missing ragdoll root.");
        var basis = ModelMode == 4 ? Game(Read(0, BoneTransform.Identity, null)) : character;
        basis = basis with { Scale = Vector3.One };
        float inverse = character.Scale.X > 0 ? 1 / character.Scale.X : 1;
        for (int i = 0; i < Rig.Count; i++)
        {
            int p = Rig.Bones[i].ParentIndex;
            if (p < -1 || p >= i) throw new InvalidDataException("Expected parent-first ragdoll bones.");
            raw[i] = Read(i, p < 0 ? BoneTransform.Identity : raw[p], WorldTime);
            var local = Relative(p < 0 ? basis : Game(raw[p]), Game(raw[i]));
            locals[i] = local with { Translation = local.Translation * inverse };
            world[i] = Compose(p < 0 ? basis : world[p], locals[i]);
        }
        return new(raw, basis, locals, world);

        static BoneTransform Game(BoneTransform t) => t with { Translation = t.Translation * CharacterJump.ToGame };
    }
}

/// <summary>Raw physics pose, unit-scale reference frame, scale-adjusted
/// local pose and final driver +90 world cache in game units.</summary>
public sealed record RagdollCapture(BoneTransform[] Raw, BoneTransform Basis, BoneTransform[] Locals,
    BoneTransform[] World);

/// <summary>Driver bytes +C7..+CB, retained between registration passes.</summary>
public readonly record struct RagdollDriveState(bool Powered, bool Rigid, byte PreviousRigid, bool PoseUsed,
    bool AllKeyframed)
{
    /// <summary>AC6F60. Null bodies mean no instance. When Capture is null
    /// keep the previous cache. An absent instance also retains the flags.</summary>
    public (RagdollDriveState Next, RagdollCapture? Capture) Prepare(RagdollBodies? bodies,
        BoneTransform character, bool hasCache)
    {
        if (bodies == null) return (this, null);
        return (new(false, false, PreviousRigid, false, false),
            hasCache && (Powered || Rigid) ? bodies.Capture(character) : null);
    }
}
