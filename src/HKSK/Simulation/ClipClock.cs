using HKFBX.Model;

namespace HKSK.Simulation;

public readonly record struct PoseEcho(float Offset, float Weight, float Slope);
public readonly record struct ControlSample(string Clip, float Local, float Elapsed, PoseEcho[] Echoes)
{
    public bool Finished { get; init; }
    public bool Returning { get; init; }
    public bool WrapParity { get; init; }
}

/// <summary>Signed single, loop and ping-pong playback. AE 59253 with default animation control.</summary>
public sealed class ClipClock : IMovementNode
{
    private readonly MotionClip clip;
    IEnumerable<MovementEdge> IMovementNode.Movement(MovementVisit visit, MovementPath path)
    {
        visit.Add(clip, Local, path);
        return [];
    }

    private readonly List<PoseEcho> echoes = new(2);
    public IReadOnlyList<PoseEcho> Echoes => echoes;
    public float Local { get; private set; }
    public float Elapsed { get; private set; }
    public long Cycles { get; private set; }
    public bool Finished { get; private set; }
    /// <summary>Mode 3 inversion bit, relative to the signed playback speed.</summary>
    public bool Returning => clip.PingPong != PingPongMode.Off && WrapParity;
    /// <summary>Native +106. Odd wraps toggle this even when playback does not reverse.</summary>
    public bool WrapParity { get; private set; }
    public BoneTransform Extracted { get; private set; } = BoneTransform.Identity;

    /// <summary>Supply the current bound playback speed, before update clamping.</summary>
    public ClipHorizon Horizon(float? speed = null) => new(Local, speed ?? (float)clip.Rate,
        clip.PlayDuration, clip.EnforcedDuration, clip.Loop, Returning, clip.Triggers);

    public ClipClock(MotionClip clip, double? start = null)
    {
        this.clip = clip;
        double time = start ?? FreshStart(clip, (float)clip.Start);
        float earliest = Math.Max(0, clip.CropStart + Math.Min(clip.ControlStart((float)clip.Start), 0));
        if (!(time >= earliest && time <= Math.Max(clip.CropStart + clip.PlayDuration, clip.AssetDuration - clip.CropEnd)))
            throw new ArgumentOutOfRangeException(nameof(start));
        Local = (float)time;
    }

    // AEB4D5 adds the head before AEB508 subtracts it. AEB524 folds
    // the exact endpoint only for fresh activation.
    internal static float FreshStart(MotionClip clip, float start, float? rate = null)
    {
        float local = (clip.ControlStart(start) + clip.CropStart) - clip.CropStart;
        if ((rate ?? (float)clip.Rate) < 0)
        {
            if (local == 0) local = clip.PlayDuration;
        }
        else if (local == clip.PlayDuration) local = 0;
        return local + clip.CropStart;
    }

    // AE 59490 -> ACE230 -> AE9230. One generator, one event clock.
    // Echoes are offsets sampled by 59278, not extra playing entries.
    public void Reenter(Reentry mode, float seconds) => Reenter(mode, seconds, (float)clip.Start);

    internal void Reenter(Reentry mode, float seconds, float start, float? rate = null)
    {
        if (!Enum.IsDefined(mode) || !(seconds >= 0 && float.IsFinite(seconds)))
            throw new ArgumentOutOfRangeException();
        if (mode == Reentry.Continue || (mode == Reentry.Default && clip.Loop)) return;
        // AE9298 uses the full asset when the offset is negative, but
        // AE94B1 shifts existing loop echoes by the trimmed duration.
        float offset = Local - (clip.ControlStart(start) + clip.CropStart);
        if (offset < 0) offset += clip.AssetDuration;
        Local = FreshStart(clip, start, rate);
        beforeSeek = null;
        Elapsed = 0;
        Cycles = 0;
        Finished = false;
        WrapParity = false;
        Extracted = BoneTransform.Identity;
        if (mode == Reentry.Reset || seconds == 0)
        {
            echoes.Clear();
            return;
        }
        float sum = 0;
        int weakest = 0;
        for (int i = 0; i < echoes.Count; i++)
        {
            var e = echoes[i];
            float shift = e.Offset + offset;
            if (clip.Loop && shift > clip.PlayDuration) shift -= clip.PlayDuration;
            echoes[i] = e with { Offset = shift };
            sum += e.Weight;
            if (e.Weight < echoes[weakest].Weight) weakest = i;
        }
        PoseEcho next = new(offset, 1 - sum, -1 / seconds);
        if (echoes.Count < 2) echoes.Add(next);
        else if (echoes[weakest].Weight < next.Weight) echoes[weakest] = next;
    }

    internal void Sample(BoneTransform[] pose, float weight)
    {
        if (echoes.Count == 0)
        {
            clip.Sample(Local, pose, weight, resolved: true);
            return;
        }
        var sums = new GeneratorBlend.Sum[pose.Length];
        var sample = new BoneTransform[pose.Length];
        float total = 0;
        for (int i = 0; i <= echoes.Count; i++)
        {
            bool current = i == echoes.Count;
            float w = current ? 1 - total : echoes[i].Weight;
            // AEADF4 asks the same control to predict with unit speed.
            float time = Predict(current ? 0 : echoes[i].Offset, out int wraps);
            if (!clip.Loop && clip.PingPong == PingPongMode.Off && wraps != 0) time = clip.AssetDuration;
            clip.Sample(time, sample, 1, resolved: true);
            for (int j = 0; j < pose.Length; j++)
                if (clip.Valid == null || clip.Valid[j]) sums[j].Add(sample[j], w);
            total += w;
        }
        for (int j = 0; j < pose.Length; j++)
        {
            if (clip.Valid != null && !clip.Valid[j]) continue;
            var value = sums[j].Finish(BoneTransform.Identity, 0);
            pose[j] = weight == 1 ? value : MotionClip.Blend(pose[j], value, weight);
        }
    }

    // AE91FA seeks +F0, leaving the completion latch (+104), elapsed
    // clock (+F4) and previous controlled fraction (+F8) intact.
    private float? beforeSeek;
    internal void Seek(float seconds, float? rate = null, float? start = null)
    {
        beforeSeek ??= Local;
        (Local, WrapParity) = GraphClock.SeekSeconds(clip, seconds, rate, start);
    }

    // AEB484 uses the fraction directly, even at 1. AE82FD clamps it
    // on update only. Don't extrapolate a pose for invalid activation data.
    internal static float ControlledStart(MotionClip clip, float fraction)
    {
        if (clip.Loop || clip.PingPong != PingPongMode.Off || !(fraction >= 0 && fraction <= 1))
            throw new NotSupportedException($"Expected a non-cyclic clip and an initial fraction in [0,1] on {clip.Name}.");
        return clip.CropStart + clip.PlayDuration * fraction;
    }

    /// <summary>Mode 2: sample an externally supplied fraction without advancing the acyclic clock.</summary>
    public void SetFraction(float fraction, List<Crossing> events, float scale = 1)
    {
        if (!float.IsFinite(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
        float end = ControlledStart(clip, Math.Clamp(fraction, 0, 1));
        // AEA1FE reconstructs the start from +F8, not the sought pose.
        float from = beforeSeek ?? Local;
        beforeSeek = null;
        Regular(from, end, false, events);
        Extracted = Extract(from, end, 0, scale);
        Local = end;
        Finished = false;
    }

    // BF61F0 subtracts the two trims separately. BF6257 caps a prediction
    // spanning two periods at one wrap and the far endpoint (maxCycles=2).
    private float Predict(float delta, out int wraps)
    {
        float period = (clip.AssetDuration - clip.CropEnd) - clip.CropStart;
        float relative = (Local - clip.CropStart) + delta;
        if (relative < 0)
        {
            // BF629B truncates then decrements even at a negative integer.
            // BF62BD returns positive maxCycles on the third underflow.
            float quotient = relative / period;
            wraps = quotient <= -2 ? 2 : (int)quotient - 1;
            return (wraps == 2 ? 0 : relative - wraps * period) + clip.CropStart;
        }
        wraps = relative > period ? 1 : 0;
        if (wraps != 0) relative = relative / period >= 2 ? period : relative - period;
        return relative + clip.CropStart;
    }

    // AE9F35 sorts the endpoints, not the triggers. AE9F6E subtracts the
    // head and AEA067 rounds the clamped cue through asset time.
    private void Regular(float from, float to, bool inclusive, List<Crossing> events)
    {
        float lo = Math.Min(from, to) - clip.CropStart, hi = Math.Max(from, to) - clip.CropStart;
        if (clip.EnforcedDuration > 0)
        {
            float scale = clip.EnforcedDuration / clip.PlayDuration;
            lo *= scale;
            hi *= scale;
        }
        foreach (var cue in clip.Cues)
        {
            if (cue.Once) continue;
            float t = (clip.CropStart + Math.Min((float)cue.Time, clip.CueDuration)) - clip.CropStart;
            if (lo <= t && (t < hi || (inclusive && t == hi)))
                events.Add(cue.Crossing(clip.Name));
        }
    }

    // AE82BD writes back the signed minimum. Exactly zero takes the
    // nonpositive branch, after fresh activation has used the stored rate.
    internal static float UpdateRate(float rate) => MathF.Abs(rate) >= .001f ? rate : rate > 0 ? .001f : -.001f;

    public void Advance(float dt, float rate, List<Crossing> events, float scale = 1)
    {
        // A positive graph step can map to exactly zero between repeated
        // markers. AE8210 still runs the prediction and completion pass.
        if (!(dt >= 0 && float.IsFinite(dt) && float.IsFinite(rate)))
            throw new ArgumentOutOfRangeException();
        bool ping = clip.PingPong != PingPongMode.Off;
        beforeSeek = null;
        rate = UpdateRate(rate);
        if (Returning) rate = -rate;
        float delta = dt * clip.ControlRate(rate);
        float elapsed = Elapsed + delta;
        if (!float.IsFinite(elapsed + Local + delta)) throw new ArgumentOutOfRangeException(nameof(dt));
        // AEB5FB/AEB610: a completed control resumes when its direction
        // points into the interval from the head, or backward from above it.
        if (Finished && (Local <= clip.CropStart) == (rate > 0)) Finished = false;
        var (end, wraps, done) = Interval(delta);
        if (clip.Cues.Count > 0)
        {
            // AE9C37 and AE9CE0 split at PlayDuration and zero, not at
            // the two absolute trim endpoints. Each segment sorts independently.
            if (!Finished)
            {
                bool forward = rate > 0;
                float from = Local;
                // AE9C42 temporarily flips direction for each visited boundary.
                // The signed count only requests extra segments above +1.
                int boundaries = wraps == 0 ? 0 : Math.Max(1, wraps);
                for (int i = 0; i < boundaries; i++)
                {
                    Regular(from, forward ? clip.PlayDuration : 0, true, events);
                    if (ping) forward = !forward;
                    from = forward ? 0 : clip.PlayDuration;
                }
                Regular(from, end, done, events);
            }
            // 59271 runs after regular triggers on a separate elapsed clock.
            foreach (var cue in clip.Cues)
                if (cue.Once && Elapsed <= (float)cue.Time && (float)cue.Time < elapsed)
                    events.Add(cue.Crossing(clip.Name));
        }
        Extracted = Motion(dt, rate, end, wraps, scale);
        // AE835A and AE83D3 skip the local store and regular trigger
        // pass after completion, even if a matcher has sought backwards.
        if (!Finished) Local = end;
        Elapsed = elapsed;
        // AE8420–AE843B tests the wrap count, excluding controlled playback.
        WrapParity ^= (wraps & 1) != 0;
        if (!ping) Cycles += wraps;
        Finished |= done;
        for (int i = echoes.Count - 1; i >= 0; i--)
        {
            var e = echoes[i];
            float w = e.Weight + dt * e.Slope;
            if (w <= 0) echoes.RemoveAt(i);
            else echoes[i] = e with { Weight = w };
        }
    }

    // AE8837 predicts only the extracted delta. The pose still uses +F0;
    // neither the completion latch nor the trigger cursor is advanced.
    internal BoneTransform PredictMotion(float offset, float rate, float scale)
    {
        if (offset <= 0) return Extracted;
        if (Returning) rate = -rate;
        var (end, wraps, _) = Interval(offset * clip.ControlRate(rate));
        return Motion(offset, rate, end, wraps, scale);
    }

    private (float End, int Wraps, bool Done) Interval(float delta)
    {
        if (Finished) return (Local, 0, true);
        float end = Predict(delta, out int wraps);
        // AEA30D reflects the already predicted endpoint about the trim.
        if (clip.PingPong != PingPongMode.Off && (wraps & 1) != 0)
            end = (clip.PlayDuration - end) + 2 * clip.CropStart;
        // AEA2CC compares absolute seconds to AE9710's independently rounded duration.
        if (!clip.Loop && clip.PingPong == PingPongMode.Off)
        {
            float limit = clip.CropStart + clip.PlayDuration;
            if (Local + delta >= limit) return (limit, 0, true);
            if (Local + delta <= clip.CropStart) return (clip.CropStart, 0, true);
        }
        return (end, wraps, false);
    }

    private BoneTransform Motion(float dt, float rate, float end, int wraps, float scale)
    {
        // AEA4D3 passes no cycles to the reference frame for mode 3.
        if (!Finished) return Extract(Local, end, clip.PingPong == PingPongMode.Off ? wraps : 0, scale);
        // AEA340: once already finished, flag 1 repeats the final dt
        // of embedded motion. This window does not use playback speed.
        if (clip.Extraction != ExtractionMode.ContinueAtEnd) return BoneTransform.Identity;
        float limit = clip.CropStart + clip.PlayDuration;
        return rate > 0 ? Extract(Math.Max(0, limit - dt), limit, 0, scale)
            : Extract(Math.Min(limit, dt), 0, 0, scale);
    }

    // AEA490 skips even the completed-control path for flag 32.
    private BoneTransform Extract(float from, float to, int wraps, float scale) =>
        clip.Extraction == ExtractionMode.Ignore || clip.Reference == null ? BoneTransform.Identity :
            clip.OrientMotion(clip.Reference.Delta(from, to, wraps, scale, clip.CropStart, clip.CropEnd));
}
