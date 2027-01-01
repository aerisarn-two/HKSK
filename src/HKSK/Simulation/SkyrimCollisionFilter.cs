namespace HKSK.Simulation;

/// <summary>Serial bhkCollisionFilter state for the 47 named Skyrim layers.
/// Share one instance across local queries. Filter words contain the layer
/// in bits 0..6, part in 8..12 and group in 16..31.</summary>
public sealed class SkyrimCollisionFilter
{
    // 107CBD0 constructor results at +1D0 and +50. Keep high bits: a
    // runtime layer replacement supplies the entire 64-bit row.
    private readonly ulong[] layers =
    [
        0xffffffdd1ffff7ff, 0xffffff895e1b67ff, 0xffffffad5e1b6fff, 0xffffdd8d5c136f3f,
        0xffffbbc35e1b7eff, 0xffffbb43561b7eff, 0xffff9b437d927e77, 0xffffd80348127f37,
        0xfffffbc01c037b8f, 0xffffffc95e1b67ff, 0xfffffbc35e1b66ff, 0xffff9c51540041fc,
        0xffff9845481041f1, 0xffffffc15e1b67ff, 0xfffffbcd5e1b7fff, 0xffffc14008000001,
        0xfffffb8d5c03673f, 0xffffff815e1b67ff, 0xffffc15808200001, 0xffffb849023a6637,
        0xfffffddd5e3a76ff, 0xffffc1584adc0001, 0xffff984158200001, 0xffff984008200041,
        0xffffb84048000041, 0xffffb859023a6637, 0xffffdd8d5c136f7f, 0xffffbd415df7f7df,
        0xffffddad5c536f7f, 0x4000000040, 0xfffff9cedd737efe, 0x40000000,
        0xffffbbc11e5b7eff, 0x40400004f0, 0xffff98485411500d, 0xffffdc44563d420f,
        0xffffc10002340801, 0x10000004, 0xffffffcf6bfcff71, 0xffff9b415413671f,
        0xffffdbd15c37e77f, 0xffff9bc100036777, 0xffff9c481c122a0f, 0xffffdfcd5fdb7fff,
        0xffffdfcd5fdb7fff, 0xffff80414b1b6737, 0xffffd9585437e78f
    ];

    private static ReadOnlySpan<uint> Parts =>
    [
        0, 0x4230c0, 0x14030c0, 0x14030c0, 0x14230c0, 0x403000, 0x42791e, 0x41ff1e,
        0x145f0c0, 0x145e080, 0x144e080, 0x4000c0, 0x4241fe, 0x45c7fe, 0x14437c0, 0x1442780,
        0x1442380, 0x401052, 0x41e700, 0, 0x400000, 0x400000, 0x37fffe, 0,
        0x1c71c, 0, 0, 0, 0, 0, 0, 0
    ];

    public ReadOnlySpan<ulong> Layers => layers;

    /// <summary>Runtime +3D0 mask for layer 30 with bit 15 set.</summary>
    public ulong ControllerMask { get; set; }

    /// <summary>107CB70 replaces one row and updates the corresponding
    /// column in every named layer, including the row itself.</summary>
    public void SetLayer(int layer, ulong mask)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)layer, (uint)layers.Length);
        layers[layer] = mask;
        ulong bit = 1UL << layer;
        for (int i = 0; i < layers.Length; i++)
            layers[i] = (mask & (1UL << i)) != 0 ? layers[i] | bit : layers[i] & ~bit;
    }

    /// <summary>107CAE0 changes a single unordered pair.</summary>
    public void SetPair(int a, int b, bool enabled)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)a, (uint)layers.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)b, (uint)layers.Length);
        layers[a] = enabled ? layers[a] | (1UL << b) : layers[a] & ~(1UL << b);
        layers[b] = enabled ? layers[b] | (1UL << a) : layers[b] & ~(1UL << a);
    }

    /// <summary>107C870. The query goes first: only a source on layer 44
    /// bypasses the bit-14 veto. A zero group then bypasses all masks.</summary>
    public bool Allows(uint source, uint target)
    {
        int a = (int)(source & 127), b = (int)(target & 127);
        if (a != (int)CollisionLayer.CustomPick2 && ((source | target) & 0x4000) != 0) return false;
        if (source >> 16 == 0 || target >> 16 == 0) return true;
        if (a >= layers.Length || b >= layers.Length)
            throw new NotSupportedException("Expected named Skyrim collision layers.");
        if ((layers[a] & (1UL << b)) == 0) return false;
        int x = (int)(source >> 8 & 31), y = (int)(target >> 8 & 31);
        const int controller = (int)CollisionLayer.CharacterController;
        bool special = a == controller && (source & 0x8000) != 0 || b == controller && (target & 0x8000) != 0;
        if (source >> 16 != target >> 16)
        {
            if (a != b && (a == controller && x == 31 || b == controller && y == 31)) return false;
            return !special || (ControllerMask & ((1UL << a) | (1UL << b))) != 0;
        }
        if (special) return false;
        if ((source & target & 0x8000) != 0) return Math.Abs(x-y) != 1;
        static bool Biped(CollisionLayer layer) =>
            layer is CollisionLayer.Biped or CollisionLayer.DeadBiped or CollisionLayer.BipedNoController;
        return Biped((CollisionLayer)a) && Biped((CollisionLayer)b) && (Parts[x] & (1u << y)) != 0;
    }
}
