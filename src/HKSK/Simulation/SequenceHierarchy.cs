namespace HKSK.Simulation;

/// <summary>Dispatch families of NiAVObject::UpdateDownwardPass and NiProperty::Update.</summary>
public enum SequenceObjectKind { Node, DamageStage, Leaf, Geometry, Particle, Property }

public sealed record SequenceObject(int Id, SequenceObjectKind Kind, SequenceVisibility Visibility,
    IReadOnlyList<int> Controllers, IReadOnlyList<SequenceObject?> Children,
    SequenceObject? Shader = null, SequenceObject? Alpha = null);

/// <summary>One shared update context. A controller can change object visibility
/// before its owner passes culling to descendants.</summary>
public delegate void SequenceVisit(SequenceObject owner, int controller, ref SequenceUpdateFlags flags);

public delegate void SequenceWorldVisit(SequenceObject node, SequenceObject? parent, SequenceUpdateFlags flags);

/// <summary>EE0930, slot 44. Downward controller, transform and culling order.</summary>
public sealed class SequenceHierarchy(SequenceObject root)
{
    public SequenceUpdateFlags Update(SequenceUpdateFlags flags, SequenceVisit visit,
        Action<SequenceObject, bool>? enter = null, SequenceWorldVisit? world = null,
        Action<SequenceObject>? bounds = null)
    {
        void Dispatch(SequenceObject owner)
        {
            foreach (int controller in owner.Controllers) visit(owner, controller, ref flags);
        }

        void Walk(SequenceObject node, SequenceObject? parent, bool culled)
        {
            enter?.Invoke(node, culled);
            if (node.Kind == SequenceObjectKind.DamageStage && !node.Visibility.Visible) return;
            if (node.Kind == SequenceObjectKind.Particle && (flags & SequenceUpdateFlags.DeferParticles) != 0)
            {
                flags |= SequenceUpdateFlags.ParticlesDeferred;
                return;
            }
            // F99A6E prepares particles before EFC6E0; their slot 48 is empty.
            if (node.Kind == SequenceObjectKind.Particle) world?.Invoke(node, parent, flags);
            if ((flags & SequenceUpdateFlags.Controllers) != 0) Dispatch(node);
            if (node.Kind != SequenceObjectKind.Particle) world?.Invoke(node, parent, flags);
            switch (node.Kind)
            {
                case SequenceObjectKind.Node:
                case SequenceObjectKind.DamageStage:
                    // EE252C reads the cull bit *after* the controller chain.
                    culled |= !node.Visibility.Visible;
                    foreach (var child in node.Children)
                        if (child != null) Walk(child, node, culled);
                    bounds?.Invoke(node);
                    break;
                case SequenceObjectKind.Geometry:
                case SequenceObjectKind.Particle:
                    bounds?.Invoke(node);
                    // EFC7A0 / F0B0D0: shader first, then alpha. A shared
                    // property is reached once for each referring geometry.
                    if ((flags & SequenceUpdateFlags.Controllers) != 0 &&
                        (node.Visibility.Flags & SequenceObjectFlags.PropertyControllers) != 0)
                    {
                        if (node.Shader != null) Dispatch(node.Shader);
                        if (node.Alpha != null) Dispatch(node.Alpha);
                    }
                    break;
                case SequenceObjectKind.Leaf:
                    bounds?.Invoke(node);
                    break;
                default:
                    throw new NotSupportedException($"Invalid downward pass for {node.Kind}.");
            }
        }
        Walk(root, null, false);
        return flags;
    }
}
