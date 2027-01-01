namespace HKSK.Simulation;

/// <summary>One world +208 listener, vtable slots +8 and +10.</summary>
public sealed record WorldListener<T>(Action PostSimulation, Action<T> InactiveMoved) where T : class;

/// <summary>Keep one list for the world. Register its two methods as the
/// sole callbacks in ContinuousPass.PostSimulation and RigidIslands.InactiveMoved.
/// Null slots compact after either visit. Appends wait for the next visit.</summary>
public sealed class WorldListeners<T> where T : class
{
    public List<WorldListener<T>?> Slots { get; } = [];

    public void PostSimulation() =>
        WorldDispatch.Reverse(Slots,true,0,static (listener,_) => listener.PostSimulation());

    public void InactiveMoved(T body) =>
        WorldDispatch.Reverse(Slots,false,body,static (listener,b) => listener.InactiveMoved(b));
}

internal static class WorldDispatch
{
    internal static void Reverse<T,TArg>(List<T?> slots, bool marker, TArg arg, Action<T,TArg> call) where T : class
    {
        int size = slots.Count;
        for (int i = size-1; i >= 0; i--)
        {
            // Only B6B501 corrects the cursor on shrink. Removing the
            // current slot can skip its predecessor. B6C590 uses the
            // original cursor; use null to remove an inactive observer.
            if (marker && slots.Count < size)
            {
                i -= size-slots.Count;
                size = slots.Count;
                if (i < 0) break;
            }
            if (slots[i] is { } listener) call(listener,arg);
        }
        slots.RemoveAll(static listener => listener == null);
    }
}
