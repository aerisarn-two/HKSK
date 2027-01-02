using System.Numerics;
using HKFBX.Model;
using HKSK.Behavior;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Scene slots used by one synchronized participant. The default
/// scene is the always-ready fallback installed at BB0A98.</summary>
public class SynchronizedScene
{
    public virtual void Enter(SynchronizedClipPlayer actor) { }
    public virtual bool AllAtMarks => true;
    public virtual bool AllInScene => true;
    public virtual float Prediction(float offset) => offset;
    public virtual void Interrupted(SynchronizedClipPlayer actor) { }
    public virtual void Leave(SynchronizedClipPlayer actor) { }
}

/// <summary>Provider slots 1–3. A refused acquisition here denotes the
/// pending child state (user data 8); retry precedes the scene queries.</summary>
public sealed record SynchronizedResource(Func<bool> Acquire, Func<bool> Retry, Action Release);

public sealed record SynchronizedSource(MotionClip Clip, BoneTransform ModelMark,
    SynchronizedScene? Scene = null, SynchronizedResource? Resource = null, float Scale = 1);

// BB0910 resets both world marks but only writes +110 for a zero
// approach time. BB0B90 leaves +110 and +12A..C on the instance.
internal sealed class SynchronizedProgress
{
    public float Fraction;
    public bool AtMark, AllInScene, AllAtMarks;
}

/// <summary>One character's scene inputs. The event names use the machine
/// FIFO namespace. Resolve is called on activation, not on graph discovery.</summary>
public sealed class SynchronizedService(IReadOnlyList<string> names, bool hasSymbolMap,
    Func<BSSynchronizedClipGenerator, SynchronizedSource> resolve)
{
    public BoneTransform Character { get; set; } = BoneTransform.Identity;
    public float PredictionOffset { get; set; }
    public Func<BSSynchronizedClipGenerator, GeneratorPose>? PendingOutput { get; init; }

    internal SynchronizedClipPlayer Activate(BSSynchronizedClipGenerator node, Skeleton rig, SynchronizedProgress? progress)
    {
        var source = resolve(node);
        if (source.Clip.Rig != rig || source.Clip.Additive)
            throw new NotSupportedException($"Expected a normal synchronized clip on {rig.Name}.");
        return new(progress ?? new(), node, source.Clip, Character, source.ModelMark, names, hasSymbolMap,
            source.Scene, source.Resource, source.Scale);
    }
}

/// <summary>One activation of a BSSynchronizedClipGenerator, using a
/// resolved private clip and the participant's character event table.</summary>
public sealed class SynchronizedClipPlayer
{
    private readonly SynchronizedScene scene;
    private readonly SynchronizedResource? provider;
    private readonly SynchronizedEvents events;
    private readonly bool hasSymbolMap;
    private readonly float scale;
    private readonly MotionClip clip;
    private ClipClock? clock;
    private float rate;
    private bool retired;

    public BSSynchronizedClipGenerator Node { get; }
    public BoneTransform Start { get; }
    public BoneTransform End { get; set; }
    public BoneTransform StartModel { get; }
    private readonly SynchronizedProgress progress;
    public float Fraction => progress.Fraction;
    public bool AtMark => progress.AtMark;
    public bool AllInScene => progress.AllInScene;
    public bool AllAtMarks => progress.AllAtMarks;
    public float? Local => clock?.Local;

    // C43A77 visits the private child directly, even though it doesn't
    // have an active descriptor. BE1C31 adds the offset only with a control.
    internal PlayingClip Collect(Func<MotionClip, CacheSampler?> cache, float offset, float pose, float motion) =>
        new(clip.Name, pose, new(cache(clip), clock == null ? 0 : clock.Local + offset, rate, motion, clip.Mirrored));

    public SynchronizedClipPlayer(BSSynchronizedClipGenerator node, MotionClip child, BoneTransform character,
        BoneTransform startModel, IReadOnlyList<string> names, bool hasSymbolMap,
        SynchronizedScene? scene = null, SynchronizedResource? provider = null, float scale = 1)
        : this(new(), node, child, character, startModel, names, hasSymbolMap, scene, provider, scale) { }

    internal SynchronizedClipPlayer(SynchronizedProgress progress, BSSynchronizedClipGenerator node, MotionClip child,
        BoneTransform character, BoneTransform startModel, IReadOnlyList<string> names, bool hasSymbolMap,
        SynchronizedScene? scene, SynchronizedResource? provider, float scale)
    {
        this.progress = progress;
        if (node.m_pClipGenerator is not hkbClipGenerator saved || (ClipMode)saved.m_mode == ClipMode.UserControlled ||
            node.m_variableBindingSet?.m_bindings.Count > 0 || saved.m_variableBindingSet?.m_bindings.Count > 0)
            throw new NotSupportedException($"Expected an unbound synchronized clip: {node.m_name}.");
        if (!(scale > 0 && float.IsFinite(scale))) throw new ArgumentOutOfRangeException(nameof(scale));
        Node = node;
        clip = child;
        rate = (float)child.Rate;
        this.scale = scale;
        events = new(names, node.m_SyncAnimPrefix);
        this.hasSymbolMap = hasSymbolMap;
        this.provider = provider;
        if (provider?.Acquire() != false) clock = new(child);
        this.scene = scene ?? new();
        StartModel = startModel;
        Start = End = character;
        if (node.m_fGetToMarkTime == 0) progress.Fraction = 1;
        this.scene.Enter(this);
    }

    // BB0C80: scene flags are queried independently even on refusal.
    // The local latch is evaluated last and never cleared during update.
    public void Update(float delta, BoneTransform character, Queue<GraphEvent> queue) =>
        Update(delta, character, queue, false, null);

    internal void Update(float delta, BoneTransform character, Queue<GraphEvent> queue,
        bool suppressed, List<Crossing>? trace)
    {
        if (retired) throw new InvalidOperationException("Retired synchronized participant.");
        if (!(delta >= 0 && float.IsFinite(delta))) throw new ArgumentOutOfRangeException(nameof(delta));
        if (clock == null && provider!.Retry()) clock = new(clip);
        progress.AllAtMarks = scene.AllAtMarks;
        progress.AllInScene = scene.AllInScene;
        if (clock != null && AllAtMarks)
        {
            int previous = queue.Count;
            List<Crossing> crossings = [];
            rate = ClipClock.UpdateRate(rate);
            clock.Advance(delta, rate, crossings, scale);
            foreach (var cue in crossings)
            {
                trace?.Add(cue with { Suppressed = suppressed });
                if (suppressed) continue;
                int id = events.Index(cue.Event);
                if (id < 0) throw new InvalidDataException($"Missing synchronized clip event: {cue.Event}");
                queue.Enqueue(new(id, cue.Payload) { PayloadSource = cue.PayloadSource });
            }
            events.Filter(queue, previous, hasSymbolMap);
        }
        if (Fraction < 1)
            progress.Fraction = Math.Min(1, Fraction + delta / Node.m_fGetToMarkTime);
        if (!AtMark && Fraction == 1)
            progress.AtMark = Near(End, character, Node.m_fMarkErrorThreshold, Node.m_bReorientSupportChar);
    }

    // AA8470 compares lanes, not distance or angular error.
    private static bool Near(BoneTransform a, BoneTransform b, float tolerance, bool reorient)
    {
        bool Close(Vector3 v) => MathF.Abs(v.X) <= tolerance && MathF.Abs(v.Y) <= tolerance && MathF.Abs(v.Z) <= tolerance;
        if (!Close(a.Translation - b.Translation)) return false;
        if (!reorient) return true;
        if (!Close(a.Scale - b.Scale)) return false;
        var q = MotionClip.Dot4(a.Rotation, b.Rotation) < 0 ? -a.Rotation : a.Rotation;
        var d = q - b.Rotation;
        return Close(new(d.X, d.Y, d.Z)) && MathF.Abs(d.W) <= tolerance;
    }

    /// <summary>A pending child copies reference locals but leaves world,
    /// extracted motion and validity in the supplied destination untouched.</summary>
    public GeneratorPose Generate(BoneTransform character, GeneratorPose? destination = null, float offset = 0)
    {
        if (retired) throw new InvalidOperationException("Retired synchronized participant.");
        float prediction = AllInScene && AtMark && AllAtMarks ? scene.Prediction(offset) : 0;
        return Sample(character, destination, prediction);
    }

    // A provisional frame has no native output buffer. It must not
    // exchange a prediction or request scratch for a pending child.
    internal GeneratorPose Preview() => clock == null
        ? new(BoneTransform.Identity, BoneTransform.Identity, clip.Rig.Bones.Select(b => b.ReferencePose).ToArray(),
            Valid: new bool[clip.Rig.Count])
        : Sample(BoneTransform.Identity, null, 0);

    private GeneratorPose Sample(BoneTransform character, GeneratorPose? destination, float prediction)
    {
        GeneratorPose pose;
        if (clock == null)
        {
            if (destination == null)
                throw new InvalidOperationException("A waiting synchronized clip requires initialized output tracks.");
            var locals = destination.Local.ToArray();
            for (int i = 0; i < Math.Min(locals.Length, clip.Rig.Count); i++)
                locals[i] = clip.Rig.Bones[i].ReferencePose;
            pose = destination with { Local = locals };
        }
        else
        {
            if (!float.IsFinite(prediction)) throw new ArgumentOutOfRangeException(nameof(prediction));
            pose = clip.Generate(clock.Local, character, clock.PredictMotion(prediction, rate, scale), scale);
        }
        if (AllInScene && !AtMark)
        {
            var world = Node.m_bReorientSupportChar ? Interpolate() : Start with { Translation = End.Translation };
            return pose with { World = world };
        }
        if (!Node.m_bApplyMotionFromRoot) return pose;
        // BBCD70 uses the first parentless local. A root is returned
        // to identity without changing validity or extracted motion.
        for (int i = 0; i < clip.Rig.Count; i++)
        {
            if (clip.Rig.Bones[i].ParentIndex != -1) continue;
            if (i >= pose.Local.Length || !pose.Has(i) && clock != null)
                throw new NotSupportedException("Synchronized root motion requires an initialized root local.");
            var world = RagdollMapper.Compose(End, pose.Local[i]);
            pose.Local[i] = BoneTransform.Identity;
            return pose with { World = world };
        }
        return pose;
    }

    // A normal child publishes character * extracted motion. Approach,
    // applied root and pending tracks already have an absolute world.
    internal bool AbsoluteWorld => clock == null || AllInScene && !AtMark || Node.m_bApplyMotionFromRoot;

    private BoneTransform Interpolate()
    {
        float t = Fraction, s = 1 - t;
        var a = Start.Rotation;
        var b = End.Rotation;
        float weight = MotionClip.Dot4(a, b) < 0 ? 0f - t : t;
        return new(Start.Translation * s + End.Translation * t, MotionClip.Unit(a * s + b * weight),
            Start.Scale * s + End.Scale * t);
    }

    public void Deactivate()
    {
        if (retired) return;
        if (clock != null && clock.Local < .2f * clip.AssetDuration) scene.Interrupted(this);
        clock = null;
        provider?.Release();
        scene.Leave(this);
        retired = true;
    }
}
