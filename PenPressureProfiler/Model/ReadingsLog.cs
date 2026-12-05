using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PenPressureProfiler.Model;

/// <summary>Which column a recorded reading goes in.</summary>
public enum ReadingKind { Iaf, Max }

/// <summary>Outcome of <see cref="ReadingsLog.DriftCorrect"/>.</summary>
public enum DriftCorrectResult { Applied, NothingToCorrect, AlreadyCorrected }

/// <summary>One pen's readings: its IAF and max pressure (gf), each optional.
/// <see cref="Iaf"/> / <see cref="Max"/> are the values as recorded; a
/// drift correction stores the subtracted scale reading in the matching
/// offset, and <see cref="Value"/> gives the corrected value.</summary>
public sealed class ReadingRow
{
    /// <summary>1-based row number (its position in the log).</summary>
    [JsonIgnore] public int Index { get; internal set; }

    [JsonPropertyName("pen")]       public string  Pen       { get; set; } = "";
    /// <summary>IAF as recorded (before any drift correction).</summary>
    [JsonPropertyName("iaf")]       public double? Iaf       { get; set; }
    /// <summary>Max as recorded (before any drift correction).</summary>
    [JsonPropertyName("max")]       public double? Max       { get; set; }
    /// <summary>Scale reading subtracted from <see cref="Iaf"/>, or null if not corrected.</summary>
    [JsonPropertyName("iafOffset")] public double? IafOffset { get; set; }
    /// <summary>Scale reading subtracted from <see cref="Max"/>, or null if not corrected.</summary>
    [JsonPropertyName("maxOffset")] public double? MaxOffset { get; set; }
    /// <summary>Closed by "New pen": the next reading starts a new row.</summary>
    [JsonPropertyName("closed")]    public bool    Closed    { get; set; }

    [JsonIgnore] public bool IsEmpty => Iaf is null && Max is null;

    /// <summary>The value as recorded (null when the slot is empty).</summary>
    public double? Get(ReadingKind kind) => kind == ReadingKind.Iaf ? Iaf : Max;

    /// <summary>The subtracted drift offset, or null when not corrected.</summary>
    public double? Offset(ReadingKind kind) => kind == ReadingKind.Iaf ? IafOffset : MaxOffset;

    public bool IsCorrected(ReadingKind kind) => Get(kind) is not null && Offset(kind) is not null;

    /// <summary>The value to show: as recorded, minus the drift offset if corrected.</summary>
    public double? Value(ReadingKind kind)
        => Get(kind) is { } raw ? ReadingsLog.Round(kind, raw - (Offset(kind) ?? 0)) : null;

    internal void Set(ReadingKind kind, double? value)
    {
        if (kind == ReadingKind.Iaf) { Iaf = value; IafOffset = null; }
        else                         { Max = value; MaxOffset = null; }
    }

    internal void SetOffset(ReadingKind kind, double? offset)
    {
        if (kind == ReadingKind.Iaf) IafOffset = offset; else MaxOffset = offset;
    }
}

/// <summary>
/// The READINGS table on the iaf / max pages: a running log of per-pen IAF and
/// max-pressure readings, paired into rows. Pure logic (no UI), so the pairing
/// rules are unit-tested; the window calls <see cref="Record"/>,
/// <see cref="NewPen"/>, <see cref="DriftCorrect"/> and <see cref="Undo"/>, as
/// a remote action can later.
/// <para>Pairing: a row holds at most one IAF and one Max, IAF first. A reading
/// goes in the current (last) row unless that row is closed, already has that
/// kind, or (for IAF) already has a Max; then it starts a new row.</para>
/// </summary>
public sealed class ReadingsLog
{
    private readonly List<ReadingRow> _rows = [];

    /// <summary>One entry per change that Undo reverses, newest last: a
    /// recorded value (and whether recording it created the row), or a drift
    /// correction of one. In memory only.</summary>
    private readonly List<UndoEntry> _undo = [];

    private readonly record struct UndoEntry(ReadingRow Row, ReadingKind Kind, bool CreatedRow, bool IsCorrection);

    public IReadOnlyList<ReadingRow> Rows => _rows;

    /// <summary>The row the next reading may go in (the last one), or null.</summary>
    public ReadingRow? Current => _rows.Count > 0 ? _rows[^1] : null;

    public bool CanUndo => _undo.Count > 0;

    /// <summary>Records a reading (rounded with <see cref="Round"/>) and returns
    /// the row it went in. <paramref name="penName"/> names a row this starts.</summary>
    public ReadingRow Record(ReadingKind kind, double value, string? penName)
    {
        var row = Current;
        bool startNew = row is null || row.Closed || row.Get(kind) is not null
                        || (kind == ReadingKind.Iaf && row.Max is not null);
        if (startNew)
        {
            row = new ReadingRow { Pen = (penName ?? "").Trim(), Index = _rows.Count + 1 };
            _rows.Add(row);
        }
        row!.Set(kind, Round(kind, value));
        _undo.Add(new UndoEntry(row, kind, startNew, IsCorrection: false));
        return row;
    }

    /// <summary>The most recently recorded value still in the log (row and
    /// kind), or null. This is what <see cref="DriftCorrect"/> applies to.</summary>
    public (ReadingRow Row, ReadingKind Kind)? LastRecorded
        => _undo.Count > 0 ? (_undo[^1].Row, _undo[^1].Kind) : null;

    /// <summary>
    /// Drift correction: subtracts <paramref name="scaleReading"/> (the scale's
    /// reading with the pen lifted, rounded like the value's kind) from the most
    /// recently recorded value. Once only: a corrected value can't be corrected
    /// again until the correction is undone. The result isn't clamped, so it can
    /// be negative.
    /// </summary>
    public DriftCorrectResult DriftCorrect(double scaleReading)
    {
        if (LastRecorded is not { } last) return DriftCorrectResult.NothingToCorrect;
        if (last.Row.IsCorrected(last.Kind)) return DriftCorrectResult.AlreadyCorrected;
        last.Row.SetOffset(last.Kind, Round(last.Kind, scaleReading));
        _undo.Add(new UndoEntry(last.Row, last.Kind, CreatedRow: false, IsCorrection: true));
        return DriftCorrectResult.Applied;
    }

    /// <summary>Closes the current row so the next reading starts a new one.
    /// Returns false (and does nothing) when there is no row or it's empty.</summary>
    public bool NewPen()
    {
        if (Current is not { IsEmpty: false } row || row.Closed) return false;
        row.Closed = true;
        return true;
    }

    /// <summary>Reverts the last change: a drift correction goes back to the
    /// recorded value; a recorded value is removed (with its row, if recording
    /// it started that row). Returns what was undone, or null when nothing can be.</summary>
    public (ReadingRow Row, ReadingKind Kind, bool WasCorrection)? Undo()
    {
        if (_undo.Count == 0) return null;
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (e.IsCorrection)
        {
            e.Row.SetOffset(e.Kind, null);
            return (e.Row, e.Kind, true);
        }
        e.Row.Set(e.Kind, null);
        if (e.CreatedRow || e.Row.IsEmpty) _rows.Remove(e.Row);
        Renumber();
        return (e.Row, e.Kind, false);
    }

    public void Clear()
    {
        _rows.Clear();
        _undo.Clear();
    }

    /// <summary>Renames row <paramref name="index"/> (1-based). False if no such row.</summary>
    public bool SetPen(int index, string pen)
    {
        if (index < 1 || index > _rows.Count) return false;
        _rows[index - 1].Pen = (pen ?? "").Trim();
        return true;
    }

    /// <summary>IAF to 0.01 gf, Max to 0.1 gf.</summary>
    public static double Round(ReadingKind kind, double gf)
        => Math.Round(gf, kind == ReadingKind.Iaf ? 2 : 1, MidpointRounding.AwayFromZero);

    /// <summary>A value as shown in the table and the Markdown ("—" when empty).</summary>
    public static string Format(ReadingKind kind, double? gf)
        => gf is { } v ? v.ToString(kind == ReadingKind.Iaf ? "F2" : "F1", CultureInfo.InvariantCulture) : "—";

    /// <summary>A row's value as shown: corrected values get a trailing "*".</summary>
    public static string FormatValue(ReadingRow row, ReadingKind kind)
        => Format(kind, row.Value(kind)) + (row.IsCorrected(kind) ? "*" : "");

    /// <summary>"Drift-corrected: 10.60 − 3.10 = 7.50", or null when not corrected.</summary>
    public static string? CorrectionNote(ReadingRow row, ReadingKind kind)
        => row.IsCorrected(kind)
            ? $"Drift-corrected: {Format(kind, row.Get(kind))} − {Format(kind, row.Offset(kind))} = {Format(kind, row.Value(kind))}"
            : null;

    public const string CorrectedFootnote = "* drift-corrected: scale reading after lifting the pen was subtracted.";

    /// <summary>The log as a Markdown table, numbers right-aligned; corrected
    /// values are marked "*" and explained under the table.</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.Append("| # | Pen | IAF (gf) | Max (gf) |\n");
        sb.Append("|---|---|--:|--:|\n");
        foreach (var r in _rows)
            sb.Append($"| {r.Index} | {r.Pen.Replace("|", "\\|")} | {FormatValue(r, ReadingKind.Iaf)} | {FormatValue(r, ReadingKind.Max)} |\n");
        if (_rows.Any(r => r.IsCorrected(ReadingKind.Iaf) || r.IsCorrected(ReadingKind.Max)))
            sb.Append('\n').Append(CorrectedFootnote).Append('\n');
        return sb.ToString();
    }

    private void Renumber()
    {
        for (int i = 0; i < _rows.Count; i++) _rows[i].Index = i + 1;
    }

    // ── Persistence ──────────────────────────────────────────────────────────

    /// <summary>Next to the user settings: %LOCALAPPDATA%\PenPressureProfiler\readings.json.</summary>
    public static readonly string DefaultPath = Path.Combine(
        Path.GetDirectoryName(UserSettings.DefaultPath)!, "readings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class FileModel
    {
        [JsonPropertyName("rows")] public List<ReadingRow>? Rows { get; set; }
    }

    /// <summary>Loads a saved log. Never throws: a missing or bad file gives an
    /// empty log. The undo history isn't saved. Files from before drift
    /// correction simply have no offsets.</summary>
    public static ReadingsLog Load(string? path = null)
    {
        var log = new ReadingsLog();
        try
        {
            path ??= DefaultPath;
            if (!File.Exists(path)) return log;
            var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), JsonOptions);
            foreach (var r in model?.Rows ?? [])
            {
                if (r is null || r.IsEmpty) continue;
                r.Pen ??= "";
                log._rows.Add(r);
            }
            log.Renumber();
        }
        catch { log._rows.Clear(); }
        return log;
    }

    /// <summary>Saves the log. Never throws; a failed save is ignored.</summary>
    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new FileModel { Rows = _rows }, JsonOptions));
        }
        catch { }
    }
}
