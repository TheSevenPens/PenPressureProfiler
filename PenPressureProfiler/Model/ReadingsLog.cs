using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PenPressureProfiler.Model;

/// <summary>Which column a recorded reading goes in.</summary>
public enum ReadingKind { Iaf, Max }

/// <summary>One pen's readings: its IAF and max pressure (gf), each optional.</summary>
public sealed class ReadingRow
{
    /// <summary>1-based row number (its position in the log).</summary>
    [JsonIgnore] public int Index { get; internal set; }

    [JsonPropertyName("pen")]    public string  Pen    { get; set; } = "";
    [JsonPropertyName("iaf")]    public double? Iaf    { get; set; }
    [JsonPropertyName("max")]    public double? Max    { get; set; }
    /// <summary>Closed by "New pen": the next reading starts a new row.</summary>
    [JsonPropertyName("closed")] public bool    Closed { get; set; }

    [JsonIgnore] public bool IsEmpty => Iaf is null && Max is null;

    public double? Get(ReadingKind kind) => kind == ReadingKind.Iaf ? Iaf : Max;

    internal void Set(ReadingKind kind, double? value)
    {
        if (kind == ReadingKind.Iaf) Iaf = value; else Max = value;
    }
}

/// <summary>
/// The READINGS table on the iaf / max pages: a running log of per-pen IAF and
/// max-pressure readings, paired into rows. Pure logic (no UI), so the pairing
/// rules are unit-tested; the window calls <see cref="Record"/>,
/// <see cref="NewPen"/> and <see cref="Undo"/>, as a remote action can later.
/// <para>Pairing: a row holds at most one IAF and one Max, IAF first. A reading
/// goes in the current (last) row unless that row is closed, already has that
/// kind, or (for IAF) already has a Max; then it starts a new row.</para>
/// </summary>
public sealed class ReadingsLog
{
    private readonly List<ReadingRow> _rows = [];

    /// <summary>One entry per recorded value, newest last: where it went and
    /// whether recording it created the row. In memory only.</summary>
    private readonly List<(ReadingRow Row, ReadingKind Kind, bool CreatedRow)> _undo = [];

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
        _undo.Add((row, kind, startNew));
        return row;
    }

    /// <summary>Closes the current row so the next reading starts a new one.
    /// Returns false (and does nothing) when there is no row or it's empty.</summary>
    public bool NewPen()
    {
        if (Current is not { IsEmpty: false } row || row.Closed) return false;
        row.Closed = true;
        return true;
    }

    /// <summary>Removes the last recorded value (and its row, if recording it
    /// started that row). Returns what was undone, or null when nothing can be.</summary>
    public (ReadingRow Row, ReadingKind Kind)? Undo()
    {
        if (_undo.Count == 0) return null;
        var (row, kind, created) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        row.Set(kind, null);
        if (created || row.IsEmpty) _rows.Remove(row);
        Renumber();
        return (row, kind);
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

    /// <summary>The log as a Markdown table, numbers right-aligned.</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.Append("| # | Pen | IAF (gf) | Max (gf) |\n");
        sb.Append("|---|---|--:|--:|\n");
        foreach (var r in _rows)
            sb.Append($"| {r.Index} | {r.Pen.Replace("|", "\\|")} | {Format(ReadingKind.Iaf, r.Iaf)} | {Format(ReadingKind.Max, r.Max)} |\n");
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

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed class FileModel
    {
        [JsonPropertyName("rows")] public List<ReadingRow>? Rows { get; set; }
    }

    /// <summary>Loads a saved log. Never throws: a missing or bad file gives an
    /// empty log. The undo history isn't saved.</summary>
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
