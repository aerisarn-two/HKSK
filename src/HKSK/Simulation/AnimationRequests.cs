namespace HKSK.Simulation;

public readonly record struct AnimationRequest(AnimationKey Key, int Users);
public readonly record struct AnimationTransfer(AnimationEntry Entry, ushort Users);

/// <summary>One serial provider shared by characters. The caller supplies
/// admitted asynchronous loads (BC5230 result 6) and handle completion.
/// The waiting heap, active transfer and completed table are independent.</summary>
public sealed class AnimationRequests(Func<AnimationKey, ResidentAnimation?> start, Func<ResidentAnimation, bool> finished)
{
    private readonly List<AnimationRequest> waiting = [];
    private readonly List<AnimationTransfer> ready = [];
    public IReadOnlyList<AnimationRequest> Waiting => waiting;
    public IReadOnlyList<AnimationTransfer> Ready => ready;
    public AnimationTransfer? Active { get; private set; }

    internal ResidentAnimation? Find(AnimationKey key)
    {
        foreach (var transfer in ready)
            if (transfer.Entry.Key == key) return transfer.Entry.Resource;
        return null;
    }

    // BE8F30 and BE93F0: an occupied transfer accepts additional users
    // of its own key immediately. Other keys share a max-heap by demand.
    internal AnimationUse Enqueue(AnimationKey key)
    {
        if (Active is not { } current)
        {
            if (start(key) is not { } resource) return AnimationUse.Unavailable;
            Active = new(new(key, resource), 1);
        }
        else if (current.Entry.Key == key)
            Active = current with { Users = unchecked((ushort)(current.Users + 1)) };
        else
        {
            int i = waiting.FindIndex(t => t.Key == key);
            if (i < 0)
            {
                waiting.Add(new(key, 1));
                Rise(waiting.Count - 1);
            }
            else Change(i, 1);
        }
        return AnimationUse.Pending;
    }

    // BE94D0 transfers the current handle before launching the next
    // queued job. A refused start leaves the slot free for another key.
    internal void Pump()
    {
        if (Active is { } current)
        {
            if (!finished(current.Entry.Resource)) return;
            ready.Add(current);
            Active = null;
        }
        while (waiting.Count > 0)
        {
            var next = waiting[0];
            Remove(0);
            if (start(next.Key) is not { } resource) continue;
            Active = new(new(next.Key, resource), unchecked((ushort)next.Users));
            break;
        }
    }

    // BE90E0 cancels in active, queued, completed order.
    internal void Cancel(AnimationKey key)
    {
        if (Active is { } current && current.Entry.Key == key)
        {
            ushort users = unchecked((ushort)(current.Users - 1));
            Active = users == 0 ? null : current with { Users = users };
            return;
        }
        int i = waiting.FindIndex(t => t.Key == key);
        if (i < 0) Consume(key);
        else
        {
            bool last = waiting[i].Users == 1;
            Change(i, -1);
            if (last) Remove(waiting.FindIndex(t => t.Key == key));
        }
    }

    internal void Consume(AnimationKey key)
    {
        int i = ready.FindIndex(t => t.Entry.Key == key);
        if (i < 0) return;
        ushort users = unchecked((ushort)(ready[i].Users - 1));
        if (users != 0) ready[i] = ready[i] with { Users = users };
        else
        {
            ready[i] = ready[^1];
            ready.RemoveAt(ready.Count - 1);
        }
    }

    private void Change(int i, int delta)
    {
        waiting[i] = waiting[i] with { Users = waiting[i].Users + delta };
        if (Rise(i) == i) Sink(i);
    }

    private void Remove(int i)
    {
        waiting[i] = waiting[^1];
        waiting.RemoveAt(waiting.Count - 1);
        if (i < waiting.Count) Sink(i);
    }

    private int Rise(int i)
    {
        while (i > 0)
        {
            int parent = (i - 1) / 2;
            if (waiting[parent].Users >= waiting[i].Users) break;
            (waiting[parent], waiting[i]) = (waiting[i], waiting[parent]);
            i = parent;
        }
        return i;
    }

    // BEB640 picks the left child on ties and sinks through equal keys.
    private void Sink(int i)
    {
        while (i < waiting.Count / 2)
        {
            int child = 2*i + 1;
            if (child+1 < waiting.Count && waiting[child].Users < waiting[child+1].Users) child++;
            if (waiting[child].Users < waiting[i].Users) break;
            (waiting[i], waiting[child]) = (waiting[child], waiting[i]);
            i = child;
        }
    }
}
