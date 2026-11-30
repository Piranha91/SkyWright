// Self-contained header: these files are LINKED into probes whose projects do not all
// enable ImplicitUsings or nullable, so the file carries its own context instead of
// inheriting one from whichever project happens to compile it.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SkyWright.RunLog;

/// <summary>
/// Duration prediction from recorded evidence. Deterministic arithmetic only — <b>estimating a run
/// must never require a model call</b>.
///
/// The whole design is the sample-count ladder in contract §9, and the reason for it is that the
/// dishonest failure mode here is not a wrong number, it is a confident one. Two runs cannot
/// justify a calibrated interval, so at two runs this says "provisional, from 2 comparable runs"
/// and shows the spread; at one run it shows the run and refuses to call it a prediction; at zero
/// it says it is still learning and gives no number at all.
///
///   samples  basis        what the caller is told
///   0        learning     "learning timing; no reliable estimate yet" — no number
///   1        reference    the one prior run, its size and duration, comparability called weak
///   2-4      provisional  a number and a range from the observed spread, sample count stated
///   >=5      median|fitted whichever wins on held-out error; the simpler one wins ties
///
/// Two coefficients (setup + rate) are the most a fit may ever have here. More coefficients on this
/// much data is curve-fitting noise, and the median baseline exists precisely so a fit has to earn
/// its place on runs it has not seen.
/// </summary>
public static class Estimator
{
    /// <summary>A feature outside the observed range by more than this fraction is flagged as an
    /// extrapolation.</summary>
    public const double ExtrapolateFlagAt = 0.25;
    /// <summary>Beyond this multiple of the observed range the estimator DECLINES rather than
    /// guessing. An honest "I cannot say" beats a number nobody should act on.</summary>
    public const double ExtrapolateDeclineAt = 3.0;

    /// <summary>Comparable completed runs for a record, oldest first. Comparable means: same
    /// <see cref="RunRecord.CompatKey"/>, completed, an outcome that actually did work, not an
    /// aggregate, and — critically — <b>started before</b> the run being predicted, so a prediction
    /// can never be scored against evidence that did not exist when it was made.</summary>
    public static List<RunRecord> Comparable(IEnumerable<RunRecord> history, RunRecord target)
    {
        var rows = history
            .Where(r => r.CompatKey == target.CompatKey)
            .Where(r => r.Status == RunStatus.Completed)
            .Where(r => r.Outcome is RunOutcome.Ok or RunOutcome.Partial)
            .Where(r => !RunStore.IsAggregate(r))
            .Where(r => r.RunId != target.RunId && r.StartedUtc < target.StartedUtc)
            .Where(r => double.IsFinite(r.ActiveSeconds) && r.ActiveSeconds >= 0)
            .ToList();
        rows.Sort((a, b) => a.StartedUtc.CompareTo(b.StartedUtc));
        return rows;
    }

    /// <summary>The preflight prediction for <paramref name="target"/>, read from the shared store.</summary>
    public static RunEstimate Predict(RunRecord target, DateTimeOffset now)
    {
        var history = RunStore.ReadHistory(target.CompatKey, out _, out var failure);   // only this key's lines are parsed
        if (failure is not null)
            return RunEstimate.None("learning", $"timing history could not be read ({failure}); no estimate", now);
        return Predict(history, target, now);
    }

    /// <summary>The preflight prediction against an explicit corpus. Uses ONLY features whose
    /// provenance is <see cref="FeatureAt.Preflight"/> — a feature discovered mid-run cannot be an
    /// input to a number the caller is given before the run starts.</summary>
    public static RunEstimate Predict(IEnumerable<RunRecord> history, RunRecord target, DateTimeOffset now)
    {
        var rows = Comparable(history, target);
        var features = target.Features
            .Where(kv => kv.Value.At == FeatureAt.Preflight && double.IsFinite(kv.Value.Value) && kv.Value.Value >= 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Value);
        return Build(rows, features, target, now, "preflight");
    }

    /// <summary>The prediction a run may make once discovery has run — the same model, now allowed
    /// to use features whose provenance is <see cref="FeatureAt.Discovered"/> as well.</summary>
    public static RunEstimate PredictWithDiscovered(IEnumerable<RunRecord> history, RunRecord target, DateTimeOffset now)
    {
        var rows = Comparable(history, target);
        var features = target.Features
            .Where(kv => kv.Value.At != FeatureAt.Final && double.IsFinite(kv.Value.Value) && kv.Value.Value >= 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Value);
        return Build(rows, features, target, now, "discovered");
    }

    static RunEstimate Build(List<RunRecord> rows, Dictionary<string, double> features,
                             RunRecord target, DateTimeOffset now, string phase)
    {
        // Reject a hostile or broken input BY NAME rather than propagating a NaN into a number the
        // caller would read as real.
        foreach (var kv in target.Features)
            if (!double.IsFinite(kv.Value.Value) || kv.Value.Value < 0)
                return RunEstimate.None("declined",
                    $"feature '{kv.Key}' is {kv.Value.Value} — an estimate needs a finite, non-negative size", now);

        if (rows.Count == 0)
            return RunEstimate.None("learning", "learning timing; no comparable run recorded yet for this operation and configuration", now);

        if (rows.Count == 1)
        {
            var only = rows[0];
            var est = new RunEstimate
            {
                Seconds = only.ActiveSeconds,
                LowSeconds = only.ActiveSeconds * 0.5,
                HighSeconds = only.ActiveSeconds * 2.0,
                Basis = "reference", Samples = 1, MadeUtc = now,
            };
            est.Limitations.Add($"one prior run only ({DescribeSize(only)}, {only.ActiveSeconds:N1}s) — shown as a reference, not a validated prediction");
            AddCacheCaveat(est, rows, target);
            return est;
        }

        var primary = ChoosePrimaryFeature(rows, features);
        var durations = rows.Select(r => r.ActiveSeconds).OrderBy(x => x).ToList();
        var median = RunStore.Percentile(durations, 0.5);

        RunEstimate result;
        if (primary is null)
        {
            result = new RunEstimate
            {
                Seconds = median,
                LowSeconds = durations[0],
                HighSeconds = durations[^1],
                Basis = rows.Count >= 5 ? "median" : "provisional",
                Samples = rows.Count, MadeUtc = now,
            };
            result.Limitations.Add("no workload feature is shared by enough comparable runs to scale by size; this is the median of their durations");
        }
        else
        {
            var xs = rows.Select(r => FeatureValue(r, primary)!.Value).ToList();
            var ys = rows.Select(r => r.ActiveSeconds).ToList();
            var x = features[primary];

            var minX = xs.Min(); var maxX = xs.Max();
            var span = Math.Max(maxX - minX, 1e-9);
            var outside = x < minX ? (minX - x) / span : x > maxX ? (x - maxX) / span : 0.0;
            if (outside > ExtrapolateDeclineAt)
                return RunEstimate.None("declined",
                    $"{primary} = {x:N0} is more than {ExtrapolateDeclineAt:N0}x outside the observed range "
                    + $"({minX:N0}-{maxX:N0}) of {rows.Count} comparable runs; declining rather than extrapolating", now);

            var fitOk = TryFit(xs, ys, out var a, out var b);
            var useFit = rows.Count >= 3 && fitOk && FitBeatsMedian(xs, ys);
            var predicted = useFit ? a + b * x : ScaleMedian(xs, ys, median, x);

            var residuals = new List<double>();
            for (var i = 0; i < xs.Count; i++)
            {
                var yhat = useFit ? a + b * xs[i] : ScaleMedian(xs, ys, median, xs[i]);
                residuals.Add(ys[i] - yhat);
            }
            residuals.Sort();
            var lo = rows.Count >= 5 ? RunStore.Percentile(residuals, 0.10) : residuals[0];
            var hi = rows.Count >= 5 ? RunStore.Percentile(residuals, 0.90) : residuals[^1];

            result = new RunEstimate
            {
                Seconds = Math.Max(0, predicted),
                LowSeconds = Math.Max(0, predicted + lo),
                HighSeconds = Math.Max(0, predicted + hi),
                Basis = rows.Count >= 5 ? (useFit ? "fitted" : "median") : "provisional",
                Samples = rows.Count, MadeUtc = now,
                Extrapolated = outside > ExtrapolateFlagAt,
            };
            result.Limitations.Add($"basis: {(useFit ? "setup cost plus a measured rate over" : "the median duration scaled by")} "
                                 + $"{primary} across {rows.Count} comparable completed run(s) "
                                 + $"({primary} {minX:N0}-{maxX:N0}; this run {x:N0})");
            if (result.Extrapolated)
                result.Limitations.Add($"{primary} = {x:N0} is outside the observed range — this is an extrapolation");
        }

        if (rows.Count is >= 2 and <= 4)
            result.Limitations.Add($"provisional: {rows.Count} comparable runs. A range from this few samples is an observed spread, not a calibrated confidence interval.");
        AddCacheCaveat(result, rows, target);
        if (phase == "discovered") result.Limitations.Add("refined after a discovery stage; the preflight estimate is kept for audit");
        return result;
    }

    /// <summary>An unknown cache state is stated, and it WIDENS the range instead of hiding: cold
    /// and warm runs of the same job can differ enough that a single number would be misleading.</summary>
    static void AddCacheCaveat(RunEstimate est, List<RunRecord> rows, RunRecord target)
    {
        var targetCold = Cold(target);
        var cold = rows.Where(r => Cold(r) == true).Select(r => r.ActiveSeconds).ToList();
        var warm = rows.Where(r => Cold(r) == false).Select(r => r.ActiveSeconds).ToList();
        if (cold.Count > 0 && warm.Count > 0)
        {
            var ratio = Median(cold) / Math.Max(Median(warm), 1e-9);
            if (ratio > 2.0 || ratio < 0.5)
            {
                if (targetCold is null)
                {
                    est.Limitations.Add($"cache state unknown for this run, and cold runs here take about {ratio:N1}x warm ones — the range is widened to cover both");
                    if (est.HasNumber)
                    {
                        est.LowSeconds = Math.Min(est.LowSeconds ?? double.MaxValue, Math.Min(Median(cold), Median(warm)));
                        est.HighSeconds = Math.Max(est.HighSeconds ?? 0, Math.Max(Median(cold), Median(warm)));
                    }
                }
                else est.Limitations.Add($"cold and warm runs differ by about {ratio:N1}x here; this run is {(targetCold.Value ? "cold" : "warm")}");
            }
        }
        else if (targetCold is null && rows.Count > 0)
            est.Limitations.Add("cache state unknown and not recorded on the comparable runs either");
    }

    static bool? Cold(RunRecord r) =>
        r.Resources.TryGetValue("coldCache", out var v) && v is not null
            ? v is bool b ? b : bool.TryParse(v.ToString(), out var pb) ? pb : null
            : null;

    static double Median(List<double> xs)
    {
        var s = xs.OrderBy(x => x).ToList();
        return RunStore.Percentile(s, 0.5);
    }

    static double? FeatureValue(RunRecord r, string name) =>
        r.Features.TryGetValue(name, out var f) && double.IsFinite(f.Value) ? f.Value : null;

    /// <summary>The feature to scale by: shared by every comparable run, present on this one, and
    /// actually VARYING. A constant feature explains nothing and would make a fit's slope noise.</summary>
    static string? ChoosePrimaryFeature(List<RunRecord> rows, Dictionary<string, double> features)
    {
        string? best = null;
        var bestSpread = 0.0;
        foreach (var name in features.Keys)
        {
            var xs = rows.Select(r => FeatureValue(r, name)).ToList();
            if (xs.Any(v => v is null)) continue;
            var vals = xs.Select(v => v!.Value).ToList();
            var mean = vals.Average();
            if (mean <= 0) continue;
            var spread = (vals.Max() - vals.Min()) / mean;
            if (spread < 0.02) continue;                     // effectively constant across the corpus
            if (spread > bestSpread) { bestSpread = spread; best = name; }
        }
        return best;
    }

    static double ScaleMedian(List<double> xs, List<double> ys, double medianY, double x)
    {
        var medianX = Median(xs);
        return medianX > 0 ? medianY * (x / medianX) : medianY;
    }

    /// <summary>Least squares for y = a + b·x. Exactly two coefficients, deliberately.</summary>
    static bool TryFit(List<double> xs, List<double> ys, out double a, out double b)
    {
        a = b = 0;
        var n = xs.Count;
        if (n < 2) return false;
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (var i = 0; i < n; i++) { sx += xs[i]; sy += ys[i]; sxx += xs[i] * xs[i]; sxy += xs[i] * ys[i]; }
        var denom = n * sxx - sx * sx;
        if (Math.Abs(denom) < 1e-9) return false;
        b = (n * sxy - sx * sy) / denom;
        a = (sy - b * sx) / n;
        return double.IsFinite(a) && double.IsFinite(b);
    }

    /// <summary>Leave-one-out: does the two-coefficient fit beat the scaled median on runs it did
    /// not see? The simpler predictor wins ties, so a fit only ships when it actually earns it.</summary>
    static bool FitBeatsMedian(List<double> xs, List<double> ys)
    {
        if (xs.Count < 3) return false;
        double fitErr = 0, medErr = 0;
        for (var i = 0; i < xs.Count; i++)
        {
            var tx = xs.Where((_, j) => j != i).ToList();
            var ty = ys.Where((_, j) => j != i).ToList();
            var med = Median(ty);
            medErr += Math.Abs(ys[i] - ScaleMedian(tx, ty, med, xs[i]));
            fitErr += TryFit(tx, ty, out var a, out var b) ? Math.Abs(ys[i] - (a + b * xs[i])) : double.MaxValue / xs.Count;
        }
        return fitErr < medErr;                              // strictly better, not merely equal
    }

    // ------------------------------------------------------------------ remaining --

    /// <summary>Revise remaining time from MEASURED stage progress, not by ticking the preflight
    /// number down. Rules that must hold: never zero while work is outstanding; never a percentage
    /// from elapsed time; if the run is slower than predicted, the estimate goes UP with a reason.</summary>
    public static RunEstimate Remaining(RunRecord r, double elapsedActive, DateTimeOffset now)
    {
        var f = r.Fraction;

        if (r.StageSource == StageSource.ExternalOpaque)
        {
            var est = RunEstimate.None("external", "internal progress unavailable for this external operation", now);
            est.Limitations.Add($"{elapsedActive:N0}s elapsed so far");
            if (r.Prediction is { } pe && pe.HasNumber)
            {
                est.Seconds = Math.Max(0, pe.Seconds!.Value - elapsedActive);
                est.LowSeconds = Math.Max(0, (pe.LowSeconds ?? 0) - elapsedActive);
                est.HighSeconds = Math.Max((pe.HighSeconds ?? pe.Seconds!.Value) - elapsedActive, est.Seconds!.Value);
                est.Basis = "external";
                est.Samples = pe.Samples;
                est.Limitations.Add("remaining time is the prior estimate less elapsed time; the operation reports no internal progress");
            }
            return est;
        }

        if (f is null or <= 0)
        {
            // No measured fraction yet. The prior estimate less elapsed is the best available, and
            // it is FLOORED above zero: a run still waiting on unknown work never reports "0 left".
            if (r.Prediction is { } p0 && p0.HasNumber)
            {
                var left = p0.Seconds!.Value - elapsedActive;
                var est = new RunEstimate
                {
                    Seconds = Math.Max(left, MinimumRemaining(elapsedActive)),
                    LowSeconds = Math.Max(0, (p0.LowSeconds ?? 0) - elapsedActive),
                    HighSeconds = Math.Max((p0.HighSeconds ?? p0.Seconds!.Value) - elapsedActive, Math.Max(left, MinimumRemaining(elapsedActive))),
                    Basis = p0.Basis, Samples = p0.Samples, MadeUtc = now,
                    Limitations = { "no measured progress yet; this is the preflight estimate less elapsed time" },
                };
                if (left <= 0)
                    est.Revision = "the original estimate has expired and the run is still working — remaining time revised upward, not reported as zero";
                return est;
            }
            return RunEstimate.None("learning", "no measured progress and no comparable history yet", now);
        }

        var frac = Math.Clamp(f.Value, 1e-6, 1.0);
        var projectedTotal = elapsedActive / frac;
        var remaining = Math.Max(projectedTotal - elapsedActive, frac >= 1.0 ? 0 : MinimumRemaining(elapsedActive));

        var revised = new RunEstimate
        {
            Seconds = remaining,
            LowSeconds = remaining * 0.7,
            HighSeconds = remaining * 1.6,
            Basis = "measured-rate", Samples = r.Prediction?.Samples ?? 0, MadeUtc = now,
            Limitations = { $"from measured progress: {r.Counts.Processed:N0} units in {elapsedActive:N0}s ({frac * 100:N0}% of the measured work)" },
        };
        if (r.Prediction is { } p && p.HasNumber && p.HighSeconds is > 0 and { } high && projectedTotal > high)
            revised.Revision = $"running slower than predicted ({projectedTotal:N0}s projected against {p.Seconds!.Value:N0}s expected) — remaining time revised upward";
        return revised;
    }

    /// <summary>The floor under a remaining-time estimate for a run that is still working. Small,
    /// but never zero: "0 remaining" on a live run is the display lie this whole file exists to
    /// avoid, and it scales with elapsed time so a long run does not claim it is one second out.</summary>
    static double MinimumRemaining(double elapsedActive) => Math.Max(1.0, elapsedActive * 0.02);

    // ------------------------------------------------------------------ evaluation --

    /// <summary>Walk-forward evaluation over a corpus: for each run, predict it from ONLY the runs
    /// that started before it, and score both the estimator and the plain historical-duration
    /// baseline. This is what tells us whether the model earns its complexity, and it is the number
    /// reported rather than an accuracy claim made from the same runs the model was fitted on.</summary>
    public static EvaluationResult Evaluate(IReadOnlyList<RunRecord> history)
    {
        var result = new EvaluationResult();
        var ordered = history.Where(r => r.Status == RunStatus.Completed && !RunStore.IsAggregate(r))
                             .OrderBy(r => r.StartedUtc).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var target = ordered[i];
            var prior = ordered.Take(i).ToList();
            var est = Predict(prior, target, target.StartedUtc);
            if (!est.HasNumber) { result.NoEstimate++; continue; }

            var actual = target.ActiveSeconds;
            var predicted = est.Seconds!.Value;
            var comparable = Comparable(prior, target);
            var baseline = comparable.Count > 0 ? Median(comparable.Select(r => r.ActiveSeconds).ToList()) : double.NaN;

            result.Scored++;
            result.AbsoluteErrors.Add(Math.Abs(actual - predicted));
            result.RelativeErrors.Add(actual > 0 ? Math.Abs(actual - predicted) / actual : 0);
            if (actual >= (est.LowSeconds ?? predicted) && actual <= (est.HighSeconds ?? predicted)) result.WithinRange++;
            if (double.IsFinite(baseline))
            {
                result.BaselineAbsoluteErrors.Add(Math.Abs(actual - baseline));
                result.BaselineScored++;
            }
        }
        return result;
    }

    public sealed class EvaluationResult
    {
        public int Scored { get; set; }
        public int NoEstimate { get; set; }
        public int WithinRange { get; set; }
        public int BaselineScored { get; set; }
        public List<double> AbsoluteErrors { get; } = new();
        public List<double> RelativeErrors { get; } = new();
        public List<double> BaselineAbsoluteErrors { get; } = new();

        public double MedianAbsoluteError => AbsoluteErrors.Count == 0 ? double.NaN
            : RunStore.Percentile(AbsoluteErrors.OrderBy(x => x).ToList(), 0.5);
        public double MedianRelativeError => RelativeErrors.Count == 0 ? double.NaN
            : RunStore.Percentile(RelativeErrors.OrderBy(x => x).ToList(), 0.5);
        public double BaselineMedianAbsoluteError => BaselineAbsoluteErrors.Count == 0 ? double.NaN
            : RunStore.Percentile(BaselineAbsoluteErrors.OrderBy(x => x).ToList(), 0.5);
        public double RangeCoverage => Scored == 0 ? double.NaN : (double)WithinRange / Scored;
    }

    static string DescribeSize(RunRecord r)
    {
        var f = r.Features.FirstOrDefault();
        return f.Key is null ? "size not recorded" : $"{f.Key} {f.Value.Value:N0} {f.Value.Unit}";
    }
}
