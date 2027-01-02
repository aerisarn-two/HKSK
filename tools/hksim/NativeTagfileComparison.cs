using System.Collections;
using System.Numerics;
using System.Text.Json;
using HKSK.Havok;
using HKX2;

/// <summary>Compare the live hkDataWorldDict to HKX2 members, without serializing either back to Havok.</summary>
internal sealed class NativeTagfileComparison
{
    private readonly Dictionary<int, object> objects = [];
    private readonly HashSet<object> identities = new(ReferenceEqualityComparer.Instance);
    private int files, instances, structs, aliases, arrays, fields, scalars;

    internal static void Run(string meshes)
    {
        var comparison = new NativeTagfileComparison();
        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            string path = doc.RootElement.GetProperty("path").GetString()!;
            var file = HavokFile.Load(Path.Combine(meshes, path));
            comparison.objects.Clear();
            comparison.identities.Clear();
            comparison.Compare(doc.RootElement.GetProperty("root"), file.Root, path);
            comparison.files++;
        }
        if (comparison.files == 0) throw new InvalidDataException("Expected native tagfile snapshots.");
        Console.WriteLine(JsonSerializer.Serialize(new { comparison.files, comparison.instances, comparison.structs,
            comparison.aliases, comparison.arrays, comparison.fields, comparison.scalars }));
    }

    private void Compare(JsonElement expected, object? actual, string path)
    {
        void Check(bool ok)
        {
            if (!ok) throw new InvalidDataException($"Mismatch at {path}: {expected} vs {actual}.");
        }
        if (expected.ValueKind == JsonValueKind.Object)
        {
            if (expected.TryGetProperty("ref", out var reference))
            {
                Check(ReferenceEquals(objects[reference.GetInt32()], actual));
                aliases++;
                return;
            }
            Check(actual is IHavokObject && actual.GetType().Name == expected.GetProperty("type").GetString());
            if (expected.TryGetProperty("id", out var id))
            {
                objects.Add(id.GetInt32(), actual!);
                Check(identities.Add(actual!));
                instances++;
            }
            else structs++;
            foreach (var field in expected.GetProperty("fields").EnumerateObject())
            {
                var member = actual!.GetType().GetProperty("m_" + field.Name)
                    ?? throw new InvalidDataException($"Missing {path}.{field.Name}.");
                fields++;
                Compare(field.Value, member.GetValue(actual), path + "." + field.Name);
            }
        }
        else if (expected.ValueKind == JsonValueKind.Array)
        {
            IList values = actual switch
            {
                Vector4 v => new float[] { v.X, v.Y, v.Z, v.W },
                Quaternion q => new float[] { q.X, q.Y, q.Z, q.W },
                Matrix4x4 m => new float[] { m.M11,m.M12,m.M13,m.M14, m.M21,m.M22,m.M23,m.M24, m.M31,m.M32,m.M33,m.M34 },
                IList list => list,
                _ => throw new InvalidDataException($"Expected an array at {path}.")
            };
            arrays++;
            Check(values.Count == expected.GetArrayLength());
            for (int i = 0; i < values.Count; i++) Compare(expected[i], values[i], $"{path}[{i}]");
        }
        else
        {
            scalars++;
            Check(expected.ValueKind switch
            {
                JsonValueKind.Null => actual == null,
                JsonValueKind.String => actual is string text && text == expected.GetString(),
                JsonValueKind.Number when actual is float f => BitConverter.SingleToInt32Bits(f) == expected.GetInt32(),
                JsonValueKind.Number => actual != null && Convert.ToInt64(actual) == expected.GetInt64(),
                _ => false
            });
        }
    }
}
