using System.Text.Json.Serialization;

namespace PenPressureProfiler.Model;

/// <summary>
/// On-disk form of an Accumulator run. v2 stores both targets (IAF and
/// Max pressure), each with its force range, selected bucket width, and the
/// per-bucket off/on counts for <b>every</b> width layout (so a loaded file can
/// still switch bucket size without losing data).
/// <para>v3 (current) adds each target's <b>fine bins</b> (<see cref="AccumulatorTargetSnapshot.Bins"/>):
/// the real data, from which any range and bucket width is recomputed. It still
/// writes the v2 per-width layouts for the saved range, so older app versions
/// can open a v3 file (they ignore the bins). Loading a v2 / v1 file maps its
/// finest layout onto the bins: see <c>AccumulatorController.ImportLayouts</c>.</para>
/// <para>v1 files (single IAF target) are still read: they have the legacy
/// top-level <see cref="MinGf"/>/<see cref="MaxGf"/>/<see cref="SelectedWidth"/>/
/// <see cref="Layouts"/> fields and no <see cref="Targets"/>.</para>
/// <para>The JSON wire names for the counters stay <c>"zero"</c>/<c>"nonZero"</c>
/// (etc.) for backward-compatibility with already-saved files; the C# properties
/// use the generalised <c>Under</c>/<c>AtOrOver</c> threshold names.</para>
/// </summary>
public sealed class AccumulatorSnapshotFile
{
    [JsonPropertyName("metadata")]     public SessionMetadata? Metadata { get; set; }

    /// <summary>Format version. Absent/0 = legacy single-target (IAF) file.</summary>
    [JsonPropertyName("version")]      public int     Version      { get; set; }
    /// <summary>Target that was active when saved ("Iaf" / "MaxPressure";
    /// "Saturation" from earlier builds is also accepted on load).</summary>
    [JsonPropertyName("activeTarget")] public string? ActiveTarget { get; set; }

    /// <summary>v2: one entry per target.</summary>
    [JsonPropertyName("targets")]      public List<AccumulatorTargetSnapshot>? Targets { get; set; }

    // ── Legacy v1 top-level fields (still read; written as null in v2) ─────────
    [JsonPropertyName("minGf")]         public double MinGf         { get; set; }
    [JsonPropertyName("maxGf")]         public double MaxGf         { get; set; }
    [JsonPropertyName("selectedWidth")] public double SelectedWidth { get; set; }
    [JsonPropertyName("layouts")]       public List<AccumulatorLayoutSnapshot>? Layouts { get; set; }
}

/// <summary>One target's range, selected width, and per-width layouts.</summary>
public sealed class AccumulatorTargetSnapshot
{
    [JsonPropertyName("target")]        public string Target        { get; set; } = "Iaf";
    [JsonPropertyName("minGf")]         public double MinGf         { get; set; }
    [JsonPropertyName("maxGf")]         public double MaxGf         { get; set; }
    [JsonPropertyName("selectedWidth")] public double SelectedWidth { get; set; }
    [JsonPropertyName("layouts")]       public List<AccumulatorLayoutSnapshot> Layouts { get; set; } = [];
    /// <summary>v3: the fine bins (the real data). v3 files also keep
    /// <see cref="Layouts"/> for the saved range so older app versions can read them.</summary>
    [JsonPropertyName("bins")]          public AccumulatorBinsSnapshot? Bins { get; set; }
}

public sealed class AccumulatorLayoutSnapshot
{
    [JsonPropertyName("width")]        public double      Width         { get; set; }
    [JsonPropertyName("zero")]         public List<long>  Under         { get; set; } = [];
    [JsonPropertyName("nonZero")]      public List<long>  AtOrOver      { get; set; } = [];
    [JsonPropertyName("belowZero")]    public long        BelowUnder    { get; set; }
    [JsonPropertyName("belowNonZero")] public long        BelowAtOrOver { get; set; }
    [JsonPropertyName("aboveZero")]    public long        AboveUnder    { get; set; }
    [JsonPropertyName("aboveNonZero")] public long        AboveAtOrOver { get; set; }
}

/// <summary>v3: a target's fine bins (see <c>AccumulatorController.BinCounts</c>).
/// <c>under</c> / <c>atOrOver</c> are the grid bins from 0 gf up, bin i covering
/// [i·binWidth, (i+1)·binWidth); trailing empty bins are omitted.</summary>
public sealed class AccumulatorBinsSnapshot
{
    [JsonPropertyName("binWidth")]         public double     BinWidth         { get; set; }
    [JsonPropertyName("under")]            public List<long> Under            { get; set; } = [];
    [JsonPropertyName("atOrOver")]         public List<long> AtOrOver         { get; set; } = [];
    [JsonPropertyName("negativeUnder")]    public long       NegativeUnder    { get; set; }
    [JsonPropertyName("negativeAtOrOver")] public long       NegativeAtOrOver { get; set; }
    [JsonPropertyName("overflowUnder")]    public long       OverflowUnder    { get; set; }
    [JsonPropertyName("overflowAtOrOver")] public long       OverflowAtOrOver { get; set; }
}

/// <summary>Converts between <see cref="AccumulatorSnapshotFile"/> and an
/// <see cref="AccumulatorController"/>. UI-free, so save / load is testable.</summary>
public static class AccumulatorSnapshotIo
{
    /// <summary>Current file version. 3 = fine bins per target (plus per-width
    /// layouts for the saved range, so v2-era apps can still open the file).</summary>
    public const int CurrentVersion = 3;

    public static AccumulatorSnapshotFile Build(AccumulatorController c, SessionMetadata? metadata) => new()
    {
        Metadata     = metadata,
        Version      = CurrentVersion,
        ActiveTarget = c.Target.ToString(),
        Targets      = [BuildTarget(c, AccumTarget.Iaf), BuildTarget(c, AccumTarget.MaxPressure)],
    };

    private static AccumulatorTargetSnapshot BuildTarget(AccumulatorController c, AccumTarget t)
    {
        var (min, max, width) = c.GetConfig(t);
        var bins = c.ExportBins(t);
        return new AccumulatorTargetSnapshot
        {
            Target        = t.ToString(),
            MinGf         = min,
            MaxGf         = max,
            SelectedWidth = width,
            Bins = new AccumulatorBinsSnapshot
            {
                BinWidth = bins.BinWidth, Under = [.. bins.Under], AtOrOver = [.. bins.AtOrOver],
                NegativeUnder = bins.NegativeUnder, NegativeAtOrOver = bins.NegativeAtOrOver,
                OverflowUnder = bins.OverflowUnder, OverflowAtOrOver = bins.OverflowAtOrOver,
            },
            Layouts = c.ExportLayouts(t).Select(l => new AccumulatorLayoutSnapshot
            {
                Width = l.Width, Under = [.. l.Under], AtOrOver = [.. l.AtOrOver],
                BelowUnder = l.BelowUnder, BelowAtOrOver = l.BelowAtOrOver,
                AboveUnder = l.AboveUnder, AboveAtOrOver = l.AboveAtOrOver,
            }).ToList(),
        };
    }

    /// <summary>
    /// Loads a file of any version into the controller: v3 bins as saved; v2 / v1
    /// per-width counts via <see cref="AccumulatorController.ImportLayouts"/>
    /// (finest width, each bucket at its centre bin). Selects the file's active
    /// target. Returns the targets that were loaded.
    /// </summary>
    public static IReadOnlyList<AccumTarget> Apply(AccumulatorSnapshotFile snap, AccumulatorController c)
    {
        var loaded = new List<AccumTarget>();
        if (snap.Targets is { Count: > 0 })
        {
            foreach (var ts in snap.Targets)
            {
                if (ParseTarget(ts.Target) is not { } t) continue;
                if (ts.Bins is { } b && Math.Abs(b.BinWidth - AccumulatorController.BinWidthGf(t)) < 1e-9)
                    c.ImportBins(t, ts.MinGf, ts.MaxGf, ts.SelectedWidth, new AccumulatorController.BinCounts(
                        b.BinWidth, [.. b.Under], [.. b.AtOrOver],
                        b.NegativeUnder, b.NegativeAtOrOver, b.OverflowUnder, b.OverflowAtOrOver));
                else
                    c.ImportLayouts(t, ts.MinGf, ts.MaxGf, ts.SelectedWidth, ToLayoutCounts(ts.Layouts));
                loaded.Add(t);
            }
            if (ParseTarget(snap.ActiveTarget) is { } active) c.SetTarget(active);
        }
        else
        {
            // Legacy v1: single IAF target stored at the top level.
            c.ImportLayouts(AccumTarget.Iaf, snap.MinGf, snap.MaxGf, snap.SelectedWidth, ToLayoutCounts(snap.Layouts ?? []));
            c.SetTarget(AccumTarget.Iaf);
            loaded.Add(AccumTarget.Iaf);
        }
        return loaded;
    }

    private static List<AccumulatorController.LayoutCounts> ToLayoutCounts(IEnumerable<AccumulatorLayoutSnapshot> layouts) =>
        layouts.Select(l => new AccumulatorController.LayoutCounts(
            l.Width, [.. l.Under], [.. l.AtOrOver],
            l.BelowUnder, l.BelowAtOrOver, l.AboveUnder, l.AboveAtOrOver)).ToList();

    /// <summary>Parses a saved target string, accepting the legacy "Saturation"
    /// name (renamed to MaxPressure). Null if unrecognised.</summary>
    public static AccumTarget? ParseTarget(string? s)
    {
        if (string.Equals(s, "Saturation", StringComparison.OrdinalIgnoreCase))
            return AccumTarget.MaxPressure;
        return Enum.TryParse<AccumTarget>(s, out var t) ? t : null;
    }
}
