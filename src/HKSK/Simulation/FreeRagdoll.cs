using System.Numerics;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Persistent bodies in skeleton order, shared by constrained
/// and free islands. Drives run on every callback, including zero steps.</summary>
public abstract class RagdollIsland
{
    private protected readonly FreeMotionSettings[] settings;
    private protected readonly FreeMotion[] motions;
    private protected readonly HierarchyBody[] bodies;

    public ReadOnlySpan<HierarchyBody> Bodies => bodies;
    public ReadOnlySpan<FreeMotion> Motions => motions;

    private protected RagdollIsland(ReadOnlySpan<FreeMotionSettings> settings, ReadOnlySpan<FreeMotion> initial, MotionType type)
    {
        if (settings.IsEmpty || initial.Length != settings.Length)
            throw new ArgumentException("Expected motion settings and initial states for each body.");
        this.settings = settings.ToArray();
        motions = initial.ToArray();
        bodies = new HierarchyBody[initial.Length];
        for (int i = 0; i < initial.Length; i++)
        {
            if (settings[i].Type != type || initial[i].Phase != 255 && (type != MotionType.MOTION_BOX_INERTIA || initial[i].Phase > 15))
                throw new NotSupportedException($"Expected type {type} bodies with verified deactivation phases.");
            bodies[i] = initial[i].Body;
        }
    }

    /// <summary>After Drive, even on a zero substep. Placement precedes
    /// velocity writes and collapses the angular sweep. Handle each
    /// placement in body order before the next transform is written.</summary>
    public void Apply(RagdollDriveFrame drive, Action<int>? moved = null)
    {
        if (drive.Rigid?.Hard is { Commands.Length: > 0 })
            throw new NotSupportedException("Hard overrides require motion type changes.");
        if (drive.Reactivation is { } start)
        {
            if (start.Frames.Length != motions.Length || start.Bodies.Length != bodies.Length)
                throw new ArgumentException("Placement does not match the island.");
            for (int i = 0; i < motions.Length; i++)
            {
                motions[i] = motions[i] with { Frame = start.Frames[i], Delta = default };
                bodies[i] = motions[i].Body;
                moved?.Invoke(i);
                bodies[i] = start.Bodies[i];
                motions[i] = motions[i] with { Linear = bodies[i].Motion.Linear, Angular = bodies[i].Motion.Angular };
            }
        }
        drive.Rigid?.ApplyVelocities(bodies);
        for (int i = 0; i < motions.Length; i++)
            motions[i] = motions[i] with { Linear = bodies[i].Motion.Linear, Angular = bodies[i].Motion.Angular };
    }

    /// <summary>After all Before callbacks, once per positive interval.</summary>
    public abstract void Advance(PhysicsSubstep step, Vector3 gravity);

    /// <summary>Use fresh snapshots for both registration and publication.
    /// Pass null for synchronous capture.</summary>
    public RagdollBodies Snapshot(RagdollBodies rig, float? time)
    {
        if (rig.Rig.Count != motions.Length || !rig.BoneToBody.SequenceEqual(Enumerable.Range(0, motions.Length)))
            throw new ArgumentException("Expected one body per bone in skeleton order.");
        return rig with { Bodies = motions.Select(m => (RagdollBodyFrame?)m.Frame).ToArray(), WorldTime = time };
    }
}

/// <summary>Type 1 bodies without constraints, contacts or sleeping.
/// Graph motor targets remain observable but exert no force.</summary>
public sealed class FreeRagdoll : RagdollIsland
{
    public FreeRagdoll(ReadOnlySpan<FreeMotionSettings> settings, ReadOnlySpan<FreeMotion> initial)
        : base(settings, initial, MotionType.MOTION_DYNAMIC) { }

    public override void Advance(PhysicsSubstep step, Vector3 gravity)
    {
        for (int i = 0; i < motions.Length; i++)
        {
            motions[i] = motions[i].Step(settings[i], step, gravity, default, out _).Next;
            bodies[i] = motions[i].Body;
        }
    }
}
