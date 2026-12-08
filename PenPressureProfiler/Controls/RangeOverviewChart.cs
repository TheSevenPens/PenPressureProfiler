using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PenPressureProfiler.Model;

namespace PenPressureProfiler.Controls;

/// <summary>
/// The iaf / max "range overview": where the focus range sits on the full force
/// scale, and how % at-or-over runs through it. Three drawings
/// (<see cref="Variant"/>): Zoom strip, Curve, Minimap — see
/// docs/design/range-overview-mockup.html, which this follows closely.
///
/// Drawn by hand in <see cref="Render"/> (like <see cref="RangeSlider"/>). It
/// paints its own card background so the light track and neutral heat colour
/// read against the page. All the maths lives in <see cref="RangeOverviewMath"/>.
/// Hovering a cell, dot or bar shows its counts as a tooltip.
/// </summary>
public sealed class RangeOverviewChart : Control
{
    public static readonly StyledProperty<RangeOverviewVariant> VariantProperty =
        AvaloniaProperty.Register<RangeOverviewChart, RangeOverviewVariant>(nameof(Variant));
    public static readonly StyledProperty<RangeOverviewData?> DataProperty =
        AvaloniaProperty.Register<RangeOverviewChart, RangeOverviewData?>(nameof(Data));

    public RangeOverviewVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    /// <summary>The page snapshot to draw. Set a new instance to redraw.</summary>
    public RangeOverviewData? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    static RangeOverviewChart()
    {
        AffectsRender<RangeOverviewChart>(VariantProperty, DataProperty);
    }

    public RangeOverviewChart()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    // ── Layout (mockup coordinates) ─────────────────────────────────────────
    private const double PadX      = 12;    // card inner padding
    private const double HeaderH   = 30;    // title row above the figure
    private const double L = 8, R = 8;      // figure side margins (as the mockup)
    private const double FigH_A    = 250;   // Zoom strip figure height at the minimum cell height
    private const double ZoomCellH = 58, ZoomCellMaxH = 130;   // Zoom strip bucket-cell height range
    private const double ShareBarH = 44;
    private double _zh = ZoomCellH;
    private const double FigH_BC   = 300;   // Curve / Minimap minimum figure height
    private const double FigH_Max  = 620;   // …and maximum, so a tall window doesn't over-stretch them
    private const double LegendReserve = 60;
    private const string FontName  = "Segoe UI,sans-serif";

    // Per-render state.
    private DrawingContext _ctx = null!;
    private RangeOverviewData _d = null!;     // display counts (Min count filter applied): what is drawn
    private RangeOverviewData _raw = null!;   // exact counts: tooltips, share bar, "waiting"
    private double _W;                       // figure width
    private double _ox, _oy;                 // figure origin in control coords (for hit rects)
    private double _full0, _full1;           // full-scale axis
    private Color _bg, _track, _ink, _ink2, _ink3, _un, _ov, _mid;
    private readonly List<(Rect Rect, string Tip)> _hits = new();
    private string? _tip;

    private double X(double gf) => RangeOverviewMath.ToX(gf, _full0, _full1, L, _W - L - R);

    // ── Render ──────────────────────────────────────────────────────────────

    public override void Render(DrawingContext ctx)
    {
        _ctx = ctx;
        _hits.Clear();
        ResolvePalette();

        var bounds = new Rect(Bounds.Size);
        ctx.DrawRectangle(new SolidColorBrush(_bg), null, bounds, 8, 8);

        if (Data is not { } raw || Bounds.Width < 160) return;
        _raw = raw;
        // Everything below draws from the filtered counts; a category under the
        // Min count reads as 0 (see RangeOverviewData.MinCount).
        var d = raw.MinCount <= 0 ? raw : raw with
        {
            Under = raw.ShownUnder(), Over = raw.ShownOver(),
            BelowUnder = raw.ShownBelowUnder, BelowOver = raw.ShownBelowOver,
            AboveUnder = raw.ShownAboveUnder, AboveOver = raw.ShownAboveOver,
        };
        _d = d;
        _W = Bounds.Width - 2 * PadX;
        _full0 = d.ScaleMin;
        _full1 = Math.Max(d.ScaleMax, d.ScaleMin + 1e-9);

        _ox = PadX; _oy = 6;
        DrawHeader();

        _oy = HeaderH + 6;
        // Curve / Minimap grow into the height they're given (room kept for the
        // legend). The Zoom strip grows only its bucket cells (half the spare height).
        _zh = Math.Clamp(ZoomCellH + (Bounds.Height - _oy - FigH_A - ShareBarH - LegendReserve) / 2, ZoomCellH, ZoomCellMaxH);
        double figH = Variant == RangeOverviewVariant.ZoomStrip
            ? FigH_A + (_zh - ZoomCellH)
            : Math.Clamp(Bounds.Height - _oy - LegendReserve, FigH_BC, FigH_Max);
        double after;
        using (ctx.PushTransform(Matrix.CreateTranslation(_ox, _oy)))
        {
            switch (Variant)
            {
                case RangeOverviewVariant.Curve:   DrawCurve(figH);   after = figH; break;
                case RangeOverviewVariant.Minimap: DrawMinimap(figH); after = figH; break;
                default:                           DrawZoomStrip();   after = figH + DrawShareBar(figH + 6); break;
            }
            DrawLegend(after + 12);
        }
    }

    private void ResolvePalette()
    {
        _bg    = ColorRes("RangeChartBackgroundBrush", Colors.White);
        _track = ColorRes("RangeChartTrackBrush", Color.Parse("#F3F4F6"));
        _ink   = ColorRes("PrimaryTextBrush", Color.Parse("#1A1A1A"));
        _ink2  = ColorRes("SecondaryTextBrush", Color.Parse("#555555"));
        _ink3  = ColorRes("TertiaryTextBrush", Color.Parse("#888888"));
        _un    = ColorRes("RangeUnderBrush", Color.Parse("#2563EB"));
        _ov    = ColorRes("RangeOverBrush", Color.Parse("#D97706"));
        _mid   = ColorRes("RangeMidBrush", Color.Parse("#E5E7EB"));
    }

    private Color ColorRes(string key, Color fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var r))
        {
            if (r is ISolidColorBrush b) return b.Color;
            if (r is Color c) return c;
        }
        return fallback;
    }

    // ── Header: title + "Now …" ─────────────────────────────────────────────

    private void DrawHeader()
    {
        var d = _d;
        using var _ = _ctx.PushTransform(Matrix.CreateTranslation(_ox, _oy));
        string title = $"RANGE OVERVIEW · {d.Title} · {Fmt(_full0, 0)}–{Fmt(_full1, 0)} gf";
        double tw = Text(0, 14, title, _ink2, 12, 0, bold: true);

        var segs = new List<(string S, bool Bold)>();
        if (d.CurrentGf is { } f && _raw.Total > 0)
        {
            segs.Add(("Now ", false));
            segs.Add(($"{Fmt(f, d.Decimals)} gf", true));
            segs.Add(($" · {(d.CurrentOver ? "over" : "under")}", false));
            if (Crossing() is { } cx)
            {
                segs.Add((" · 50% crossing ", false));
                segs.Add(($"≈ {Fmt(cx, d.Decimals > 0 ? 2 : 0)} gf", true));
            }
        }
        else if (_raw.Total == 0) segs.Add(("Waiting for samples", false));
        else if (d.CurrentGf is { } f2) { segs.Add(("Now ", false)); segs.Add(($"{Fmt(f2, d.Decimals)} gf", true)); }

        var fts = segs.Select(s => Ft(s.S, s.Bold ? _ink : _ink2, 13, s.Bold)).ToList();
        double total = fts.Sum(t => t.WidthIncludingTrailingWhitespace);
        if (total > _W - tw - 16) return;   // no room: the title wins
        double x = _W - total;
        foreach (var t in fts)
        {
            _ctx.DrawText(t, new Point(x, 15 - t.Baseline));
            x += t.WidthIncludingTrailingWhitespace;
        }
    }

    // Same number READINGS records (RangeOverviewData.ShownCrossing50): _d holds the filtered counts.
    private double? Crossing() => RangeOverviewMath.Crossing50(_d.MinGf, _d.BucketWidth, _d.Under, _d.Over);

    // ── Shared pieces ───────────────────────────────────────────────────────

    /// <summary>The full-scale axis line, ticks and labels, at <paramref name="y"/>.</summary>
    private void Axis(double y)
    {
        Line(L, y, _W - R, y, WithAlpha(_ink3, 0.5), 1);
        var ticks = RangeOverviewMath.Ticks(_full0, _full1, _W - L - R);
        for (int i = 0; i < ticks.Count; i++)
        {
            double x = X(ticks[i]);
            Line(x, y, x, y + 4, _ink3, 1);
            bool last = i == ticks.Count - 1 && Math.Abs(ticks[i] - _full1) < 1e-9;
            Text(x, y + 17, Fmt(ticks[i], ticks[i] % 1 == 0 ? 0 : 1) + (last ? " gf" : ""), _ink2, 12,
                 i == 0 ? 0 : last ? 1 : 0.5);
        }
    }

    /// <summary>Start / center / end labels for the focus range, or one
    /// combined label when the three would collide.</summary>
    private void RangeLabels(double y)
    {
        var d = _d;
        double x0 = X(d.MinGf), x1 = X(d.MaxGf), xc = X(Math.Min(d.CenterGf, _full1));
        string lo = Fmt(d.MinGf, d.Decimals), hi = Fmt(d.MaxGf, d.Decimals);
        string c = "◆ " + Fmt(d.CenterGf, d.Decimals > 0 ? 1 : 0);
        var tlo = Ft(lo, _ink, 12, true); var thi = Ft(hi, _ink, 12, true); var tc = Ft(c, _ink2, 12, false);

        double loR = x0 + tlo.Width / 2, hiL = x1 - thi.Width / 2;
        double cL = xc - tc.Width / 2, cR = xc + tc.Width / 2;
        bool fits = x1 - x0 > 110 && loR + 6 <= cL && cR + 6 <= hiL;
        if (fits)
        {
            Text(x0, y, lo, _ink, 12, 0.5, bold: true);
            Text(x1, y, hi, _ink, 12, 0.5, bold: true);
            Text(xc, y, c, _ink2, 12, 0.5);
        }
        else
        {
            Text(Math.Clamp((x0 + x1) / 2, 60, _W - 60), y, $"{lo} – {hi} · {c}", _ink, 12, 0.5, bold: true);
        }
    }

    /// <summary>The current-force needle: a line with a dot coloured under / over.</summary>
    private void Needle(double y0, double y1)
    {
        if (_d.CurrentGf is not { } f) return;
        double x = X(f);
        Line(x, y0, x, y1, _ink, 2);
        _ctx.DrawEllipse(new SolidColorBrush(_d.CurrentOver ? _ov : _un), new Pen(new SolidColorBrush(_bg), 2),
                         new Point(x, y0), 3.5, 3.5);
    }

    /// <summary>Tooltip with the exact counts (as in the table) of a cell:
    /// <paramref name="cell"/> -1 = below the range, 0…n-1 = a bucket, n = above.</summary>
    private string CellTip(string label, int cell)
    {
        var r = _raw;
        var (under, over) = cell < 0 ? (r.BelowUnder, r.BelowOver)
                          : cell >= r.BucketCount ? (r.AboveUnder, r.AboveOver)
                          : (r.Under[cell], r.Over[cell]);
        var p = RangeOverviewMath.PercentOver(under, over);
        var s = $"{label}\nUnder {N(under)} · Over {N(over)}\n" +
                (p is { } v ? $"{v:F1}% at-or-over" : "no samples yet");
        if (r.IsFiltered(under, over)) s += $"\nCounts under {r.MinCount} are hidden in the chart";
        return s;
    }

    private string BucketLabel(int i) => $"{Fmt(_d.BucketLower(i), _d.Decimals)}–{Fmt(_d.BucketUpper(i), _d.Decimals)} gf";
    private string BelowLabel => "< " + Fmt(_d.MinGf, _d.Decimals);
    private string AboveLabel => "≥ " + Fmt(_d.MaxGf, _d.Decimals);

    // ── A: Zoom strip ───────────────────────────────────────────────────────

    private void DrawZoomStrip()
    {
        var d = _d;
        int n = d.BucketCount;
        double W = _W;
        double? pB = RangeOverviewMath.PercentOver(d.BelowUnder, d.BelowOver);
        double? pA = RangeOverviewMath.PercentOver(d.AboveUnder, d.AboveOver);
        double x0 = X(d.MinGf), x1 = X(d.MaxGf);

        // (1) full-scale track
        const double ty = 34, th = 22;
        RangeLabels(ty - 10);
        Rect(new Rect(L, ty, W - L - R, th), _track, rx: 4);
        if (x0 - L > 1)
        {
            var r = new Rect(L, ty, x0 - L, th);
            if (pB is { } p) Rect(r, WithAlpha(Heat(p), 0.55));
            Hatch(r);
            Hit(r, CellTip($"Below range ({BelowLabel} gf)", -1));
        }
        if (W - R - x1 > 1)
        {
            var r = new Rect(x1, ty, W - R - x1, th);
            if (pA is { } p) Rect(r, WithAlpha(Heat(p), 0.55));
            Hatch(r);
            Hit(r, CellTip($"Above range ({AboveLabel} gf)", n));
        }
        for (int i = 0; i < n; i++)
        {
            double a = X(d.BucketLower(i)), b = X(d.BucketUpper(i));
            var p = RangeOverviewMath.PercentOver(d.Under[i], d.Over[i]);
            Rect(new Rect(a, ty, Math.Max(0.5, b - a), th), p is { } v ? Heat(v) : _bg);
        }
        StrokeRect(new Rect(x0 - 1, ty - 3, x1 - x0 + 2, th + 6), _ink, 2, rx: 3);
        double xc = X(d.CenterGf);
        Line(xc, ty - 3, xc, ty + th + 3, _ink, 1, dash: (2, 2));
        Needle(ty - 6, ty + th + 4);
        Axis(ty + th + 8);

        // (2) funnel
        const double zy = 128, g = 6;
        double zh = _zh;
        double ew = Math.Min(78, W * 0.11);
        double z0 = L + ew + g, z1 = W - R - ew - g;
        double ZX(double gf) => z0 + (gf - d.MinGf) / (d.MaxGf - d.MinGf) * (z1 - z0);
        Polygon(WithAlpha(_ink, 0.06), new Point(x0, ty + th + 3), new Point(x1, ty + th + 3),
                new Point(z1, zy - 4), new Point(z0, zy - 4));
        Line(x0, ty + th + 3, z0, zy - 4, _ink3, 1, dash: (3, 3));
        Line(x1, ty + th + 3, z1, zy - 4, _ink3, 1, dash: (3, 3));

        // (3) zoomed strip: end cells + one cell per bucket
        var spans = new List<(double L, double R)>();   // bottom-row label spans, for collision checks
        void EndCell(double x, string lab, long u, long o, bool flash, int cell)
        {
            var r = new Rect(x, zy, ew, zh);
            var p = RangeOverviewMath.PercentOver(u, o);
            Rect(r, p is { } v ? Heat(v) : _track, rx: 4);
            Hatch(r, 4);
            if (flash) StrokeRect(new Rect(x + 1, zy + 1, ew - 2, zh - 2), _ink, 2, rx: 3);
            Hit(r, CellTip(lab + " gf (one total)", cell));
            spans.Add(TextSpan(x + ew / 2, lab, 12, 0.5));
            Text(x + ew / 2, zy + zh + 16, lab, _ink2, 12, 0.5);
            Text(x + ew / 2, zy + zh + 31, N(u + o), _ink3, 12, 0.5);
        }
        EndCell(L, BelowLabel, d.BelowUnder, d.BelowOver, d.LastIndex == -1, -1);
        EndCell(z1 + g, AboveLabel, d.AboveUnder, d.AboveOver, d.LastIndex == n, n);

        double cw = n > 0 ? (z1 - z0) / n : 0;
        for (int i = 0; i < n; i++)
        {
            double x = z0 + i * cw;
            var p = RangeOverviewMath.PercentOver(d.Under[i], d.Over[i]);
            var r = new Rect(x + 1, zy, Math.Max(0.5, cw - 2), zh);
            Rect(r, p is { } v ? Heat(v) : _track, rx: cw > 8 ? 3 : 0);
            Hit(new Rect(x, zy, cw, zh), CellTip(BucketLabel(i), i));
            if (d.LastIndex == i)
                StrokeRect(new Rect(x + 2, zy + 1, Math.Max(1, cw - 4), zh - 2), _ink, 2, rx: 2);
            if (cw >= 34 && p is { } pv)
                Text(x + cw / 2, zy + zh / 2 + 4, $"{Math.Round(pv):0}%",
                     RangeOverviewMath.UseLightText(pv) ? Colors.White : _ink, 11.5, 0.5, bold: true);
        }
        int every = RangeOverviewMath.LabelEvery(cw);
        for (int i = 0; i <= n; i += every)
        {
            double x = Math.Min(z0 + i * cw, z1);
            string lab = Fmt(i < n ? d.BucketLower(i) : d.MaxGf, d.Decimals);
            Line(x, zy + zh + 2, x, zy + zh + 6, _ink3, 1);
            var span = TextSpan(x, lab, 12, 0.5);
            if (spans.Any(s => span.L < s.R + 4 && span.R > s.L - 4)) continue;
            spans.Add(span);
            Text(x, zy + zh + 18, lab, _ink2, 12, 0.5);
        }

        if (Crossing() is { } cx)
        {
            double x = ZX(cx);
            Line(x, zy - 8, x, zy, _ink, 1.5);
            Line(x, zy + zh, x, zy + zh + 24, _ink, 1.5);
            string lab = $"50% crossing ≈ {Fmt(cx, d.Decimals > 0 ? 2 : 0)} gf";
            var t = Ft(lab, _ink, 12, true);
            double left = Math.Clamp(x - t.Width / 2, z0, Math.Max(z0, z1 - t.Width));
            _ctx.DrawText(t, new Point(left, zy + zh + 40 - t.Baseline));
        }
        if (d.LastIndex is { } li && li >= 0 && li < n && d.CurrentGf is { } f && f >= d.MinGf && f < d.MaxGf)
        {
            double x = ZX(f);
            Polygon(new SolidColorBrush(_ink), new Point(x - 5, zy - 9), new Point(x + 5, zy - 9), new Point(x, zy - 2));
        }
        Text(L, zy - 12, "Focus range, by bucket", _ink2, 12, 0, bold: true);
    }

    /// <summary>A: share of samples below / within / above the range. Returns its height.</summary>
    private double DrawShareBar(double y)
    {
        var d = _raw;   // raw on purpose: sample counts, not the filtered classification
        long tot = d.Total, bT = d.BelowTotal, aT = d.AboveTotal, wT = d.WithinTotal;
        double w = _W;   // the share bar spans the full figure width
        const double h = 10, gap = 2;
        var parts = new[] { (bT, WithAlpha(_ink3, 0.55)), (wT, _ink), (aT, WithAlpha(_ink3, 0.55)) };
        int shown = parts.Count(p => p.Item1 > 0);
        double avail = w - gap * Math.Max(0, shown - 1);
        using (_ctx.PushClip(new RoundedRect(new Rect(0, y, w, h), 3)))
        {
            if (tot == 0) Rect(new Rect(0, y, w, h), _track);
            double x = 0;
            foreach (var (cnt, col) in parts)
            {
                if (cnt <= 0) continue;
                double pw = avail * cnt / tot;
                Rect(new Rect(x, y, pw, h), col);
                x += pw + gap;
            }
        }
        double ty = y + h + 16;
        double S(long v) => RangeOverviewMath.Share(v, tot);
        Text(0, ty, $"Below {S(bT):0}% · {N(bT)}", _ink2, 12.5, 0);
        Text(w / 2, ty, $"Within {S(wT):0}% · {N(wT)}", _ink, 12.5, 0.5, bold: true);
        Text(w, ty, $"Above {S(aT):0}% · {N(aT)}", _ink2, 12.5, 1);
        return h + 22 + 6;
    }

    // ── B: Curve on the full scale ──────────────────────────────────────────

    private void DrawCurve(double H)
    {
        var d = _d;
        int n = d.BucketCount;
        double W = _W;
        const double top = 40;
        double bot = H - 40;
        double Y(double p) => bot - p / 100 * (bot - top);
        double x0 = X(d.MinGf), x1 = X(d.MaxGf), xc = X(d.CenterGf);

        Rect(new Rect(x0, top - 6, x1 - x0, bot - top + 6), WithAlpha(_ink, 0.07));
        Line(x0, top - 6, x0, bot, _ink, 1.5);
        Line(x1, top - 6, x1, bot, _ink, 1.5);
        Line(xc, top - 6, xc, bot, WithAlpha(_ink, 0.6), 1, dash: (2, 3));
        RangeLabels(top - 14);

        foreach (var p in new[] { 0.0, 50, 100 })
        {
            Line(L, Y(p), W - R, Y(p), WithAlpha(_ink3, p == 50 ? 0.6 : 0.25), 1, dash: p == 50 ? (4, 4) : null);
            // 100% sits under its line so it can't meet the range labels above.
            Text(W - R, p == 100 ? Y(p) + 13 : Y(p) - 7, $"{p:0}% over", _ink3, 11, 1);
        }

        double? pB = RangeOverviewMath.PercentOver(d.BelowUnder, d.BelowOver);
        double? pA = RangeOverviewMath.PercentOver(d.AboveUnder, d.AboveOver);
        if (pB is { } b && x0 - L > 4)
        {
            Line(L, Y(b), x0 - 3, Y(b), Heat(b), 3, dash: (6, 4));
            Hit(new Rect(L, Y(b) - 5, x0 - 3 - L, 10), CellTip($"Below range ({BelowLabel} gf, one total)", -1));
            if (x0 - L > 120)
                Text((L + x0) / 2, Y(b) + (b > 70 ? 18 : -8), $"below: {b:F1}% · {N(d.BelowTotal)}", _ink2, 12, 0.5);
        }
        if (pA is { } a && W - R - x1 > 4)
        {
            Line(x1 + 3, Y(a), W - R, Y(a), Heat(a), 3, dash: (6, 4));
            Hit(new Rect(x1 + 3, Y(a) - 5, W - R - x1 - 3, 10), CellTip($"Above range ({AboveLabel} gf, one total)", n));
            if (W - R - x1 > 120)
                Text((x1 + W - R) / 2, Y(a) + (a > 70 ? 18 : -8), $"above: {a:F1}% · {N(d.AboveTotal)}", _ink2, 12, 0.5);
        }

        long mx = 1;
        for (int i = 0; i < n; i++) mx = Math.Max(mx, d.Under[i] + d.Over[i]);
        var pts = new List<(Point P, int I, long T, double Pct)>();
        for (int i = 0; i < n; i++)
        {
            long t = d.Under[i] + d.Over[i];
            if (t == 0) continue;
            double pct = d.Over[i] * 100.0 / t;
            pts.Add((new Point(X(d.BucketCenter(i)), Y(pct)), i, t, pct));
        }
        if (pts.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(pts[0].P, false);
                foreach (var p in pts.Skip(1)) g.LineTo(p.P);
                g.EndFigure(false);
            }
            _ctx.DrawGeometry(null, new Pen(new SolidColorBrush(WithAlpha(_ink, 0.75)), 2, lineJoin: PenLineJoin.Round), geo);
        }
        foreach (var (pt, i, t, pct) in pts)
        {
            double r = RangeOverviewMath.DotRadius(t, mx);
            _ctx.DrawEllipse(new SolidColorBrush(Heat(pct)), new Pen(new SolidColorBrush(d.LastIndex == i ? _ink : _bg), 2), pt, r, r);
            Hit(new Rect(pt.X - r - 2, pt.Y - r - 2, 2 * r + 4, 2 * r + 4), CellTip(BucketLabel(i), i));
        }
        if (Crossing() is { } cx) Line(X(cx), Y(50) - 14, X(cx), Y(50) + 14, _ink, 2);
        Needle(bot, bot + 6);
        Axis(bot + 6);
    }

    // ── C: Minimap + histogram ──────────────────────────────────────────────

    private void DrawMinimap(double H)
    {
        var d = _d;
        int n = d.BucketCount;
        double W = _W;
        const double my = 22, mh = 14;
        double x0 = X(d.MinGf), x1 = X(d.MaxGf);

        Rect(new Rect(L, my, W - L - R, mh), _track, rx: 3);
        if (x0 - L > 0)
        {
            var r = new Rect(L, my, x0 - L, mh);
            Hatch(r);
            Hit(r, CellTip("Below range", -1));
        }
        if (W - R - x1 > 0)
        {
            var r = new Rect(x1, my, W - R - x1, mh);
            Hatch(r);
            Hit(r, CellTip("Above range", n));
        }
        Rect(new Rect(x0, my - 3, Math.Max(3, x1 - x0), mh + 6), WithAlpha(_ink, 0.85), rx: 3);
        RangeLabels(my - 8);
        Needle(my - 4, my + mh + 4);
        Text(L, my + mh + 15, Fmt(_full0, 0), _ink2, 11, 0);
        Text(W - R, my + mh + 15, Fmt(_full1, 0) + " gf", _ink2, 11, 1);

        const double top = 86, g = 10;
        double bot = H - 38;
        double ew = Math.Min(60, W * 0.09);
        double z0 = L + ew + g, z1 = W - R - ew - g;
        double cw = n > 0 ? (z1 - z0) / n : 0;
        Polygon(WithAlpha(_ink, 0.05), new Point(x0, my + mh + 3), new Point(x1, my + mh + 3),
                new Point(z1, top - 14), new Point(z0, top - 14));

        long mx = 1;
        for (int i = 0; i < n; i++) mx = Math.Max(mx, d.Under[i] + d.Over[i]);
        double cap = mx * 1.15;
        double Y(double v) => bot - Math.Min(v, cap) / cap * (bot - top);

        // Faint gridlines at tidy (whole) counts, once the range has data.
        double step = Math.Max(1, RangeOverviewMath.NiceStep(mx, 2));
        for (double v = step; d.WithinTotal > 0 && v <= cap + 1e-9; v += step)
        {
            Line(z0, Y(v), z1, Y(v), WithAlpha(_ink3, 0.25), 1);
            Text(z0 + 2, Y(v) - 3, N((long)v), _ink3, 11, 0);
        }

        void Bar(double x, double w, long u, long o, string lab, bool flash, bool hatch, int cell)
        {
            Hit(new Rect(x, top, w, bot - top), CellTip(lab, cell));
            double yu = Y(u), yo = Y(u + o), rx = w > 6 ? 2 : 0;
            if (u > 0) Rect(new Rect(x, yu, w, bot - yu), _un, rx);
            if (o > 0) Rect(new Rect(x, yo, w, Math.Max(0, (u > 0 ? yu - 2 : bot) - yo)), _ov, rx);
            if (hatch && u + o > 0) Hatch(new Rect(x, yo, w, bot - yo));
            if (RangeOverviewMath.IsBroken(u + o, mx))
            {
                var pen = new Pen(new SolidColorBrush(_bg), 3);
                _ctx.DrawLine(pen, new Point(x - 2, top + 10), new Point(x + w + 2, top + 4));
                _ctx.DrawLine(pen, new Point(x - 2, top + 15), new Point(x + w + 2, top + 9));
            }
            if (flash) Rect(new Rect(x - 2, Math.Min(yo, bot - 4) - 3, w + 4, 3), _ink);
        }

        Bar(L + 6, ew - 12, d.BelowUnder, d.BelowOver, $"Below range ({BelowLabel} gf, one total)", d.LastIndex == -1, true, -1);
        Text(L + ew / 2, bot + 16, BelowLabel, _ink2, 12, 0.5);
        Text(L + ew / 2, Math.Max(top - 2, Y(d.BelowTotal) - 6), N(d.BelowTotal), _ink, 11.5, 0.5);
        Bar(z1 + g + 6, ew - 12, d.AboveUnder, d.AboveOver, $"Above range ({AboveLabel} gf, one total)", d.LastIndex == n, true, n);
        Text(z1 + g + ew / 2, bot + 16, AboveLabel, _ink2, 12, 0.5);
        Text(z1 + g + ew / 2, Math.Max(top - 2, Y(d.AboveTotal) - 6), N(d.AboveTotal), _ink, 11.5, 0.5);

        for (int i = 0; i < n; i++)
            Bar(z0 + i * cw + (cw > 4 ? 1 : 0), Math.Max(0.6, cw - (cw > 4 ? 2 : 0)), d.Under[i], d.Over[i],
                BucketLabel(i), d.LastIndex == i, false, i);
        Line(z0, bot, z1, bot, _ink3, 1);

        var spans = new List<(double L, double R)>
        {
            TextSpan(L + ew / 2, BelowLabel, 12, 0.5),
            TextSpan(z1 + g + ew / 2, AboveLabel, 12, 0.5),
        };
        int every = RangeOverviewMath.LabelEvery(cw);
        for (int i = 0; i <= n; i += every)
        {
            double x = Math.Min(z0 + i * cw, z1);
            string lab = Fmt(i < n ? d.BucketLower(i) : d.MaxGf, d.Decimals);
            var span = TextSpan(x, lab, 12, 0.5);
            if (spans.Any(s => span.L < s.R + 4 && span.R > s.L - 4)) continue;
            spans.Add(span);
            Text(x, bot + 16, lab, _ink2, 12, 0.5);
        }

        if (Crossing() is { } cx && d.MaxGf > d.MinGf)
        {
            double x = z0 + (cx - d.MinGf) / (d.MaxGf - d.MinGf) * (z1 - z0);
            Line(x, top - 8, x, bot, _ink, 1.5, dash: (4, 3));
            var t = Ft($"50% ≈ {Fmt(cx, d.Decimals > 0 ? 2 : 0)} gf", _ink, 12, true);
            double left = Math.Clamp(x - t.Width / 2, z0, Math.Max(z0, z1 - t.Width));
            _ctx.DrawText(t, new Point(left, bot + 32 - t.Baseline));
        }
    }

    // ── Legend ──────────────────────────────────────────────────────────────

    private void DrawLegend(double y)
    {
        var items = new List<(Action<double, double>? Swatch, double SwW, string Label)>();
        if (Variant == RangeOverviewVariant.Minimap)
        {
            items.Add(((x, yy) => Rect(new Rect(x, yy, 14, 10), _un, 2), 14, "Under threshold"));
            items.Add(((x, yy) => Rect(new Rect(x, yy, 14, 10), _ov, 2), 14, "At or over threshold"));
        }
        else
        {
            items.Add((GradientSwatch, 70, "0% → 50% → 100% at-or-over"));
        }
        items.Add(((x, yy) => { var r = new Rect(x, yy, 14, 10); Hatch(r); StrokeRect(r, _ink3, 1, 2); }, 14,
                   "Outside range (one total each side)"));
        if (Variant != RangeOverviewVariant.Minimap)
            items.Add(((x, yy) => Rect(new Rect(x, yy, 3, 10), _ink), 3, "Current force"));
        items.Add((null, 0, Variant switch
        {
            RangeOverviewVariant.ZoomStrip => "Outlined cell: last sample",
            RangeOverviewVariant.Curve     => "Dot size: samples in bucket",
            _                              => "Bar over a column: last sample",
        }));

        if (_raw.MinCount > 0)
            items.Add((null, 0, $"Hiding counts < {_raw.MinCount} (table shows all)"));

        double x = 0, lineH = 20;
        foreach (var (sw, swW, label) in items)
        {
            var t = Ft(label, _ink2, 12.5, false);
            double w = (sw is null ? 0 : swW + 6) + t.Width;
            if (x > 0 && x + w > _W) { x = 0; y += lineH; }
            if (sw is not null) { sw(x, y + 3); x += swW + 6; }
            _ctx.DrawText(t, new Point(x, y + 8 - t.Height / 2));
            x += t.Width + 18;
        }
    }

    private void GradientSwatch(double x, double y)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint   = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(_un, 0), new GradientStop(_mid, 0.5), new GradientStop(_ov, 1) },
        };
        _ctx.DrawRectangle(brush, null, new Rect(x, y, 70, 10), 2, 2);
    }

    // ── Drawing helpers ─────────────────────────────────────────────────────

    private Color Heat(double p)
    {
        var c = RangeOverviewMath.Heat(p, ToRgb(_un), ToRgb(_mid), ToRgb(_ov));
        return Color.FromRgb(c.R, c.G, c.B);
    }

    private static Rgb ToRgb(Color c) => new(c.R, c.G, c.B);
    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(255 * a * c.A / 255.0), c.R, c.G, c.B);

    private void Rect(Rect r, Color fill, double rx = 0) => Rect(r, new SolidColorBrush(fill), rx);
    private void Rect(Rect r, IBrush fill, double rx = 0)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        _ctx.DrawRectangle(fill, null, r, rx, rx);
    }

    private void StrokeRect(Rect r, Color stroke, double thickness, double rx = 0)
        => _ctx.DrawRectangle(null, new Pen(new SolidColorBrush(stroke), thickness), r, rx, rx);

    private void Line(double x0, double y0, double x1, double y1, Color c, double thickness, (double On, double Off)? dash = null)
    {
        var pen = new Pen(new SolidColorBrush(c), thickness);
        // Avalonia scales dash lengths by the pen thickness; the mockup's are in px.
        if (dash is { } ds) pen.DashStyle = new DashStyle(new[] { ds.On / thickness, ds.Off / thickness }, 0);
        _ctx.DrawLine(pen, new Point(x0, y0), new Point(x1, y1));
    }

    private void Polygon(IBrush fill, params Point[] pts)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(pts[0], true);
            foreach (var p in pts.Skip(1)) g.LineTo(p);
            g.EndFigure(true);
        }
        _ctx.DrawGeometry(fill, null, geo);
    }
    private void Polygon(Color fill, params Point[] pts) => Polygon(new SolidColorBrush(fill), pts);

    /// <summary>Diagonal hatch marking "one total" (the out-of-range zones).</summary>
    private void Hatch(Rect r, double rx = 0)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        var pen = new Pen(new SolidColorBrush(WithAlpha(_ink, 0.28)), 1.6);
        using (_ctx.PushClip(new RoundedRect(r, rx)))
        {
            const double step = 8.5;   // 6 px apart, measured across the 45° lines
            for (double x = r.Left - r.Height; x < r.Right; x += step)
                _ctx.DrawLine(pen, new Point(x, r.Bottom), new Point(x + r.Height, r.Top));
        }
    }

    private void Hit(Rect r, string tip) => _hits.Add((r.Translate(new Vector(_ox, _oy)), tip));

    private static FormattedText Ft(string s, Color c, double size, bool bold)
        => Ft(s, new SolidColorBrush(c), size, bold);
    private static FormattedText Ft(string s, IBrush brush, double size, bool bold)
        => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
               new Typeface(new FontFamily(FontName), FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal),
               size, brush);

    /// <summary>Draws text with its baseline at <paramref name="y"/> (as SVG does);
    /// <paramref name="anchor"/> 0 = start, 0.5 = middle, 1 = end. Kept inside the
    /// figure horizontally. Returns the width.</summary>
    private double Text(double x, double y, string s, Color c, double size, double anchor, bool bold = false)
    {
        var t = Ft(s, c, size, bold);
        double left = Math.Clamp(x - t.Width * anchor, -PadX + 2, Math.Max(-PadX + 2, _W + PadX - 2 - t.Width));
        _ctx.DrawText(t, new Point(left, y - t.Baseline));
        return t.Width;
    }

    private (double L, double R) TextSpan(double x, string s, double size, double anchor)
    {
        double w = Ft(s, _ink, size, false).Width;
        return (x - w * anchor, x - w * anchor + w);
    }

    private static string Fmt(double v, int dp) => v.ToString("N" + dp, CultureInfo.InvariantCulture);
    private static string N(long v) => v.ToString("N0", CultureInfo.InvariantCulture);

    // ── Tooltips ────────────────────────────────────────────────────────────

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        string? tip = null;
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].Rect.Contains(p)) { tip = _hits[i].Tip; break; }
        if (tip == _tip) return;
        _tip = tip;
        ToolTip.SetTip(this, tip);
        if (tip is null) ToolTip.SetIsOpen(this, false);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _tip = null;
        ToolTip.SetTip(this, null);
        ToolTip.SetIsOpen(this, false);
    }
}
