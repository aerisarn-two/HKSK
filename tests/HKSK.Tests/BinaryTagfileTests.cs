using HKSK.Havok;
using HKX2;
using Xunit;

namespace HKSK.Tests;

public class BinaryTagfileTests
{
    // Two variants share one instance. Version 0 embeds it in the first
    // column entry, whereas both v3 references precede the definition.
    private static byte[] Fixture(bool legacy)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(BinaryTagfile.Magic);
        void Bytes(params byte[] data) => writer.Write(data);
        void Text(string s)
        {
            writer.Write((byte)(2 * s.Length));
            writer.Write(System.Text.Encoding.ASCII.GetBytes(s));
        }
        Bytes(2, legacy ? (byte)0 : (byte)6, 4);
        Text("hkRootLevelContainer");
        Bytes(0, 0, 2);
        Text("namedVariants");
        Bytes(50);
        Text("hkRootLevelContainerNamedVariant");
        Bytes(4, 9, 0, 0, 4);
        Text("name");
        Bytes(20);
        Text("variant");
        Bytes(16);
        Text("hkReferencedObject");
        Bytes(4);
        Text("hkbProjectData");
        Bytes(0, 0, 2);
        Text("defaultEventMode");
        Bytes(4, legacy ? (byte)6 : (byte)8, 2, 1, 4, 3);
        Text("First");
        Text("Second");
        if (legacy) Bytes(8, 6, 1, 4, 10, 0);
        else Bytes(4, 4, 8, 6, 1, 4, 14);
        return stream.ToArray();
    }

    private static HavokFile Load(byte[] data)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, data);
            return HavokFile.Load(path);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedVariantsPreserveIdentityAndColumnOrder(bool legacy)
    {
        var file = Load(Fixture(legacy));
        var variants = file.Root.m_namedVariants;
        Assert.Equal(["First", "Second"], variants.Select(v => v!.m_name));
        Assert.Same(variants[0]!.m_variant, variants[1]!.m_variant);
        Assert.Equal(2, Assert.Single(file.All<hkbProjectData>()).m_defaultEventMode);
    }

    [Fact]
    public void RejectsDanglingFixupsAndIncompleteStreams()
    {
        var data = Fixture(false);
        Assert.Throws<InvalidDataException>(() => Load(data[..^1]));
        Assert.Throws<InvalidDataException>(() => Load([.. data, 0]));
        data[^6] = 6;
        Assert.Throws<InvalidDataException>(() => Load(data));
    }
}
