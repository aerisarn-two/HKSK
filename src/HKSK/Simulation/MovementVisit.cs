using HKSK.Engine;

namespace HKSK.Simulation;

// C436B0 carries two independent weights. Unlike pose generation, this
// visit shares one identity table across every effect and nested machine.
internal readonly record struct MovementPath(float Pose, float Motion, float Rate = 0);
internal readonly record struct MovementEdge(IMovementNode Child, MovementPath Path);

internal interface IMovementNode
{
    IEnumerable<MovementEdge> Movement(MovementVisit visit, MovementPath path);
}

internal sealed class MovementVisit(Func<MotionClip, CacheSampler?> cache, float offset)
    : GraphVisitor<IMovementNode, MovementPath, IMovementNode, MovementEdge>
{
    private readonly List<PlayingClip> playing = [];
    public float Offset => offset;

    public PlayingClip[] Collect(IMovementNode root, float pose, float motion)
    {
        Visit(root, new(pose, motion));
        return playing.ToArray();
    }

    public void Add(MotionClip clip, float local, MovementPath path) =>
        playing.Add(new(clip.Name, path.Pose, new(cache(clip), local + offset, path.Rate, path.Motion, clip.Mirrored)));

    // C43A74/C43A98 explicitly visit the private clip outside the child list.
    public void Add(SynchronizedClipPlayer participant, MovementPath path) =>
        playing.Add(participant.Collect(cache, offset, path.Pose, path.Motion));

    protected override IEnumerable<MovementEdge> Enter(IMovementNode node, ref MovementPath path) =>
        node.Movement(this, path);

    protected override IMovementNode Resolve(IMovementNode node, MovementPath path, MovementEdge edge,
        out MovementPath incoming)
    {
        incoming = edge.Path;
        return edge.Child;
    }

    protected override IMovementNode Finish(IMovementNode node, MovementPath path) => node;
}
