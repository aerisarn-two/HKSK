namespace HKSK.Simulation;

/// <summary>Fields written by manager-controlled particle and extra-data controllers.</summary>
public enum SequenceScalarField
{
    Speed, Declination, PlanarAngle, InitialRadius, LifeSpan, GravityStrength, InitialRotationSpeed, FloatData
}

/// <summary>One field of a linked object, shared by every controller targeting it.</summary>
public sealed class SequenceScalarTarget(SequenceScalarField field, float initial)
{
    public SequenceScalarField Field { get; } = field;
    public float Value { get; private set; } = initial;

    // FC0B38 and F6926B write even if the new value equals the previous
    // one. An invalid blend leaves the saved or last published word intact.
    public bool Apply(float? value)
    {
        if (value is not float next) return false;
        Value = next;
        return true;
    }
}
