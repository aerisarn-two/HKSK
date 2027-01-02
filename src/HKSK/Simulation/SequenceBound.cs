using System.Numerics;

namespace HKSK.Simulation;

/// <summary>NiBound in model or world space. Unlike a collision shape, the
/// sphere is propagated in scene storage order and uses signed scale.</summary>
public readonly record struct SequenceBound(Vector3 Center, float Radius)
{
    // EFCF20
    public SequenceBound Transform(SceneLocal world) =>
        new(SequenceWorld.Rotate(world.Rigid, Center) * world.Scale + world.Rigid.Translation, Radius * world.Scale);

    // EFECA0: choose the second sphere on equal containment. For very
    // close centers the radius can grow without moving the first center.
    public SequenceBound Merge(SequenceBound other)
    {
        var d = Center - other.Center;
        float square = d.X*d.X + d.Y*d.Y + d.Z*d.Z;
        float delta = other.Radius - Radius;
        if (delta*delta >= square) return delta >= 0 ? other : this;
        float distance = MathF.Sqrt(square);
        var center = distance > 1e-6f ? d * ((distance - delta) * (.5f / distance)) + other.Center : Center;
        return new(center, (other.Radius + distance + Radius) * .5f);
    }

    // EE255B clears the radius alone. The empty test is on its raw word.
    public SequenceBound Collect(IReadOnlyList<SequenceObject?> children, Func<int, SequenceBound> lookup)
    {
        var result = this with { Radius = 0 };
        bool first = true;
        foreach (var child in children)
        {
            if (child == null) continue;
            var value = lookup(child.Id);
            if (BitConverter.SingleToInt32Bits(value.Radius) == 0) continue;
            result = first ? value : result.Merge(value);
            first = false;
        }
        return result;
    }

    public bool Held(SequenceVisibility state) =>
        (state.Flags & SequenceObjectFlags.StaticBound) != 0 && Radius != 0;

    public SequenceBound Geometry(SceneLocal world, SequenceBound model, SequenceVisibility state)
    {
        if (Held(state)) return this;
        var next = model.Transform(world);
        if (next != this) state.BoundChanged();
        return next;
    }
}

public readonly record struct SequenceBoneBound(int? Target, SequenceBound Bound);

/// <summary>F09CB0 reads the linked world pointers at the geometry's
/// visit. A later sibling may still have the preceding pass's world.</summary>
public sealed record SequenceSkinBounds(int Root, SceneLocal Skin, IReadOnlyList<SequenceBoneBound> Bones)
{
    public SequenceBound Model(Func<int, SceneLocal> world)
    {
        if (Bones.Count == 0) throw new InvalidDataException("A skin needs bone bounds.");
        SequenceBound combined = default;
        for (int i = 0; i < Bones.Count; i++)
        {
            var bone = Bones[i];
            if (bone.Target is not int id) continue;
            var bound = bone.Bound.Transform(world(id));
            combined = i == 0 ? bound : combined.Merge(bound);
        }
        return combined.Transform(SequenceWorld.Compose(Skin, SequenceWorld.Inverse(world(Root))));
    }
}
