using HKSK.Cache;
using HKSK.Model;
using Xunit;

namespace HKSK.Tests;

/// <summary>
/// The speed sampler file, read and written.
/// </summary>
/// <remarks>
/// The bar is the same as for the other two cache files: reproducing Bethesda's
/// own bytes, not merely parsing to a model that round-trips through itself.
/// This one is binary, so the check is over bytes rather than text, and the
/// float fields make it strict -- any value the reader mangles shows up.
/// </remarks>
public class SpeedDataTests
{
    [CorpusFact]
    public void TheMergedSpeedDataSurvivesByteForByte()
    {
        byte[] original = File.ReadAllBytes(Corpus.SpeedData);
        byte[] written = SpeedDataFile.Parse(original).Write();

        Assert.Equal(original.Length, written.Length);

        for (int i = 0; i < original.Length; i++)
            if (original[i] != written[i])
                Assert.Fail($"byte {i} differs: {original[i]:X2} became {written[i]:X2}");
    }

    /// <summary>
    /// The counts the format section quotes, checked against the file.
    /// </summary>
    /// <remarks>
    /// Exact numbers on purpose. They are what the documented size arithmetic
    /// rests on, and if the shipped file ever differs from them the doc is wrong
    /// rather than the reader.
    /// </remarks>
    [CorpusFact]
    public void TheShippedFileHasTheDocumentedShape()
    {
        SpeedDataFile file = SpeedDataFile.Load(Corpus.SpeedData);

        Assert.Equal(49, file.Projects.Count);
        Assert.Equal(49, file.Blocks.Count);
        Assert.All(file.Blocks, b => Assert.Equal(1u, b.Version));

        int entries = file.Blocks.Sum(b => b.Entries.Count);
        int records = file.Blocks.Sum(b => b.Entries.Sum(e => e.Records.Count));
        int points = file.Blocks.Sum(b => b.Entries.Sum(e => e.Records.Sum(r => r.Points.Count)));

        Assert.Equal(88, entries);
        Assert.Equal(1634, records);
        Assert.Equal(18302, points);

        // sizeof: 8 bytes of header per block, entry and record; 8 per point.
        long body = (file.Blocks.Count + entries + records + points) * 8L;
        Assert.Equal(160584, body);
    }

    /// <summary>
    /// Two of the 88 entries describe nothing, and a reader must not choke.
    /// </summary>
    /// <remarks>
    /// Both are the Falmer's. One key is INT_MIN; the other is 0x626E7572,
    /// which is not a number at all -- its bytes are the ASCII "runb", the head
    /// of a clip name that an exporter wrote into a u32 field.
    /// </remarks>
    [CorpusFact]
    public void TheFalmersMalformedEntriesAreTolerated()
    {
        SpeedDataFile file = SpeedDataFile.Load(Corpus.SpeedData);
        SpeedProjectBlock falmer = Assert.IsType<SpeedProjectBlock>(file.Block("FalmerProject"));

        Assert.Equal(4, falmer.Entries.Count);
        Assert.Equal(2, falmer.Entries.Count(e => e.IsEmpty));

        Assert.Contains(falmer.Entries, e => e.Key == 0x80000000u);
        Assert.Contains(falmer.Entries, e => e.Key == 0x626E7572u);

        // The junk keys are the empty ones; the real states 1 and 2 are intact.
        Assert.All(falmer.Entries.Where(e => e.Key is 1 or 2), e => Assert.Equal(19, e.Records.Count));
    }

    /// <summary>Every populated entry carries the 19 headings, 0.00 to 0.90.</summary>
    [CorpusFact]
    public void PopulatedEntriesCarryNineteenHeadings()
    {
        SpeedDataFile file = SpeedDataFile.Load(Corpus.SpeedData);
        float[] expected = [.. SpeedRecord.StandardDirections()];

        Assert.Equal(19, expected.Length);

        foreach (SpeedEntry entry in file.Blocks.SelectMany(b => b.Entries).Where(e => !e.IsEmpty))
        {
            Assert.Equal(19, entry.Records.Count);

            // Bit-exact: the file stores an accumulation of +0.05f, which is not
            // 0.05f * i. The two diverge from i = 7.
            for (int i = 0; i < 19; i++)
                Assert.Equal(expected[i], entry.Records[i].Direction);
        }
    }

    /// <summary>
    /// Sampling reproduces the engine's lookup, boundaries included.
    /// </summary>
    [Fact]
    public void SamplingMatchesTheEngineAtBothBoundaries()
    {
        var record = new SpeedRecord
        {
            Direction = 0f,
            Points = [new SpeedPoint(10f, 100f), new SpeedPoint(20f, 200f)],
        };

        Assert.Equal(15f, record.Sample(150f));
        Assert.Equal(10f, record.Sample(100f));
        Assert.Equal(20f, record.Sample(200f));

        Assert.Equal(5f, record.Sample(50f));    // interpolate from the origin
        Assert.Equal(0f, record.Sample(0f));
        Assert.Equal(201f, record.Sample(201f)); // past the final Y, pass through
        Assert.Equal(150f, record.SampleForward(15f));
    }

    [Fact]
    public void RuntimeSearchUsesSignedInt32KeysAndStopsAtTheFirstMatchingMidpoint()
    {
        var file = new SpeedDataFile { Projects = [SpeedDataFile.ListingFor("test")] };
        var block = new SpeedProjectBlock();
        file.Blocks.Add(block);
        foreach (int key in new[] { -3, 0, 7, 7, 7, 16777216, 16777217 })
            block.Entries.Add(new()
            {
                Key = unchecked((uint)key),
                Records = [new() { Points = [new(10 + block.Entries.Count, 100)] }]
            });
        Assert.Equal(10, file.Sample("test", unchecked((uint)-3), 0, 100));
        Assert.Equal(13, file.Sample("test", 7, 0, 100));
        Assert.Equal(16, file.Sample("test", 16777217, 0, 100));
    }

    [Fact]
    public void RuntimeSearchKeepsFileOrderAndStopsAtTheMatchingMidpoint()
    {
        var record = new SpeedRecord { Points = [new(1, 5), new(2, 5), new(3, 5), new(4, 5), new(5, 6)] };
        // Midpoint 2 matches. Its segment has zero width, so the lower X wins.
        Assert.Equal(2f, record.Sample(5f));

        record.Points = [new(1, 1), new(2, 8), new(3, 4), new(4, 10), new(5, 12)];
        Assert.Equal(3.5f, record.Sample(7f));
        Assert.Equal(8f, record.SampleForward(2f));
    }

    [Fact]
    public void RuntimeUsesTheSinglePrecisionSpacingAtOneAsItsThreshold()
    {
        var record = new SpeedRecord { Points = [new(10, 1), new(20, MathF.BitIncrement(1f))] };
        Assert.Equal(10f, record.Sample(record.Points[1].Y));
        record.Points[1] = new(20, MathF.BitIncrement(record.Points[1].Y));
        Assert.Equal(20f, record.Sample(record.Points[1].Y));
    }

    [CorpusFact]
    public void AdjacentGoalWordsCanSelectDifferentBranchesOfTheShippedCurve()
    {
        var file = SpeedDataFile.Load(Corpus.SpeedData);
        float low = BitConverter.Int32BitsToSingle(1124862813);
        Assert.Equal(156.5f, file.Sample("DefaultFemale", 16, .05f, low));
        Assert.Equal(999.5f, file.Sample("DefaultFemale", 16, .05f, MathF.BitIncrement(low)));
    }

    [CorpusFact]
    public void ForwardHeadingReplaysTheObservedSkyrim17104ModifierOutput()
    {
        var file = SpeedDataFile.Load(Corpus.SpeedData);
        const float direction = 0.99648553f, goal = 47.662605f;
        Assert.Equal(76.343407f, file.Sample("DefaultFemale", 0, direction, goal));
        var points = file.Block("DefaultFemale")!.Entry(0)!.Records[0].Points;
        points[3] = points[3] with { X = 70 };
        Assert.Equal(70.80129f, file.Sample("DefaultFemale", 0, direction, goal));
    }

    /// <summary>
    /// The heading picks a record by ceiling, and the compass wraps.
    /// </summary>
    [Fact]
    public void HeadingTakesTheCeilingRecordAndWrapsPastTheLast()
    {
        var entry = new SpeedEntry
        {
            Records =
            [
                new SpeedRecord { Direction = 0.00f, Points = [new SpeedPoint(1f, 10f)] },
                new SpeedRecord { Direction = 0.05f, Points = [new SpeedPoint(2f, 10f)] },
                new SpeedRecord { Direction = 0.10f, Points = [new SpeedPoint(3f, 10f)] },
            ],
        };

        Assert.Equal(1f, entry.Sample(0.00f, 10f));   // exact
        Assert.Equal(2f, entry.Sample(0.05f, 10f));   // exact
        Assert.Equal(2f, entry.Sample(0.01f, 10f));   // ceiling, not nearest (0.00)
        Assert.Equal(3f, entry.Sample(0.07f, 10f));   // ceiling

        // Past the last heading the compass comes round to the front.
        Assert.Equal(1f, entry.Sample(0.5f, 10f));
    }

    /// <summary>
    /// An absent project, state or curve returns the request unchanged.
    /// </summary>
    /// <remarks>
    /// That is what the engine does with no database at all: the modifier is
    /// skipped and speedOut is left holding goalSpeed. A reader that returned
    /// zero instead would model a creature that cannot move.
    /// </remarks>
    [Fact]
    public void AnAbsentTablePassesTheRequestThrough()
    {
        var file = new SpeedDataFile();

        Assert.Equal(275f, file.Sample("NoSuchProject", 0, 0f, 275f));
        Assert.Equal(275f, new SpeedEntry().Sample(0f, 275f));
        Assert.Equal(275f, new SpeedRecord().Sample(275f));

        // And a request past the end of a real curve does the same thing.
        var record = new SpeedRecord { Points = [new SpeedPoint(0f, 5f), new SpeedPoint(100f, 90f)] };
        Assert.Equal(275f, record.Sample(275f));
    }

    [Fact]
    public void TheDirlistDecorationRoundTrips()
    {
        Assert.Equal("DeerProject", SpeedDataFile.StemOf(@"DeerProjectData\DeerProject.spd"));
        Assert.Equal("DeerProjectData\\DeerProject.spd", SpeedDataFile.ListingFor("DeerProject"));
        Assert.Equal("DeerProject", SpeedDataFile.StemOf(SpeedDataFile.ListingFor("DeerProject")));
    }

    [Fact]
    public void WritingRefusesAMismatchedDirlist()
    {
        var file = new SpeedDataFile { Projects = ["AData\\A.spd"] };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => file.Write());
        Assert.Contains("dirlist names the blocks", error.Message);
    }

    [Fact]
    public void TruncatedBytesAreRejected()
    {
        var file = new SpeedDataFile
        {
            Projects = [SpeedDataFile.ListingFor("A")],
            Blocks = [new SpeedProjectBlock { Entries = [new SpeedEntry { Key = 7 }] }],
        };

        byte[] whole = file.Write();
        Assert.Throws<InvalidDataException>(() => SpeedDataFile.Parse(whole.AsSpan(0, whole.Length - 2)));
    }

    /// <summary>A synthetic file survives its own round trip, corpus or not.</summary>
    [Fact]
    public void ASyntheticFileRoundTrips()
    {
        var file = new SpeedDataFile
        {
            Projects = [SpeedDataFile.ListingFor("TestProject")],
            Blocks =
            [
                new SpeedProjectBlock
                {
                    Entries =
                    [
                        new SpeedEntry
                        {
                            Key = 20,
                            Records = [.. SpeedRecord.StandardDirections().Select(d => new SpeedRecord
                            {
                                Direction = d,
                                Points = [new SpeedPoint(0f, 4.92f), new SpeedPoint(324.5f, 431.92f)],
                            })],
                        },
                        new SpeedEntry { Key = 21 },   // the malformed shape, deliberately
                    ],
                },
            ],
        };

        byte[] written = file.Write();
        SpeedDataFile reread = SpeedDataFile.Parse(written);

        Assert.Equal(written, reread.Write());
        Assert.Equal("TestProject", Assert.Single(reread.ProjectNames));
        Assert.Equal(19, reread.Block("TestProject")!.Entry(20)!.Records.Count);
        Assert.True(reread.Block("TestProject")!.Entry(21)!.IsEmpty);
    }

    /// <summary>The cache picks the file up from the meshes folder.</summary>
    [CorpusFact]
    public void TheCacheLoadsSpeedDataFromTheMeshesFolder()
    {
        SkyrimCache cache = SkyrimCache.Load(Corpus.Root!);

        Assert.NotNull(cache.SpeedData);
        Assert.Equal(49, cache.SpeedData!.Blocks.Count);
        Assert.Contains("DeerProject", cache.SpeedData.ProjectNames);
    }
}
