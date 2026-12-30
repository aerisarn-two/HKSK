using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace HKSK.Cache;

/// <summary>
/// One point of the authored sweep: ladder input <c>X</c> and resulting
/// root-motion speed <c>Y</c>.
/// </summary>
/// <remarks>
/// Both use the movement type's speed scale. The engine looks up a desired
/// <c>Y</c> to find the <c>X</c> to feed the blend. See <c>docs/speed-data.md</c> §4.2.
/// </remarks>
public readonly record struct SpeedPoint(float X, float Y)
{
    public override string ToString() =>
        $"({X.ToString("G6", CultureInfo.InvariantCulture)}, {Y.ToString("G6", CultureInfo.InvariantCulture)})";
}

/// <summary>
/// The response curve for one heading, stored in sweep order.
/// </summary>
/// <remarks>
/// <see cref="Direction"/> is a compass in [0,1]: 0.00 ahead, 0.25 right, 0.50
/// behind, 0.75 left. An entry carries 19 of these, 0.00 to 0.90 in steps of
/// 0.05; a heading past the last stored direction wraps to the forward record.
///
/// The points are the breakpoints of a piecewise curve, not a dense sampling --
/// a median record keeps about 11 of some 650 swept positions -- and the
/// consumer interpolates linearly between them.
/// </remarks>
public sealed class SpeedRecord
{
    /// <summary>The heading this curve is for.</summary>
    public float Direction { get; set; }

    /// <summary>The retained breakpoints, in non-decreasing <c>X</c> order.</summary>
    public List<SpeedPoint> Points { get; set; } = [];

    /// <summary>
    /// Returns the blend input X for a desired speed Y, as Skyrim 1.7.104 does.
    /// </summary>
    /// <remarks>
    /// The query at RVA 0xbdd870 searches the second float in file order, even
    /// where Y is not monotone. An insertion at zero interpolates from the
    /// origin; an empty curve or insertion past the end passes the goal through.
    /// Use <see cref="SampleForward"/> to evaluate the authored sweep instead.
    /// </remarks>
    public float Sample(float goalSpeed)
    {
        int i = SpeedLookup.Search(Points, goalSpeed, static p => p.Y);
        if (i == Points.Count) return goalSpeed;

        SpeedPoint lo = i == 0 ? default : Points[i - 1];
        SpeedPoint hi = Points[i];
        float span = hi.Y - lo.Y;
        // FLT_EPSILON is the spacing at 1, not .NET's smallest positive float.
        const float epsilon = 1.1920929e-7f;
        float t = MathF.Abs(span) > epsilon ? (hi.Y - goalSpeed) / span : 1f;
        return (1f - t) * hi.X + t * lo.X;
    }

    /// <summary>
    /// Evaluates the authored sweep X → Y, preserving the original forward
    /// interpolation and pass-through beyond the final X for rebuild comparisons.
    /// </summary>
    public float SampleForward(float blendInput)
    {
        int i = 0;
        while (i < Points.Count && Points[i].X < blendInput) i++;
        if (i == Points.Count) return blendInput;

        SpeedPoint lo = i == 0 ? default : Points[i - 1];
        SpeedPoint hi = Points[i];
        float span = hi.X - lo.X;
        if (Math.Abs(span) <= float.Epsilon) return hi.Y;

        float t = (hi.X - blendInput) / span;
        return (1f - t) * hi.Y + t * lo.Y;
    }

    /// <summary>The 19 direction values an entry's records carry, in order.</summary>
    /// <remarks>
    /// Float <em>accumulation</em> of <c>+0.05f</c>, which is not the same as
    /// <c>0.05f * i</c>: the two diverge from i = 7, and the shipped files are
    /// bit-identical to accumulation. A writer that multiplies will produce a
    /// file that differs from Bethesda's in 12 of every 19 records.
    /// </remarks>
    public static IEnumerable<float> StandardDirections()
    {
        for (float d = 0.0f; d < 0.95f; d += 0.05f) yield return d;
    }

    /// <summary>How far a dropped point may sit from the line that replaces it.</summary>
    public const float RetentionTolerance = 2f;

    /// <summary>
    /// The breakpoints the shipped file keeps out of a dense sweep.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A greedy pass from the first point: the line from the last kept point is
    /// stretched one sample at a time, and when some sample it would skip lies more
    /// than <see cref="RetentionTolerance"/> units above or below it, the sample
    /// before is kept and becomes the new start. The last sample is always kept.
    /// </para>
    /// <para>
    /// Measured, not assumed (<c>docs/speed-data.md</c> §9): run over the 225
    /// records whose curve the rebuild reproduces to within 0.001 units it gives
    /// every one's retained blend inputs exactly, and it falls away as the curve it
    /// is fed does.
    /// Douglas-Peucker and relative tolerances match none; 1.99 and 2.01 match
    /// barely half of what 2 does.
    /// </para>
    /// <para>
    /// Not reproduced: 1,162 shipped records write their last point twice. None of
    /// the 271 whose last segment is exactly flat does and 1,106 of the 1,307 whose
    /// last segment slopes do, and the rest is not a property of the curve --
    /// <c>SteamProject</c>'s 19 records are identical at the end and split 16 to 3.
    /// </para>
    /// </remarks>
    public static List<SpeedPoint> Retain(IReadOnlyList<SpeedPoint> sweep, float tolerance = RetentionTolerance)
    {
        ArgumentNullException.ThrowIfNull(sweep);
        if (sweep.Count <= 2) return [.. sweep];

        // The line from the anchor covers every skipped sample exactly when its slope
        // lies inside all of their tolerance bands, so the bands are intersected as
        // the line stretches rather than re-checked from the anchor each time: the
        // same choice of points in one pass, where checking again is quadratic in
        // the run and a flat tail of several thousand samples took seconds.
        List<SpeedPoint> kept = [sweep[0]];
        SpeedPoint anchor = sweep[0];
        double lowest = double.NegativeInfinity, highest = double.PositiveInfinity;

        for (int next = 1; next < sweep.Count; next++)
        {
            SpeedPoint b = sweep[next];
            double run = (double)b.X - anchor.X;
            double slope = ((double)b.Y - anchor.Y) / run;

            if (slope < lowest || slope > highest)
            {
                anchor = sweep[next - 1];
                kept.Add(anchor);
                lowest = double.NegativeInfinity;
                highest = double.PositiveInfinity;
                next--;    // stretch again from the new start
                continue;
            }

            lowest = Math.Max(lowest, ((double)b.Y - tolerance - anchor.Y) / run);
            highest = Math.Min(highest, ((double)b.Y + tolerance - anchor.Y) / run);
        }

        kept.Add(sweep[^1]);
        return kept;
    }
}

/// <summary>
/// One locomotion state's table: 19 curves, one per heading.
/// </summary>
/// <remarks>
/// <see cref="Key"/> is the value of the behaviour graph's <c>iState</c>
/// variable, which the graph declares as the initial value of an
/// <c>iState_&lt;MOVT&gt;</c> variable in the project's root behaviour file. It
/// is not a state machine id.
/// </remarks>
public sealed class SpeedEntry
{
    /// <summary>The locomotion state id this table answers for.</summary>
    public uint Key { get; set; }

    /// <summary>The per-heading curves. 19 in every well-formed entry.</summary>
    public List<SpeedRecord> Records { get; set; } = [];

    /// <summary>
    /// Whether this entry describes nothing.
    /// </summary>
    /// <remarks>
    /// Two of the shipped 88 are malformed this way, both in the Falmer's block,
    /// and a reader must tolerate them rather than treat the file as corrupt.
    /// </remarks>
    public bool IsEmpty => Records.Count == 0;

    /// <summary>
    /// Picks one heading and returns the blend input for the requested speed.
    /// </summary>
    /// <remarks>
    /// Selects the exact heading or the next higher one, wrapping to record
    /// zero past the last heading. Adjacent records are never blended.
    /// Returns <paramref name="goalSpeed"/> unchanged when the entry is empty.
    /// </remarks>
    public float Sample(float direction, float goalSpeed) =>
        RecordFor(direction)?.Sample(goalSpeed) ?? goalSpeed;

    /// <summary>Evaluates X → Y for the same heading selection as <see cref="Sample"/>.</summary>
    public float SampleForward(float direction, float blendInput) =>
        RecordFor(direction)?.SampleForward(blendInput) ?? blendInput;

    private SpeedRecord? RecordFor(float direction)
    {
        if (Records.Count == 0) return null;
        int i = SpeedLookup.Search(Records, direction, static r => r.Direction);
        return Records[i == Records.Count ? 0 : i];
    }
}

internal static class SpeedLookup
{
    // An exact hit stops at the current midpoint, not the start of a plateau.
    internal static int Search<T>(List<T> rows, float key, Func<T, float> value)
    {
        int lo = 0, hi = rows.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            float v = value(rows[mid]);
            if (v < key) lo = mid + 1;
            else if (v > key) hi = mid - 1;
            else return mid;
        }
        return lo;
    }
}

/// <summary>
/// One project's speed tables, one entry per sampled locomotion state.
/// </summary>
public sealed class SpeedProjectBlock
{
    /// <summary>
    /// The block format version. Every one of the 49 shipped blocks says 1, so
    /// nothing else has been seen and nothing else is written.
    /// </summary>
    public uint Version { get; set; } = 1;

    /// <summary>The sampled states, in file order.</summary>
    public List<SpeedEntry> Entries { get; set; } = [];

    /// <summary>Finds the table for a locomotion state.</summary>
    public SpeedEntry? Entry(uint key) => Entries.FirstOrDefault(e => e.Key == key);

    /// <summary>AE 63823 searches signed state keys in file order. Unlike
    /// <see cref="Entry"/>, an exact hit stops at the current midpoint.</summary>
    public float Sample(int state, float direction, float goalSpeed)
    {
        int lo = 0, hi = Entries.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            int key = unchecked((int)Entries[mid].Key);
            if (state < key) hi = mid - 1;
            else if (state > key) lo = mid + 1;
            else return Entries[mid].Sample(direction, goalSpeed);
        }
        return goalSpeed;
    }
}

/// <summary>
/// <c>speeddatasinglefile.txt</c>: the third file of the animation cache.
/// </summary>
/// <remarks>
/// A binary file despite the name -- an ASCII dirlist, then 32-bit words from
/// byte 1943 on in the shipped file. It maps a project's state, direction and
/// desired speed to the blend parameter for a locomotion ladder.
///
/// <c>bUseSpeedSampler:Animation</c> defaults to 1. Sampling here assumes the
/// gate is enabled; a disabled sampler passes the goal through.
///
/// Read-then-write is byte-exact, as with the other two cache files. The format
/// and everything known about the contents are in <c>docs/speed-data.md</c>.
/// </remarks>
public sealed class SpeedDataFile
{
    /// <summary>The merged file's name.</summary>
    public const string FileName = "speeddatasinglefile.txt";

    /// <summary>
    /// The project list at the head of the file, verbatim.
    /// </summary>
    /// <remarks>
    /// Each line is <c>&lt;Project&gt;Data\&lt;Project&gt;.spd</c>. The blocks
    /// follow in this order with no index and no length prefix, so the list is
    /// what names them: <see cref="Blocks"/>[i] belongs to <see cref="Projects"/>[i].
    /// </remarks>
    public List<string> Projects { get; set; } = [];

    /// <summary>The per-project blocks, in <see cref="Projects"/> order.</summary>
    public List<SpeedProjectBlock> Blocks { get; set; } = [];

    /// <summary>The project stems, with the <c>Data\....spd</c> decoration removed.</summary>
    public IEnumerable<string> ProjectNames => Projects.Select(StemOf);

    /// <summary>Finds a project's block by name, with or without the decoration.</summary>
    public SpeedProjectBlock? Block(string projectName)
    {
        for (int i = 0; i < Projects.Count && i < Blocks.Count; i++)
            if (string.Equals(StemOf(Projects[i]), projectName, StringComparison.OrdinalIgnoreCase))
                return Blocks[i];

        return null;
    }

    /// <summary>
    /// Returns the engine's blend input X for a desired speed Y.
    /// </summary>
    /// <remarks>
    /// Returns <paramref name="goalSpeed"/> unchanged when the project or the
    /// state is absent. This is the modifier's output, not measured actor motion.
    /// </remarks>
    public float Sample(string projectName, uint state, float direction, float goalSpeed) =>
        Block(projectName)?.Sample(unchecked((int)state), direction, goalSpeed) ?? goalSpeed;

    /// <summary>Evaluates the authored sweep X → Y for a project, state and heading.</summary>
    public float SampleForward(string projectName, uint state, float direction, float blendInput) =>
        Block(projectName)?.Entry(state)?.SampleForward(direction, blendInput) ?? blendInput;

    /// <summary>Strips <c>Data\&lt;name&gt;.spd</c> down to the project stem.</summary>
    public static string StemOf(string listing)
    {
        ArgumentNullException.ThrowIfNull(listing);

        int slash = listing.IndexOf('\\');
        string head = slash < 0 ? listing : listing[..slash];
        return head.EndsWith("Data", StringComparison.Ordinal) ? head[..^4] : head;
    }

    /// <summary>Builds the dirlist line for a project stem.</summary>
    public static string ListingFor(string projectStem) => $@"{projectStem}Data\{projectStem}.spd";

    public static SpeedDataFile Load(string path) => Parse(File.ReadAllBytes(path));

    /// <summary>Reads the file.</summary>
    /// <exception cref="InvalidDataException">The bytes are not this format.</exception>
    public static SpeedDataFile Parse(ReadOnlySpan<byte> bytes)
    {
        var file = new SpeedDataFile();
        int pos = 0;

        int count = int.Parse(ReadLine(bytes, ref pos), CultureInfo.InvariantCulture);
        if (count < 0) throw new InvalidDataException($"negative project count {count}");

        for (int i = 0; i < count; i++) file.Projects.Add(ReadLine(bytes, ref pos));

        for (int i = 0; i < count; i++)
        {
            var block = new SpeedProjectBlock { Version = ReadU32(bytes, ref pos) };
            int entries = checked((int)ReadU32(bytes, ref pos));

            for (int e = 0; e < entries; e++)
            {
                var entry = new SpeedEntry { Key = ReadU32(bytes, ref pos) };
                int records = checked((int)ReadU32(bytes, ref pos));

                for (int r = 0; r < records; r++)
                {
                    var record = new SpeedRecord { Direction = ReadF32(bytes, ref pos) };
                    int points = checked((int)ReadU32(bytes, ref pos));

                    record.Points.Capacity = points;
                    for (int p = 0; p < points; p++)
                        record.Points.Add(new SpeedPoint(ReadF32(bytes, ref pos), ReadF32(bytes, ref pos)));

                    entry.Records.Add(record);
                }

                block.Entries.Add(entry);
            }

            file.Blocks.Add(block);
        }

        if (pos != bytes.Length)
            throw new InvalidDataException($"{bytes.Length - pos} trailing bytes after the last block");

        return file;
    }

    /// <summary>Writes the file.</summary>
    /// <remarks>
    /// Reproduces the shipped bytes exactly for a file that was read and not
    /// edited. The dirlist is ASCII with CRLF endings; everything after it is
    /// little-endian 32-bit words with no padding.
    /// </remarks>
    public byte[] Write()
    {
        if (Projects.Count != Blocks.Count)
            throw new InvalidOperationException(
                $"{Projects.Count} projects listed but {Blocks.Count} blocks: the dirlist names the blocks");

        // The merged loader parses the count line with radix 10 into a u16, so a
        // longer list would be read back wrong by the game however well it writes.
        if (Projects.Count > ushort.MaxValue)
            throw new InvalidOperationException(
                $"{Projects.Count} projects: the game reads the dirlist count as a u16, so at most {ushort.MaxValue}");

        var header = new StringBuilder();
        header.Append(Projects.Count.ToString(CultureInfo.InvariantCulture)).Append(CacheText.NewLine);
        foreach (string listing in Projects) header.Append(listing).Append(CacheText.NewLine);

        byte[] dirlist = Encoding.ASCII.GetBytes(header.ToString());

        var body = new List<byte>(capacity: 1 << 18);
        foreach (SpeedProjectBlock block in Blocks)
        {
            WriteU32(body, block.Version);
            WriteU32(body, (uint)block.Entries.Count);

            foreach (SpeedEntry entry in block.Entries)
            {
                WriteU32(body, entry.Key);
                WriteU32(body, (uint)entry.Records.Count);

                foreach (SpeedRecord record in entry.Records)
                {
                    WriteF32(body, record.Direction);
                    WriteU32(body, (uint)record.Points.Count);

                    foreach (SpeedPoint point in record.Points)
                    {
                        WriteF32(body, point.X);
                        WriteF32(body, point.Y);
                    }
                }
            }
        }

        var outp = new byte[dirlist.Length + body.Count];
        dirlist.CopyTo(outp, 0);
        body.CopyTo(outp, dirlist.Length);
        return outp;
    }

    public void Save(string path) => File.WriteAllBytes(path, Write());

    private static string ReadLine(ReadOnlySpan<byte> bytes, ref int pos)
    {
        int start = pos;
        while (pos < bytes.Length && bytes[pos] != (byte)'\n') pos++;
        if (pos >= bytes.Length) throw new InvalidDataException("the dirlist ends without a newline");

        int end = pos;
        if (end > start && bytes[end - 1] == (byte)'\r') end--;

        pos++;
        return Encoding.ASCII.GetString(bytes[start..end]);
    }

    private static uint ReadU32(ReadOnlySpan<byte> bytes, ref int pos)
    {
        Need(bytes, pos, 4);
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(bytes[pos..]);
        pos += 4;
        return value;
    }

    private static float ReadF32(ReadOnlySpan<byte> bytes, ref int pos)
    {
        Need(bytes, pos, 4);
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes[pos..]);
        pos += 4;
        return value;
    }

    private static void Need(ReadOnlySpan<byte> bytes, int pos, int n)
    {
        if (pos + n > bytes.Length)
            throw new InvalidDataException($"the file ends {pos + n - bytes.Length} bytes into a {n}-byte field at {pos}");
    }

    private static void WriteU32(List<byte> outp, uint value)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(word, value);
        outp.AddRange(word);
    }

    private static void WriteF32(List<byte> outp, float value)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(word, value);
        outp.AddRange(word);
    }
}
