namespace HKSK.Simulation;

/// <summary>Skyrim's shared scene random stream at +219E810. Supply the
/// seed independently of the 15-bit CRT draws and the Havok graph seed.</summary>
public sealed class SceneRandom
{
    private const int Length = 624;
    private readonly uint[] words = new uint[Length];
    private int cursor = Length - 1;
    public uint Seed { get; }
    public ulong Draws { get; private set; }

    // CE4460 seeds word zero and starts at the last word. Its separate
    // srand call belongs to the host supplying the CRT stream.
    public SceneRandom(uint seed)
    {
        Seed = words[0] = seed;
        for (uint i = 1; i < Length; i++)
        {
            uint previous = words[i - 1];
            words[i] = unchecked((previous ^ ((previous >> 30) + i)) * 0x6c078965u);
        }
    }

    // CE44E0 with EDX = UINT_MAX. The last lookahead reads the zero
    // cursor immediately after the array, not the refreshed first word.
    public uint NextWord()
    {
        if (cursor == 0)
        {
            for (int i = 0; i < Length; i++)
            {
                uint next = i + 1 == Length ? 0 : words[i + 1];
                uint mix = next % Length + (words[i] & 1);
                words[i] = words[(i + 397) % Length] ^ (mix << 1) ^ ((mix & 1) == 0 ? 0u : 0x9908b0dfu);
            }
        }
        uint word = words[cursor];
        cursor = (cursor + 1) % Length;
        Draws++;
        word ^= word >> 11;
        word ^= (word & 0xff3a58ad) << 7;
        word ^= (word & 0xffffdf8c) << 15;
        return word ^ (word >> 18);
    }

    // 1D6E40 converts the unsigned word to a float before scaling.
    public float Unit() => NextWord() * (1f / 4294967296f);
}
