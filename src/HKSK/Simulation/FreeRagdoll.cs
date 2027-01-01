using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Persistent dynamic bodies in skeleton order for an island
/// with no solver constraints, contacts or sleeping. Graph motor targets
/// remain observable but exert no force on these free bodies.</summary>
public sealed class FreeRagdoll
{
    private readonly FreeMotionSettings[] settings;
    private readonly FreeMotion[] motions;
    private readonly HierarchyBody[] bodies;

    public ReadOnlySpan<HierarchyBody> Bodies => bodies;
    public ReadOnlySpan<FreeMotion> Motions => motions;

    public FreeRagdoll(ReadOnlySpan<FreeMotionSettings> settings, ReadOnlySpan<FreeMotion> initial)
    {
        if (settings.IsEmpty || initial.Length != settings.Length)
            throw new ArgumentException("Expected motion settings and initial states for each body.");
        this.settings = settings.ToArray();
        motions = initial.ToArray();
        bodies = new HierarchyBody[initial.Length];
        for (int i = 0; i < initial.Length; i++)
        {
            if (settings[i].Type != 1 || initial[i].Phase != 255)
                throw new NotSupportedException("Expected dynamic bodies with deactivation disabled.");
            bodies[i] = initial[i].Body;
        }
    }

    /// <summary>After Drive, even on a zero substep. Placement precedes
    /// velocity writes and collapses the angular sweep.</summary>
    public void Apply(RagdollDriveFrame drive)
    {
        if (drive.Rigid?.Hard is { Commands.Length: > 0 })
            throw new NotSupportedException("Hard overrides require motion type changes.");
        if (drive.Reactivation is { } start)
        {
            if (start.Frames.Length != motions.Length || start.Bodies.Length != bodies.Length)
                throw new ArgumentException("Placement does not match the free island.");
            start.Bodies.CopyTo(bodies, 0);
            for (int i = 0; i < motions.Length; i++)
                motions[i] = motions[i] with { Frame = start.Frames[i], Delta = default };
        }
        drive.Rigid?.ApplyVelocities(bodies);
        for (int i = 0; i < motions.Length; i++)
            motions[i] = motions[i] with { Linear = bodies[i].Motion.Linear, Angular = bodies[i].Motion.Angular };
    }

    /// <summary>After all Before callbacks, once per positive interval.</summary>
    public void Advance(PhysicsSubstep step, Vector3 gravity)
    {
        for (int i = 0; i < motions.Length; i++)
        {
            motions[i] = motions[i].Step(settings[i], step, gravity, default, out _).Next;
            bodies[i] = motions[i].Body;
        }
    }

    /// <summary>Use fresh snapshots for both registration and publication.
    /// Pass null for synchronous capture.</summary>
    public RagdollBodies Snapshot(RagdollBodies rig, float? time)
    {
        if (rig.Rig.Count != motions.Length || !rig.BoneToBody.SequenceEqual(Enumerable.Range(0, motions.Length)))
            throw new ArgumentException("Expected one body per bone in skeleton order.");
        return rig with { Bodies = motions.Select(m => (RagdollBodyFrame?)m.Frame).ToArray(), WorldTime = time };
    }
}
