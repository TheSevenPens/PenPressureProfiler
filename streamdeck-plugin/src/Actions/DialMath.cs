using System.Globalization;
using System.Text.Json.Nodes;

namespace StreamDeckPlugin.Actions;

// ─────────────────────────────────────────────────────────────────────────────
// PenPressureProfiler dials (Stream Deck +): what a turn sends to the app and
// what the touch strip shows. Pure functions of the app state, no Stream Deck
// I/O, so the unit tests compile this file in directly.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Which dial: one Stream Deck action each.</summary>
public enum DialKind { Center, Width, Bucket, Page }

/// <summary>What the dial's touch strip shows. <see cref="Indicator"/> is the
/// bar (0–100), null for layouts without one. <see cref="Dimmed"/> = the dial
/// can't act right now (offline, or not on IAF / Max).</summary>
public enum DialPush { None, ToggleCoarse, Command }

public sealed record DialFeedback(string Title, string Value, int? Indicator, bool Dimmed);

public static class DialMath
{
    /// <summary>Center / width can step coarse: this many UI steps per notch
    /// (the dial's Steps setting; push toggles it on the width dial).</summary>
    public const int CoarseFactor = 5;

    /// <summary>The app's limit on "steps" per command (ControlProtocol.MaxSteps).</summary>
    public const int MaxSteps = 100;

    /// <summary>Whether this dial has a fine / coarse Steps setting.</summary>
    public static bool HasCoarse(DialKind dial) => dial is DialKind.Center or DialKind.Width;

    /// <summary>What pushing the dial (or tapping its strip) does: a command to
    /// send (center → center on the scale's reading), a fine / coarse toggle
    /// (width), or nothing (bucket, page).</summary>
    public static DialPush PushAction(DialKind dial) => dial switch
    {
        DialKind.Center => DialPush.Command,
        DialKind.Width  => DialPush.ToggleCoarse,
        _               => DialPush.None,
    };

    /// <summary>The command for <see cref="DialPush.Command"/>.</summary>
    public static string? PushCommand(DialKind dial) => dial == DialKind.Center ? "range.center.toReading" : null;

    /// <summary>The command for a dialRotate: action and steps (always ≥ 1), or
    /// null for 0 ticks. All the notches of one event go as one command.</summary>
    public static (string Action, int Steps)? RotateCommand(DialKind dial, int ticks, bool coarse)
    {
        if (ticks == 0) return null;
        bool up = ticks > 0;
        int factor = coarse && HasCoarse(dial) ? CoarseFactor : 1;
        int steps = (int)Math.Min((long)Math.Abs((long)ticks) * factor, MaxSteps);
        string action = dial switch
        {
            DialKind.Center => up ? "range.center.increase" : "range.center.decrease",
            DialKind.Width  => up ? "range.width.increase"  : "range.width.decrease",
            DialKind.Bucket => up ? "bucket.increase"       : "bucket.decrease",
            _               => up ? "page.next"             : "page.previous",
        };
        return (action, steps);
    }

    /// <summary>Display name of a page in state.page.</summary>
    public static string PageName(string? page) => page switch
    {
        "iaf"        => "IAF",
        "max"        => "Max",
        "response"   => "Response",
        "timeseries" => "Time Series",
        null or ""   => "–",
        _            => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(page),
    };

    /// <summary>The touch strip for a dial, from the app's last state message.</summary>
    public static DialFeedback Feedback(DialKind dial, JsonObject? state, bool connected, bool coarse)
    {
        string label = dial switch
        {
            DialKind.Center => "Center",
            DialKind.Width  => "Width",
            DialKind.Bucket => "Bucket",
            _               => "Page",
        };
        if (coarse && HasCoarse(dial)) label += $" ×{CoarseFactor}";

        if (!connected || state is null) return new DialFeedback(label, "offline", dial == DialKind.Page ? null : 0, true);

        var page = (state["page"] as JsonValue)?.ToString();
        if (dial == DialKind.Page) return new DialFeedback(label, PageName(page), null, false);

        // Center / width / bucket follow whichever of IAF / Max is showing.
        if (page is not ("iaf" or "max")) return new DialFeedback(label, "–", 0, true);

        var acc = state["accumulator"]?[page] as JsonObject;
        var limits = acc?["limits"] as JsonObject;
        string field = dial switch { DialKind.Center => "center", DialKind.Width => "width", _ => "bucket" };
        double? value = Num(acc?[field]);

        int? indicator = 0;
        if (value is { } v)
        {
            if (dial == DialKind.Bucket)
            {
                var sizes = (limits?["buckets"] as JsonArray)?.Select(Num).OfType<double>().ToList() ?? [];
                indicator = BucketPercent(v, sizes);
            }
            else
            {
                double? min = Num(limits?[field + "Min"]), max = Num(limits?[field + "Max"]);
                indicator = min is { } lo && max is { } hi ? Percent(v, lo, hi) : 0;
            }
        }

        return new DialFeedback($"{PageName(page)} {label}", value is { } x ? FormatGf(x) : "–", indicator, false);
    }

    /// <summary>Where <paramref name="value"/> sits between the limits, 0–100.</summary>
    public static int Percent(double value, double min, double max)
        => max > min ? (int)Math.Round(Math.Clamp((value - min) / (max - min), 0, 1) * 100) : 0;

    /// <summary>The bucket size's place in the picker (smallest = 0, largest = 100).</summary>
    public static int BucketPercent(double bucket, IReadOnlyList<double> sizesSmallestFirst)
    {
        if (sizesSmallestFirst.Count < 2) return 0;
        int best = 0;
        for (int i = 1; i < sizesSmallestFirst.Count; i++)
            if (Math.Abs(sizesSmallestFirst[i] - bucket) < Math.Abs(sizesSmallestFirst[best] - bucket)) best = i;
        return (int)Math.Round(100.0 * best / (sizesSmallestFirst.Count - 1));
    }

    public static string FormatGf(double gf) => gf.ToString("0.##", CultureInfo.InvariantCulture) + " gf";

    private static double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
}
