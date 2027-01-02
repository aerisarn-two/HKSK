using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public enum CyclicMode { Tracking, Frozen, Crossing, Armed }
public readonly record struct CyclicState(string Generator, CyclicMode Mode, float Parameter, float Remaining, float Age)
{
    public float? EffectDuration { get; init; }
}

public sealed partial class BlenderPlayer
{
    // BB3B60 clones the compass and its descriptors, not their generators.
    // BB40F0 enumerates the live destination before the frozen source.
    private sealed class CyclicBlend(BSCyclicBlendTransitionGenerator node, Branch live, Branch clone)
    {
        private CyclicMode mode;
        public Fade Effect { get; private set; } = new(node.m_fTransitionDuration, Timing.Markers);
        public float Remaining, Age;
        public bool Crossing => mode == CyclicMode.Crossing;
        public hkbGenerator? Frozen => Crossing ? clone.Saved : null;
        public CyclicState State => new(node.m_name, mode, live.Inputs.Parameter, Remaining, Age)
            { EffectDuration = Crossing ? Effect.CurrentSeconds : null };
        private readonly SyncPair pair = new();

        public static Branch Wrap(BSCyclicBlendTransitionGenerator node, Variables variables, Branch live, int id)
        {
            const BlenderFlags ladder = BlenderFlags.Synchronize | BlenderFlags.Parametric;
            static bool Supported(Node child) => child.Wrapper == null && child switch
            {
                Leaf l => !l.Clip.Additive,
                Branch { Saved: hkbBlenderGenerator { m_flags: (short)ladder or (short)BlenderFlags.Parametric, m_indexOfSyncMasterChild: -1,
                    m_subtractLastChild: false } } group => group.Children.All(Supported),
                _ => false
            };
            if (node.m_pBlenderGenerator is not hkbBlenderGenerator
                { m_flags: (short)(ladder | BlenderFlags.Cyclic) or (short)(BlenderFlags.Parametric | BlenderFlags.Cyclic),
                  m_indexOfSyncMasterChild: -1 or 0, m_subtractLastChild: false } b ||
                b.m_indexOfSyncMasterChild == 0 && (!live.Synchronized || live.Children.Any(c => c is not Leaf)) ||
                b.m_variableBindingSet?.m_bindings.Count > 0 ||
                b.m_children.Any(c => c.m_variableBindingSet?.m_bindings.Count > 0) ||
                !live.Children.All(Supported) || !float.IsFinite(node.m_fTransitionDuration) ||
                node.m_EventToFreezeBlendValue.m_payload != null || node.m_EventToCrossBlend.m_payload != null)
                throw new NotSupportedException($"Expected an unbound cyclic compass with ordinary speed ladders: {node.m_name}.");
            var clone = new Branch(id-1, b.m_name, (BlenderFlags)b.m_flags, b.m_indexOfSyncMasterChild, b.m_minCyclicBlendParameter,
                b.m_maxCyclicBlendParameter, live.Inputs, null) { Saved = b, Children = live.Children };
            return new Branch(id, node.m_name, BlenderFlags.Synchronize, -1, 0, 0,
                new(0, node.m_fBlendParameter, [], [1, 1]) { TransitionDuration = node.m_fTransitionDuration }, new(node, variables))
                { Saved = node, Children = [live, clone], Cyclic = new(node, live, clone) };
        }

        public void Dispatch(int id, float duration)
        {
            if (mode == CyclicMode.Tracking)
            {
                if (id == node.m_EventToFreezeBlendValue.m_id) mode = CyclicMode.Frozen;
                return;
            }
            if (id != node.m_EventToCrossBlend.m_id) return;
            clone.Inputs = clone.Inputs with { Parameter = live.Inputs.Parameter };
            if (duration <= 1.1920929e-7f) return;
            if (Crossing)
            {
                // BB3EAE divides by the last wrapper copy, then multiplies
                // by the duration latched on the effect at BB3E49.
                Age = (1 - Age / duration) * Effect.CurrentSeconds;
                Remaining = Effect.CurrentSeconds - Age;
            }
            else
            {
                mode = CyclicMode.Armed;
                Effect = Effect with { Seconds = duration };
                Age = 0;
                Remaining = duration;
            }
        }

        public void Resolve(Branch wrapper)
        {
            // The child has already resolved its weights on update. This copy
            // affects the next update, but precedes child activation on entry.
            if (!wrapper.Active)
            {
                mode = CyclicMode.Tracking;
                Age = Remaining = 0;
            }
            if (mode != CyclicMode.Frozen)
                live.Inputs = live.Inputs with { Parameter = wrapper.Inputs.Parameter };
            if (mode == CyclicMode.Armed) mode = CyclicMode.Crossing;
            else if (Crossing)
            {
                Age += wrapper.Step;
                Remaining -= wrapper.Step;
                if (Remaining <= 0) mode = CyclicMode.Tracking;
            }
            wrapper.Weights = [1, 0];
        }

        public void Synchronize(Branch wrapper, List<BlenderOperation> order, List<Node> records,
            Action<MotionClip, float> record)
        {
            if (!Crossing) { wrapper.Sync = live.Sync; return; }
            if (Age == 0)
            {
                if (pair.Initialize(clone.Sync, live.Sync) is float at) Seek(live, at, order, records, record);
            }
            else pair.Update(clone.Sync, live.Sync, wrapper.Step, Age, Remaining);
            wrapper.Sync = pair.Parent;
            // B1C0DA decrements the old deadline for synchronization.
            // B1C1E9 replaces it before generation, unless already retired.
            Remaining = Effect.CurrentSeconds - Age;
            float to = Effect.PoseWeight(Age, Remaining, 0);
            wrapper.Weights = [to, 1-to];
        }
    }
}
