using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Text;
using HKX2;
using Type = System.Type;

namespace HKSK.Havok;

/// <summary>Skyrim binary tagfiles, projected onto the same HKX2 objects as packfiles.</summary>
internal sealed class BinaryTagfile(BinaryReader input)
{
    internal const ulong Magic = 0xd011facecab00d1e;
    private enum Tag { Header = 1, Class, Object, Remember, Reference, Null, End }
    private enum Kind { Ignored, Byte, Integer, Real, Vector, Vector8, Vector12, Vector16, Pointer, Struct, String }
    private const int ArrayFlag = 16;
    private const int MaxDepth = 128;
    private sealed record Member(string Name, Kind Kind, bool Array, string? Target);
    private sealed record Schema(string Name, Member[] Members);
    private readonly List<string?> strings = ["", null];
    private readonly List<Schema> classes = [new("", [])];
    private readonly Dictionary<string, Schema> byName = [];
    private readonly List<IHavokObject?> objects = [];
    private readonly List<(int Index, Action<object?> Assign)> pending = [];
    private static readonly Dictionary<string, Type> Types = typeof(IHavokObject).Assembly.GetTypes()
        .Where(t => !t.IsAbstract && typeof(IHavokObject).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
        .ToDictionary(t => t.Name);
    private int version;
    private int remaining = 1_000_000;

    // C68470: sign in bit zero, then six magnitude bits and seven per continuation.
    private long Number()
    {
        int first = input.ReadByte(), part = first;
        ulong magnitude = (ulong)((first & 127) >> 1);
        for (int shift = 6; part >= 128; shift += 7)
        {
            part = input.ReadByte();
            if (shift > 62 || shift == 62 && part > 2) throw new InvalidDataException("Tagfile integer overflow.");
            magnitude |= (ulong)(part & 127) << shift;
        }
        bool negative = (first & 1) != 0;
        if (magnitude > (ulong)long.MaxValue + (negative ? 1UL : 0UL))
            throw new InvalidDataException("Tagfile integer overflow.");
        return negative ? -(long)magnitude : (long)magnitude;
    }

    private int Index(int limit = int.MaxValue)
    {
        long value = Number();
        return value >= 0 && value < limit ? (int)value : throw new InvalidDataException($"Bad tagfile index {value}.");
    }

    private void Reserve(int count)
    {
        if (count > remaining) throw new InvalidDataException("Tagfile allocation limit exceeded.");
        remaining -= count;
    }

    private string? Text()
    {
        long n = Number();
        if (n <= 0)
            return n > -strings.Count ? strings[(int)-n] : throw new InvalidDataException("Bad tagfile string index.");
        if (n > 1_048_576) throw new InvalidDataException("Oversized tagfile string.");
        byte[] bytes = input.ReadBytes((int)n);
        if (bytes.Length != n) throw new EndOfStreamException();
        string value = Encoding.UTF8.GetString(bytes);
        strings.Add(value);
        return value;
    }

    private string Name() => Text() is { Length: > 0 } name ? name : throw new InvalidDataException("Missing tagfile name.");

    private void Define()
    {
        string name = Name();
        _ = Index(); // saved class version; match serialized members by name, not ABI offset
        var inherited = classes[Index(classes.Count)].Members;
        int count = Index(4097);
        Reserve(inherited.Length + count + 1);
        Member[] members = new Member[inherited.Length + count];
        inherited.CopyTo(members, 0);
        for (int i = inherited.Length; i < members.Length; i++)
        {
            string key = Name();
            int code = Index();
            var kind = (Kind)(code & ~ArrayFlag);
            if (!Enum.IsDefined(kind)) throw new NotSupportedException($"Tagfile member type {code} at {name}.{key}.");
            members[i] = new(key, kind, (code & ArrayFlag) != 0, kind is Kind.Pointer or Kind.Struct ? Name() : null);
        }
        Schema schema = new(name, members);
        if (!byName.TryAdd(name, schema)) throw new InvalidDataException($"Repeated tagfile class {name}.");
        classes.Add(schema);
    }

    private static object Integer(Type type, long n) => Type.GetTypeCode(type) switch
    {
        TypeCode.Boolean => n != 0,
        TypeCode.UInt64 => unchecked((ulong)n),
        TypeCode.UInt32 when n >= int.MinValue && n <= uint.MaxValue => unchecked((uint)n),
        TypeCode.UInt16 when n >= short.MinValue && n <= ushort.MaxValue => unchecked((ushort)n),
        TypeCode.Byte when n >= sbyte.MinValue && n <= byte.MaxValue => unchecked((byte)n),
        TypeCode.Int64 or TypeCode.Int32 or TypeCode.Int16 or TypeCode.SByte => Convert.ChangeType(n, type),
        _ => throw new InvalidDataException($"Cannot store tagfile integer {n} in {type.Name}.")
    };

    private Vector4 Vector() => new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle());

    private void Value(Member member, Type type, Action<object?> assign, int depth)
    {
        switch (member.Kind)
        {
            case Kind.Byte: assign(Integer(type, input.ReadByte())); break;
            case Kind.Integer: assign(Integer(type, Number())); break;
            case Kind.Real when type == typeof(float): assign(input.ReadSingle()); break;
            case Kind.String when type == typeof(string): assign(Text()); break;
            case Kind.Vector when type == typeof(Vector4): assign(Vector()); break;
            case Kind.Vector when type == typeof(Quaternion):
                var v = Vector();
                assign(new Quaternion(v.X, v.Y, v.Z, v.W));
                break;
            case Kind.Vector12 when type == typeof(Matrix4x4):
                var p = Vector();
                var q = Vector();
                var s = Vector();
                assign(new Matrix4x4(p.X,p.Y,p.Z,p.W, q.X,q.Y,q.Z,q.W, s.X,s.Y,s.Z,s.W, 0,0,0,0));
                break;
            case Kind.Pointer:
                // C68730/C68880: v0 descends now; v3 can refer to an object not yet read.
                if (version == 0) assign(Object((Tag)Index(), depth + 1));
                else pending.Add((Index(), assign));
                break;
            default: throw new NotSupportedException($"Tagfile {member.Name}: {member.Kind} as {type.Name}.");
        }
    }

    // Struct arrays store one presence mask followed by columns. A nested
    // struct is another set of columns, including its own shared mask.
    private void Column(Member member, Type type, int count, bool column, Action<int, object?> assign, int depth)
    {
        Reserve(count);
        if (member.Kind == Kind.Struct)
        {
            if (!byName.TryGetValue(member.Target!, out var schema))
                throw new InvalidDataException($"Unknown struct {member.Target}.");
            var rows = new IHavokObject[count];
            for (int i = 0; i < count; i++) assign(i, rows[i] = Create(schema));
            Fields(schema, rows, column, depth + 1);
            return;
        }
        if (column && version == 3 && member.Kind == Kind.Integer && Index() is not (4 or 8))
            throw new InvalidDataException("Bad tagfile integer column width.");
        for (int i = 0; i < count; i++)
        {
            int slot = i;
            Value(member, type, value => assign(slot, value), depth);
        }
    }

    private void Fields(Schema schema, IHavokObject[] rows, bool column, int depth)
    {
        if (depth > MaxDepth) throw new InvalidDataException("Excessive tagfile nesting.");
        var mask = input.ReadBytes((schema.Members.Length + 7) / 8);
        if (mask.Length * 8 < schema.Members.Length) throw new EndOfStreamException();
        for (int j = 0; j < schema.Members.Length; j++)
        {
            if ((mask[j / 8] & (1 << (j % 8))) == 0) continue;
            var member = schema.Members[j];
            var property = Types[schema.Name].GetProperty("m_" + member.Name, BindingFlags.Instance | BindingFlags.Public)
                ?? throw new NotSupportedException($"Unknown tagfile property {schema.Name}.{member.Name}.");
            Type type = property.PropertyType;
            if (!member.Array)
            {
                Column(member, type, rows.Length, column, (i, value) => property.SetValue(rows[i], value), depth);
                continue;
            }
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(IList<>))
                throw new NotSupportedException($"Tagfile array {schema.Name}.{member.Name} as {type.Name}.");
            Type element = type.GenericTypeArguments[0];
            foreach (var row in rows)
            {
                int count = Index(remaining + 1);
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element), count)!;
                object? zero = element.IsValueType ? Activator.CreateInstance(element) : null;
                for (int i = 0; i < count; i++) list.Add(zero);
                property.SetValue(row, list);
                Column(member, element, count, true, (i, value) => list[i] = value, depth);
            }
        }
    }

    private static IHavokObject Create(Schema schema) => Types.TryGetValue(schema.Name, out var type)
        ? (IHavokObject)Activator.CreateInstance(type)!
        : throw new NotSupportedException($"Unknown tagfile class {schema.Name}.");

    private IHavokObject? Object(Tag tag, int depth)
    {
        if (tag == Tag.Null) return null;
        if (tag == Tag.Reference) return objects[Index(objects.Count)];
        if (tag is not (Tag.Object or Tag.Remember)) throw new InvalidDataException($"Unexpected tagfile record {tag}.");
        Reserve(1);
        Schema schema = classes[Index(classes.Count)];
        var row = Create(schema);
        if (tag == Tag.Remember) objects.Add(row);
        Fields(schema, [row], false, depth);
        return row;
    }

    internal hkRootLevelContainer Read()
    {
        if ((Tag)Index() != Tag.Header) throw new InvalidDataException("Missing tagfile header.");
        version = Index();
        if (version is not (0 or 3)) throw new NotSupportedException($"Binary tagfile version {version}.");
        if (version == 3) objects.Add(null);
        Tag tag;
        while ((tag = (Tag)Index()) == Tag.Class) Define();
        var root = Object(tag, 0);
        if (version == 3)
        {
            if (tag != Tag.Remember) throw new InvalidDataException("Expected a remembered tagfile root.");
            while ((tag = (Tag)Index()) == Tag.Remember) Object(tag, 0);
            if (tag != Tag.End) throw new InvalidDataException($"Unexpected tagfile record {tag}.");
            foreach (var (index, assign) in pending)
            {
                if (index >= objects.Count) throw new InvalidDataException($"Missing tagfile object {index}.");
                assign(objects[index]);
            }
        }
        if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("Trailing tagfile data.");
        return root as hkRootLevelContainer ?? throw new InvalidDataException("Missing tagfile root container.");
    }
}
