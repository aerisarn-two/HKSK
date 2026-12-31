using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public readonly record struct FootResult(float VerticalError, bool Hit, bool Planted);
public sealed record FootFrame(BoneTransform World, float Error, FootResult[] Legs)
{
    public Vector3 ErrorTranslation { get; init; }
    public Quaternion GroundRotation { get; init; } = Quaternion.Identity;
    public Vector3[] SupportHistory { get; init; } = [];
}

/// <summary>One activation of a dense, Z-up hkbFootIkModifier with independent legs.</summary>
public sealed class FootIk
{
    private const float Radians = MathF.PI / 180;
    private readonly Skeleton rig;
    private readonly hkbFootIkModifier node;
    private readonly FootAxes? axes;
    private readonly FootPlant[] plants;
    private readonly int[][] chains;
    private readonly Quaternion[] previous;
    private readonly FootResult[] last;
    private readonly GraphEvent[] signals;
    private readonly Vector3[] supports;
    private bool initialized;
    private bool sampled;
    private Vector3 errorTranslation;
    private float lastFraction;
    private float driverError;
    private readonly bool scene;
    private readonly Vector3[] driverNormals;

    public FootIk(Skeleton rig, hkbFootIkModifier node, FootAxes? axes = null)
        : this(rig, node, axes, null) { }

    internal FootIk(Skeleton rig, hkbFootIkModifier node, FootAxes? axes, Vector3[]? normals, float setupScale = 1,
        Vector3 driverTranslation = default)
    {
        scene = normals != null;
        this.rig = rig;
        this.node = node;
        this.axes = axes;
        errorTranslation = scene ? driverTranslation : Xyz(node.m_errorOutTranslation);
        int n = node.m_legs.Count;
        driverNormals = normals ?? [];
        if (n < 1 || rig.Bones.Where((b, i) =>
                b.ParentIndex >= i || b.ParentIndex < -1).Any())
            throw new NotSupportedException($"Expected independent legs and ordered bones on {node.m_name}.");
        var used = new HashSet<int>();
        plants = new FootPlant[n];
        chains = new int[n][];
        previous = new Quaternion[n];
        last = new FootResult[n];
        signals = node.m_legs.Select(l => LegEvent(l.m_ungroundedEvent, node.m_name)).ToArray();
        supports = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            var l = node.m_legs[i];
            int h = l.m_hipIndex, k = l.m_kneeIndex, a = l.m_ankleIndex;
            if (h < 0 || k <= h || a <= k || a >= rig.Count || l.m_isOriginalAnkleTransformMSSet)
                throw new NotSupportedException($"Invalid leg {i} on {node.m_name}.");
            List<int> chain = [];
            for (int p = a; p >= h; p = rig.Bones[p].ParentIndex) chain.Add(p);
            if (chain[^1] != h || !chain.Contains(k) || chain.Any(p => !used.Add(p)))
                throw new NotSupportedException($"Invalid or shared leg {i} on {node.m_name}.");
            chain.Reverse();
            chains[i] = chain.ToArray();
            // AD42B0 scales the solver at creation. Original ground, lateral
            // probes and AD2EFC's separate planted comparison stay unscaled.
            plants[i] = new(new(Xyz(l.m_footEndLS) * setupScale, Vector3.UnitZ, Vector3.UnitZ,
                node.m_originalGroundHeightMS, l.m_footPlantedAnkleHeightMS * setupScale,
                l.m_footRaisedAnkleHeightMS * setupScale, l.m_maxAnkleHeightMS * setupScale,
                l.m_minAnkleHeightMS * setupScale, node.m_raycastDistanceUp * setupScale,
                node.m_raycastDistanceDown * setupScale, node.m_lockFeetWhenPlanted));
        }
        foreach (var l in node.m_legs)
            for (int p = rig.Bones[l.m_hipIndex].ParentIndex; p >= 0; p = rig.Bones[p].ParentIndex)
                if (used.Contains(p)) throw new NotSupportedException("Expected independent foot chains.");
    }

    private static Vector3 Xyz(Vector4 v) => new(v.X, v.Y, v.Z);

    internal static GraphEvent LegEvent(hkbEventProperty? signal, string name)
    {
        if (signal == null) return new(-1);
        if (signal.m_id < -1) throw new NotSupportedException($"Invalid ungrounded event on {name}.");
        return new(signal.m_id, GraphEvents.Payload(signal));
    }

    public IEnumerable<int> UngroundedEvents() => UngroundedSignals().Select(e => e.EventId);

    /// <summary>B0B150 reads the previous generation on every update, in leg order.
    /// Event IDs are local to the owning graph; different legs can share an ID.</summary>
    public IEnumerable<GraphEvent> UngroundedSignals()
    {
        for (int i = 0; i < last.Length; i++)
            if (last[i] is { Planted: true, Hit: false } && signals[i].EventId >= 0)
                yield return signals[i];
    }

    /// <summary>Apply to a private local pose. Delta is the last update's mapped step.</summary>
    public FootFrame Generate(Span<BoneTransform> local, BoneTransform world, float delta,
        float offset, ReadOnlySpan<float> ankleLimits, Func<FootRay, FootRayHit?> cast, FootControlTrack? track = null,
        FootProbeScratch? scratch = null) =>
        Generate(local, world, delta, offset, ankleLimits, cast, track, scratch, false);

    internal FootFrame Generate(Span<BoneTransform> local, BoneTransform world, float delta,
        float offset, ReadOnlySpan<float> ankleLimits, Func<FootRay, FootRayHit?> cast, FootControlTrack? track,
        FootProbeScratch? scratch, bool suppressSceneFeedback)
    {
        if (world.Scale != Vector3.One || local.Length != rig.Count || ankleLimits.Length != plants.Length)
            throw new NotSupportedException("Expected rigid world, dense pose and one angle limit per foot.");
        var g = node.m_gains;
        // B0BA19: a partial track only enables the probes while its fraction rises.
        float fraction = node.m_useTrackData ? 0 : 1;
        if (node.m_useTrackData && track is { Fraction: > 0 })
        {
            var v = track.Gains;
            if (v.Length != 12) throw new NotSupportedException("Expected twelve foot gains.");
            fraction = track.Fraction;
            g = new()
            {
                m_onOffGain = v[0], m_groundAscendingGain = v[1], m_groundDescendingGain = v[2],
                m_footPlantedGain = v[3], m_footRaisedGain = v[4], m_footUnlockGain = v[5],
                m_worldFromModelFeedbackGain = v[6], m_errorUpDownBias = v[7],
                m_alignWorldFromModelGain = v[8], m_hipOrientationGain = v[9], m_maxKneeAngleDifference = v[10],
                m_ankleOrientationGain = v[11]
            };
        }
        // AD25AC also probes a steady positive partial fraction.
        bool enabled = scene ? fraction > 0 && fraction >= lastFraction : fraction == 1 || fraction > lastFraction;
        lastFraction = fraction;
        float Gain(float v) => !scene && v == 1 ? 1 : Math.Clamp(v * delta * 30, 0, 1);
        var gains = new FootGains(Gain(g.m_onOffGain), Gain(g.m_groundAscendingGain), Gain(g.m_groundDescendingGain),
            Gain(g.m_footPlantedGain), Gain(g.m_footRaisedGain), Gain(g.m_footUnlockGain));
        float bias = g.m_errorUpDownBias;
        float Error() => (1 - bias) * last.Max(l => l.VerticalError) + bias * last.Min(l => l.VerticalError);
        float error = Error();
        var up = node.m_useCharacterUpVector ? Rotate(Vector3.UnitZ, world.Rotation) : Vector3.UnitZ;
        float alignment = Gain(g.m_alignWorldFromModelGain);
        float feedback = Gain(g.m_worldFromModelFeedbackGain);
        if (feedback > 0 && !suppressSceneFeedback)
        {
            // AD2B63 consumes the previous solve's already weighted error.
            errorTranslation = up * (scene ? driverError : error * feedback);
            world = world with { Translation = world.Translation + errorTranslation };
        }
        local[0] = local[0] with { Translation = local[0].Translation + Rotate(up, Quaternion.Conjugate(world.Rotation)) * offset };
        var correction = Quaternion.Identity;
        if (alignment > 0 && plants.Length > (scene ? 1 : 2) && sampled)
        {
            correction = FootAlignment.Correction(world, up, supports, alignment, node, axes, cast, scratch, driverNormals);
            if (correction != Quaternion.Identity)
                world = world with { Rotation = Multiply(correction, world.Rotation) };
            if (node.m_useCharacterUpVector) up = Rotate(Vector3.UnitZ, world.Rotation);
        }
        var model = new BoneTransform[local.Length];
        BoneTransform Compose(int i, BoneTransform b)
        {
            int parent = rig.Bones[i].ParentIndex;
            if (!(b.Scale.X > 0 && b.Scale.Y > 0 && b.Scale.Z > 0))
                throw new NotSupportedException("Expected positive local bone scales.");
            return parent < 0 ? b : new(model[parent].Translation + Rotate(b.Translation, model[parent].Rotation),
                Multiply(model[parent].Rotation, b.Rotation), model[parent].Scale * b.Scale);
        }
        for (int i = 0; i < model.Length; i++) model[i] = Compose(i, local[i]);
        var hipCorrection = HipCorrection(world.Rotation, up, Gain(g.m_hipOrientationGain));
        for (int i = 0; i < plants.Length; i++)
        {
            var l = node.m_legs[i];
            int h = l.m_hipIndex, k = l.m_kneeIndex, a = l.m_ankleIndex;
            var animated = model[a];
            if (hipCorrection is { } tilt)
            {
                var axis = Rotate(tilt.Axis, Quaternion.Conjugate(Multiply(world.Rotation, model[h].Rotation)));
                var rotation = new Quaternion(axis * (float)Math.Sin(tilt.Half), (float)Math.Cos(tilt.Half));
                local[h] = local[h] with { Rotation = Multiply(local[h].Rotation, rotation) };
                foreach (int p in chains[i]) model[p] = Compose(p, local[p]);
            }
            var leg = new FootLeg(model[h], model[k], model[a]);
            plants[i].Offset(offset);
            FootTarget target;
            try
            {
                target = plants[i].Step(world, animated, model[a], gains, enabled, node.m_collisionFilterInfo, cast, up);
            }
            finally { plants[i].Offset(-offset); }
            if (scene) driverNormals[i] = target.WorldNormal;
            last[i] = new(target.Hit ? target.VerticalError + offset : 0, target.Hit,
                animated.Translation.Z < l.m_footPlantedAnkleHeightMS);
            if (target.Position.HasValue)
            {
                // 57005 rotates the knee in model space. Rebuild through every
                // intermediate link before computing the end point used by 57009.
                var bent = leg.Bend(target, Xyz(l.m_kneeAxisLS),
                    (float)Math.Cos(l.m_maxKneeAngleDegrees * Radians), (float)Math.Cos(l.m_minKneeAngleDegrees * Radians),
                    scene ? g.m_maxKneeAngleDifference : 0);
                model[k] = model[k] with { Rotation = bent };
                foreach (int p in chains[i]) if (p > k) model[p] = Compose(p, local[p]);
                local[k] = Relative(model[rig.Bones[k].ParentIndex], model[k]);
                model[h] = model[h] with { Rotation = leg.AimHip(target, model[a].Translation) };
                int parent = rig.Bones[h].ParentIndex;
                local[h] = parent < 0 ? model[h] : Relative(model[parent], model[h]);
                foreach (int p in chains[i]) if (p > h) model[p] = Compose(p, local[p]);
                local[a] = Relative(model[rig.Bones[a].ParentIndex], model[a] with { Rotation = target.Rotation });
            }
            if (alignment > 0)
            {
                // B0C25F records the solved horizontal position and the raw
                // ground height, before local ankle interpolation or limiting.
                var point = world.Translation + Rotate(model[a].Translation, world.Rotation);
                supports[i] = point - up * Dot(point, up) + up * (Dot(world.Translation, up) + last[i].VerticalError);
                sampled = true;
            }
            var q = local[a].Rotation;
            if (initialized)
            {
                var filtered = Slerp(previous[i], q, Gain(g.m_ankleOrientationGain));
                var diff = filtered - previous[i];
                // AD325A compares XYZ only and skips the write on small differences.
                if (!scene || Math.Abs(diff.X) > .75f || Math.Abs(diff.Y) > .75f || Math.Abs(diff.Z) > .75f)
                    q = filtered;
            }
            previous[i] = Limit(q, rig.Bones[a].ReferencePose.Rotation, ankleLimits[i], scene);
            local[a] = local[a] with { Rotation = previous[i] };
        }
        initialized = true;
        if (scene) error = driverError = Error() * feedback;
        return new(world, error, last.ToArray())
        {
            ErrorTranslation = errorTranslation, GroundRotation = correction,
            SupportHistory = sampled ? supports.ToArray() : []
        };
    }

    // B0D600 runs after saving the authored ankles and before the first probe.
    private static (Vector3 Axis, float Half)? HipCorrection(Quaternion world, Vector3 up, float gain)
    {
        if (gain <= 0) return null;
        var from = Rotate(Vector3.UnitZ, world);
        from *= ReciprocalRoot(Dot(from, from));
        var diff = Vector3.Abs(from - up);
        if (diff.X <= .001f && diff.Y <= .001f && diff.Z <= .001f) return null;
        var rotation = Align(from, up);
        var axis = new Vector3(rotation.X, rotation.Y, rotation.Z);
        float length = Dot(axis, axis);
        if (MathF.Sqrt(length) <= 1.1920929e-7f) return null;
        axis *= ReciprocalRoot(length);
        float angle = 2 * (float)Math.Acos(Math.Min(Math.Abs(rotation.W), 1));
        return (rotation.W < 0 ? -axis : axis, angle * gain * .5f);
    }

    private static float Dot4(Quaternion a, Quaternion b) =>
        (a.X*b.X + a.Z*b.Z) + (a.Y*b.Y + a.W*b.W);

    private static Quaternion Slerp(Quaternion a, Quaternion b, float t)
    {
        float dot = Dot4(a, b);
        float sign = dot < 0 ? -1 : 1;
        dot = Math.Abs(dot);
        if (dot >= .999f) return MotionClip.Unit(a * (1-t) + b * (sign*t));
        float angle = (float)Math.Acos(dot), part = angle*t;
        float inv = 1 / MathF.Sqrt(1 - dot*dot);
        return MotionClip.Unit(a * ((float)Math.Sin(angle-part)*inv) + b * ((float)Math.Sin(part)*inv*sign));
    }

    private static Quaternion Limit(Quaternion q, Quaternion reference, float degrees, bool scene)
    {
        float w = Dot4(q, reference);
        float angle = degrees * Radians;
        // AD7100 uses the shortest angle even with a negative quaternion dot.
        if (2 * (float)Math.Acos(Math.Clamp(scene ? Math.Abs(w) : w, -1, 1)) <= angle) return q;
        var x = new Vector3(q.X, q.Y, q.Z);
        var y = new Vector3(reference.X, reference.Y, reference.Z);
        var axis = Cross(x, y) + x * reference.W - y * q.W;
        float square = Dot(axis, axis);
        if (MathF.Sqrt(square) <= 1.1920929e-7f) return q;
        axis *= ReciprocalRoot(square);
        if (w < 0) axis = -axis;
        var limit = new Quaternion(axis * (float)Math.Sin(angle*.5f), (float)Math.Cos(angle*.5f));
        return Multiply(reference, limit);
    }
}
