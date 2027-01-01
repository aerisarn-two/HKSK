using System.Numerics;

namespace HKSK.Simulation;

/// <summary>First contact with a root body. Keys identify the two original
/// leaves, even when several leaves resolve to the same body.</summary>
public readonly record struct ProxyCollectorPoint(int BodyId, Vector3 Position, Vector3 Normal, float Distance,
    uint SourceKey = uint.MaxValue, uint TargetKey = uint.MaxValue);

public enum ProxyTouchState { New, Previous, Renewed }

public readonly record struct ProxyTouch(ProxyCollectorPoint Point, ProxyTouchState State);

/// <summary>bhkCharacterPointCollector +228. Keep one per controller for
/// predictive start contacts. Surface IDs must be stable root body IDs.
/// The per-cast point array and solver manifold are separate.</summary>
public sealed class ProxyCollectorHistory
{
    private readonly List<ProxyTouch> entries = [];
    public IReadOnlyList<ProxyTouch> Entries => entries;
    public int Capacity => entries.Capacity;
    private ProxyPointCollector? starts;
    internal ProxyPointCollector Starts => starts ??= new(history: this);

    /// <summary>Resolve the target body's current filter word and world
    /// listener at finish time. Null means no listener is available.</summary>
    public Func<int, uint?>? ListenerFilter { get; init; }
    /// <summary>New is listener slot +38, Previous is +40 (exit).</summary>
    public Action<ProxyTouch>? Notify { get; init; }

    /// <summary>Observe linked point arrays immediately after the cast,
    /// before manifold matching and sweep sorting. Lists are reused.</summary>
    public Action<IReadOnlyList<ProxyCollectedPoint>, IReadOnlyList<ProxyCollectedPoint>>? InspectCast { get; init; }
    /// <summary>Start and sweep capacities and sorted swept points. The
    /// list is reused and its distances are still signed fractions.</summary>
    public Action<int, int, IReadOnlyList<ProxyCollectedPoint>>? InspectSorted { get; init; }

    internal static bool Accepts(int bodyType, uint filter) => bodyType == 1 || (filter & 0x7f) == 30;

    /// <summary>10DD570 before triangle filtering. Records the first point
    /// even if the body type and layer exclude it from the solver.</summary>
    public bool Add(ProxyCollectorPoint point, int bodyType, uint filter)
    {
        int i = entries.FindIndex(e => e.Point.BodyId == point.BodyId);
        if (i < 0) entries.Add(new(point, ProxyTouchState.New));
        else if (entries[i].State == ProxyTouchState.Previous)
            entries[i] = entries[i] with { State = ProxyTouchState.Renewed };
        return Accepts(bodyType, filter);
    }

    /// <summary>10DD8A0 runs once per integration, including integrations
    /// with no contacts. Deliver in old array order before compacting it.</summary>
    public void Finish()
    {
        starts?.Reset();
        if (ListenerFilter != null)
            foreach (var touch in entries)
                if (ListenerFilter(touch.Point.BodyId) is uint filter && (filter & 0x7f) is 14 or 16 &&
                    touch.State != ProxyTouchState.Renewed)
                    Notify?.Invoke(touch);
        entries.RemoveAll(e => e.State == ProxyTouchState.Previous);
        for (int i = 0; i < entries.Count; i++)
            entries[i] = entries[i] with { State = ProxyTouchState.Previous };
    }
}
