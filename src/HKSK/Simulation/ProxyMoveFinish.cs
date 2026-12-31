using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One registered move-finish sink. Positions, water level and
/// actor height are in game units. PreserveZ is the resolved 54ABE0 flag.</summary>
public readonly record struct MoveFinishActor(Vector3 Position, float WaterLevel, float Height,
    bool Player = false, bool Flies = false, bool PreserveZ = false, bool NoSim = false,
    bool Has3D = true, bool HasCell = true, bool HasController = true)
{
    /// <summary>Optional live 54ABE0 lookup. When supplied, a missing entry
    /// means false. Move finish and the later terrain check read independently.</summary>
    public Func<bool?>? FootHit { get; init; }
    internal bool KeepHeight() => FootHit == null ? PreserveZ : FootHit() == true;
}

/// <summary>Damage is the request to 6797C0, before any health update.
/// PlayerFeedback is the requested landing sound descriptor.</summary>
public readonly record struct MoveFinishResult(Vector3 EventPosition, Vector3 ActorPosition,
    bool HitPending, float Damage, string? PlayerFeedback);

/// <summary>1098E20 to Actor::ProcessEvent(bhkCharacterMoveFinishEvent).
/// Ordinary loaded-reference position setter, with no cell migration.</summary>
public static class ProxyMoveFinish
{
    /// <summary>1098920 with R8B set. Also used for the unsupported-ground cast.</summary>
    public static Vector3 Position(Matrix4x4 phantom, Vector3 localOffset)
    {
        ProxyStep.CheckFrame(phantom);
        if (!float.IsFinite(localOffset.LengthSquared())) throw new InvalidDataException("Invalid controller offset.");
        // 1098920 subtracts the rotated +C0 offset before game-unit conversion.
        var x = new Vector3(phantom.M11, phantom.M12, phantom.M13);
        var y = new Vector3(phantom.M21, phantom.M22, phantom.M23);
        var z = new Vector3(phantom.M31, phantom.M32, phantom.M33);
        var offset = (y * localOffset.Y + x * localOffset.X) + z * localOffset.Z;
        return phantom.Translation - offset;
    }

    public static MoveFinishResult Publish(Matrix4x4 phantom, Vector3 localOffset, MoveFinishActor actor,
        bool hit, float fallStartZ, Func<float, float>? adjustFallDamage = null)
    {
        if (!float.IsFinite(actor.Position.LengthSquared()) || !float.IsFinite(fallStartZ))
            throw new InvalidDataException("Invalid move-finish input.");
        var position = Position(phantom, localOffset);
        var published = position * CharacterJump.ToGame;
        if (!actor.Has3D || !actor.HasCell) return new(published, actor.Position, hit, 0, null);
        var applied = !(actor.HasController && actor.NoSim) && actor.KeepHeight()
            ? published with { Z = actor.Position.Z } : published;
        if (!hit || !actor.HasController) return new(published, applied, hit, 0, null);

        // The fall distance uses the controller position even when the
        // water query sees a retained actor Z. Flying races still clear bit 7.
        float distance = new JumpAirState(default, fallStartZ, 0).FallDistance(position.Z);
        float threshold = actor.Player ? 600 : 300;
        if (actor.Flies || distance <= threshold) return new(published, applied, false, 0, null);
        if (!float.IsFinite(actor.WaterLevel) || !float.IsFinite(actor.Height) || actor.Height <= 0)
            throw new InvalidDataException("Invalid water level or actor height.");
        if ((actor.WaterLevel - applied.Z) / actor.Height >= .7f) return new(published, applied, false, 0, null);
        if (adjustFallDamage == null) throw new InvalidDataException("Supply the fall damage perk adjustment.");
        float raw = (float)Math.Pow((distance - threshold) * .1f, 1.65f);
        float damage = adjustFallDamage(raw);
        if (!float.IsFinite(damage)) throw new InvalidDataException("Invalid adjusted fall damage.");
        if (damage <= 0) return new(published, applied, false, 0, null);
        return new(published, applied, false, damage,
            actor.Player ? damage > 500 ? "FSTLandHardHeavy" : "FSTLandHardLight" : null);
    }
}
