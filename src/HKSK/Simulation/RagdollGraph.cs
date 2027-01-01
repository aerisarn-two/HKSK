using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Optional live inputs at BCF187. Use one listener across all
/// managers and a stable identity for each wrapper's bhkWorld.</summary>
public sealed record GraphPhysicsInput(RagdollStepListener<RagdollGraph> Listener, object World,
    RagdollBodies Bodies, bool HasCache);

/// <summary>Temporary tracks 0 and 2 at the ragdoll driver boundary.</summary>
public sealed record RagdollPose(BoneTransform World, BoneTransform[] Locals, bool Interpolated);

/// <summary>BCAB40 publishes after the physics step, independently of the
/// suppressed animation pass. Pose.Locals is the actual scene prefix.</summary>
public sealed record RagdollPublication(WorldPublication World, RagdollPose Pose);

/// <summary>Persistent wrapper identity and ragdoll driver state.</summary>
public sealed class RagdollGraph
{
    private readonly GraphCadence cadence;
    private Action<WorldPublication>? sink;
    public int Index { get; }
    public RagdollDriveState State { get; set; }
    public RagdollCapture? LastCapture { get; private set; }

    internal RagdollGraph(int index, GraphCadence cadence) => (Index, this.cadence) = (index, cadence);

    internal void Register(GraphPhysicsInput input, Action<WorldPublication>? transformSink)
    {
        var (next, capture) = State.Prepare(input.Bodies, cadence.Character, input.HasCache);
        State = next;
        if (capture != null) LastCapture = capture;
        sink = transformSink;
        input.Listener.Register(this, input.World);
    }

    /// <summary>BCA840 → AC6FB0, full-track route. The substep fraction
    /// interpolates the last two publication weights, not the clip times.</summary>
    public RagdollPose BeforePhysics(float fraction) => cadence.RagdollPose(fraction);

    /// <summary>BCAB40 with the driver disabled (+C6 clear) and the same
    /// world still attached. Call from the listener's After callback.
    /// Sends the transform even if the scene prefix is empty.</summary>
    public RagdollPublication PublishUndriven()
    {
        var result = cadence.PublishUndriven();
        sink?.Invoke(result.World);
        return result;
    }
}
