using HKFBX.Model;

namespace HKSK.Simulation;

public readonly record struct PoseEcho(float Offset, float Weight, float Slope);
public readonly record struct ControlSample(string Clip, float Local, float Elapsed, PoseEcho[] Echoes);

/// <summary>Ordinary single/loop playback, positive rates. AE 59253 with default animation control.</summary>
public sealed class ClipClock
{
    private readonly MotionClip clip;
    private readonly List<PoseEcho> echoes = new(2);
    public IReadOnlyList<PoseEcho> Echoes => echoes;
    public float Local { get; private set; }
    public float Elapsed { get; private set; }
    public long Cycles { get; private set; }
    public bool Finished { get; private set; }
    public BoneTransform Extracted { get; private set; } = BoneTransform.Identity;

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
    internal static float FreshStart(MotionClip clip, float start)
    {
        float local = (clip.ControlStart(start) + clip.CropStart) - clip.CropStart;
        return (local == clip.PlayDuration ? 0 : local) + clip.CropStart;
    }

    // AE 59490 -> ACE230 -> AE9230. One generator, one event clock.
    // Echoes are offsets sampled by 59278, not extra playing entries.
    public void Reenter(Reentry mode, float seconds) => Reenter(mode, seconds, (float)clip.Start);

    internal void Reenter(Reentry mode, float seconds, float start)
    {
        if (!Enum.IsDefined(mode) || !(seconds >= 0 && float.IsFinite(seconds)))
            throw new ArgumentOutOfRangeException();
        if (mode == Reentry.Continue || (mode == Reentry.Default && clip.Loop)) return;
        // AE9298 uses the full asset when the offset is negative, but
        // AE94B1 shifts existing loop echoes by the trimmed duration.
        float offset = Local - (clip.ControlStart(start) + clip.CropStart);
        if (offset < 0) offset += clip.AssetDuration;
        Local = FreshStart(clip, start);
        Elapsed = 0;
        Cycles = 0;
        Finished = false;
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
            if (!clip.Loop && wraps != 0) time = clip.AssetDuration;
            clip.Sample(time, sample, 1, resolved: true);
            for (int j = 0; j < pose.Length; j++) sums[j].Add(sample[j], w);
            total += w;
        }
        for (int j = 0; j < pose.Length; j++)
        {
            var value = sums[j].Finish(BoneTransform.Identity, 0);
            pose[j] = weight == 1 ? value : MotionClip.Blend(pose[j], value, weight);
        }
    }

    // AE91FA seeks local time; AE920C sets +105, leaving both the
    // completion latch (+104) and acyclic clock (+F4) intact.
    internal void SeekMatchStart() => Local = GraphClock.SeekSeconds(clip, 0);

    // AEB484 uses the fraction directly, even at 1. AE82FD clamps it
    // on update only. Don't extrapolate a pose for invalid activation data.
    internal static float ControlledStart(MotionClip clip, float fraction)
    {
        if (clip.Loop || !(fraction >= 0 && fraction <= 1))
            throw new NotSupportedException($"Expected a non-cyclic clip and an initial fraction in [0,1] on {clip.Name}.");
        return clip.CropStart + clip.PlayDuration * fraction;
    }

    /// <summary>Mode 2: sample an externally supplied fraction without advancing the acyclic clock.</summary>
    public void SetFraction(float fraction, List<Crossing> events, float scale = 1)
    {
        if (!float.IsFinite(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
        float end = ControlledStart(clip, Math.Clamp(fraction, 0, 1));
        Regular(Local, end, false, events);
        Extracted = Extract(Local, end, 0, scale);
        Local = end;
        Finished = false;
    }

    // BF61F0 subtracts the two trims separately. BF6257 caps a prediction
    // spanning two periods at one wrap and the far endpoint (maxCycles=2).
    private float Predict(float delta, out int wraps)
    {
        float period = (clip.AssetDuration - clip.CropEnd) - clip.CropStart;
        float relative = (Local - clip.CropStart) + delta;
        if (relative < 0) throw new NotSupportedException("A control prediction before the trimmed head requires reverse wrapping.");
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
                events.Add(new(clip.Name, cue.Name, cue.Time));
        }
    }

    public void Advance(float dt, float rate, List<Crossing> events, float scale = 1)
    {
        if (!(dt > 0 && rate > 0 && float.IsFinite(dt) && float.IsFinite(rate)))
            throw new ArgumentOutOfRangeException();
        float delta = dt * clip.ControlRate(Math.Max(.001f, rate));
        float end = Predict(delta, out int wraps);
        float elapsed = Elapsed + delta;
        if (!float.IsFinite(elapsed + Local + delta)) throw new ArgumentOutOfRangeException(nameof(dt));
        // AE8325 -> AEB5FB: a positive-rate control sought to the head
        // can play again. An interior seek keeps the completion latch.
        if (Finished && Local <= clip.CropStart) Finished = false;
        // AEA2CC compares absolute seconds to AE9710's independently rounded duration.
        float limit = clip.CropStart + clip.PlayDuration;
        bool done = !clip.Loop && (Local + delta >= limit || Local + delta <= clip.CropStart);
        if (done || Finished)
        {
            end = Local + delta >= limit ? limit : clip.CropStart;
            wraps = 0;
        }
        if (clip.Cues.Count > 0)
        {
            // AE9C37 and AE9CE0 split at PlayDuration and zero, not at
            // the two absolute trim endpoints. Each segment sorts independently.
            if (!Finished)
            {
                if (wraps != 0) Regular(Local, clip.PlayDuration, true, events);
                Regular(wraps == 0 ? Local : 0, end, done, events);
            }
            // 59271 runs after regular triggers on a separate elapsed clock.
            foreach (var cue in clip.Cues)
                if (cue.Once && Elapsed <= (float)cue.Time && (float)cue.Time < elapsed)
                    events.Add(new(clip.Name, cue.Name, cue.Time));
        }
        // AEA340: once already finished, flag 1 repeats the final dt
        // of embedded motion. This window does not use playback speed.
        if (!Finished) Extracted = Extract(Local, end, wraps, scale);
        else if (clip.Extraction == ExtractionMode.ContinueAtEnd)
        {
            Extracted = Extract(Math.Max(0, limit - dt), limit, 0, scale);
        }
        else Extracted = BoneTransform.Identity;
        // AE835A and AE83D3 skip the local store and regular trigger
        // pass after completion, even if a matcher has sought backwards.
        if (!Finished) Local = end;
        Elapsed = elapsed;
        Cycles += wraps;
        Finished |= done;
        for (int i = echoes.Count - 1; i >= 0; i--)
        {
            var e = echoes[i];
            float w = e.Weight + dt * e.Slope;
            if (w <= 0) echoes.RemoveAt(i);
            else echoes[i] = e with { Weight = w };
        }
    }

    // AEA490 skips even the completed-control path for flag 32.
    private BoneTransform Extract(float from, float to, int wraps, float scale) =>
        clip.Extraction == ExtractionMode.Ignore || clip.Reference == null ? BoneTransform.Identity :
            clip.Reference.Delta(from, to, wraps, scale, clip.CropStart, clip.CropEnd);
}
