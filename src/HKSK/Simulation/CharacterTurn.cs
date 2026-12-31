using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public readonly record struct TurnSample(string Modifier, float Radians, BoneTransform World);

/// <summary>One hkbRotateCharacterModifier. Updates accumulate until a generation consumes them.</summary>
public sealed class CharacterTurn
{
    public float Pending { get; private set; }

    public void Activate() => Pending = 0;

    public void Update(float delta, float degreesPerSecond, float speedMultiplier)
    {
        // B172B0: convert first, then multiply by the speed and the wrapper step.
        float angle = degreesPerSecond * .01745329238474369f * speedMultiplier * delta + Pending;
        if (!float.IsFinite(angle)) throw new InvalidDataException("Nonfinite character turn.");
        Pending = angle;
    }

    // B29250 rotates the child's offset about the current character frame.
    // The axis is used as stored; the component test selects model up.
    public BoneTransform Generate(BoneTransform character, BoneTransform child, Vector3 axis, Vector3 modelUp)
    {
        if (MathF.Abs(axis.X) <= .001f && MathF.Abs(axis.Y) <= .001f && MathF.Abs(axis.Z) <= .001f)
            axis = modelUp;
        if (!float.IsFinite(axis.LengthSquared()) || axis == Vector3.Zero)
            throw new InvalidDataException("Expected a finite character rotation axis.");
        var relative = Relative(character, child);
        var turn = Quaternion.CreateFromAxisAngle(axis, Pending);
        var frame = character with { Rotation = Multiply(character.Rotation, turn) };
        var world = Compose(frame, relative);
        Pending = 0;
        return world with { Rotation = MotionClip.Unit(world.Rotation) };
    }
}
