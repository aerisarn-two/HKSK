using System.Numerics;
using HKSK.Simulation;
using NIFSharp;
using static ParticleProbe;

internal static class NifParticleAppearance
{
    internal static SequenceParticleColor Color(NifModel model, NifItem item)
    {
        NifItem Field(string key) => model.FindItem(item, key) ?? throw new InvalidDataException($"Missing {key}.");
        float F(string key) => Field(key).Value.ToFloat();
        var colors = Field("Colors").Children.Select(c => c.Value.Get<NifColor4>())
            .Select(c => new Vector4(c.R, c.G, c.B, c.A)).ToArray();
        if (colors.Length != 3) throw new InvalidDataException("Expected three particle colors.");
        return new(colors[0], colors[1], colors[2], F("Fade In Percent"), F("Fade Out Percent"),
            F("Color 1 End Percent"), F("Color 1 Start Percent"), F("Color 2 End Percent"), F("Color 2 Start Percent"));
    }

    internal static float[] Scales(NifModel model, NifItem item) =>
        model.FindItem(item, "Scales")?.Children.Select(s => s.Value.ToFloat()).ToArray()
        ?? throw new InvalidDataException("Missing particle scales.");

    internal static int[] Raw(SequenceParticleColor c) => Words(c.First.X, c.First.Y, c.First.Z, c.First.W,
        c.Middle.X, c.Middle.Y, c.Middle.Z, c.Middle.W, c.Last.X, c.Last.Y, c.Last.Z, c.Last.W,
        c.FadeIn, c.FadeOut, c.FirstEnd, c.MiddleStart, c.MiddleEnd, c.LastStart);

    internal static IEnumerable<object> Probe(string directory)
    {
        var schema = NifXmlDatabase.LoadEmbedded();
        foreach (var (path, bytes) in NifScene.Scenes(directory))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var model = NifModel.Load(stream, schema);
            foreach (var item in model.Blocks)
            {
                if (item.Name is not ("BSPSysSimpleColorModifier" or "BSPSysScaleModifier")) continue;
                int block = model.IndexOf(item);
                var age = new List<float> { -.1f, 0, .03f, .29f, .5f, .875f, 1, 1.1f };
                void Around(float v) => age.AddRange([MathF.BitDecrement(v), v, MathF.BitIncrement(v)]);
                int[] settings, expected;
                if (item.Name == "BSPSysSimpleColorModifier")
                {
                    var c = Color(model, item);
                    settings = Raw(c);
                    foreach (float t in new[] { c.FadeIn, c.FadeOut, c.FirstEnd, c.MiddleStart, c.MiddleEnd, c.LastStart })
                        Around(t);
                    expected = age.Select(t => c.Sample(t)).SelectMany(v => Words(v.X, v.Y, v.Z, v.W)).ToArray();
                }
                else
                {
                    var samples = Scales(model, item);
                    var scale = new SequenceParticleScale(samples);
                    settings = Words(samples);
                    for (int i = 0; i < samples.Length; i++) Around(i / (samples.Length - 1f));
                    expected = Words(age.Select(scale.Sample).ToArray());
                }
                yield return new { path, block, item.Name, settings, age = Words(age.ToArray()), expected };
            }
        }
    }
}
