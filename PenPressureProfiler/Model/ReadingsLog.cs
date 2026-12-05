using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PenPressureProfiler.Model;

/// <summary>Which slot a recorded reading goes in.</summary>
public enum ReadingKind { Iaf, Max }

/// <summary>Where a recorded value came from: the live scale reading, or the
/// accumulator's 50% crossing (as the range overview shows it).</summary>
public enum ReadingSource { Scale, Crossing }

/// <summary>Outcome of <see cref="ReadingsLog.Record"/>.</summary>
public enum RecordResult { Recorded, SlotFilled }

/// <summary>Outcome of <see cref="ReadingsLog.DriftCorrect"/>.</summary>
public enum DriftCorrectResult { Applied, NothingToCorrect, AlreadyCorrected }

/// <summary>
/// One reading card: a pen's ID (the user's own inventory number, e.g.
/// "HUP.0002") and its IAF and max pressure (gf), each optional.
/// <see cref="Iaf"/> / <see cref="Max"/> are the values as recorded; a drift
/// correction stores the subtracted scale reading in the matching offset, and
/// <see cref="Value"/> gives the corrected value.
/// </summary>
public sealed class ReadingCard
{
    /// <summary>1-based card number (its position in the column).</summary>
    [JsonIgnore] public int Index { get; internal set; }

    /// <summary>The pen's inventory ID; empty when not entered yet.</summary>
    [JsonPropertyName("id")]        public string  Id        { get; set; } = "";
    /// <summary>IAF as recorded (before any drift correction).</summary>
    [JsonPropertyName("iaf")]       public double? Iaf       { get; set; }
    /// <summary>Max as recorded (before any drift correction).</summary>
    [JsonPropertyName("max")]       public double? Max       { get; set; }
    /// <summary>Scale reading subtracted from <see cref="Iaf"/>, or null if not corrected.</summary>
    [JsonPropertyName("iafOffset")] public double? IafOffset { get; set; }
    /// <summary>Scale reading subtracted from <see cref="Max"/>, or null if not corrected.</summary>
    [JsonPropertyName("maxOffset")] public double? MaxOffset { get; set; }
    /// <summary>"crossing" when <see cref="Iaf"/> came from the 50% crossing; null = the scale.</summary>
    [JsonPropertyName("iafSource")] public string? IafSource { get; set; }
    /// <summary>"crossing" when <see cref="Max"/> came from the 50% crossing; null = the scale.</summary>
    [JsonPropertyName("maxSource")] public string? MaxSource { get; set; }

    internal const string CrossingSourceName = "crossing";

    [JsonIgnore] public bool IsEmpty => Iaf is null && Max is null;

    /// <summary>The value as recorded (null when the slot is empty).</summary>
    public double? Get(ReadingKind kind) => kind == ReadingKind.Iaf ? Iaf : Max;

    /// <summary>The subtracted drift offset, or null when not corrected.</summary>
    public double? Offset(ReadingKind kind) => kind == ReadingKind.Iaf ? IafOffset : MaxOffset;

    public bool IsCorrected(ReadingKind kind) => Get(kind) is not null && Offset(kind) is not null;

    /// <summary>Where the value came from (Scale for an empty slot or an older file).</summary>
    public ReadingSource Source(ReadingKind kind)
        => Get(kind) is not null && (kind == ReadingKind.Iaf ? IafSource : MaxSource) == CrossingSourceName
            ? ReadingSource.Crossing : ReadingSource.Scale;

    /// <summary>The value to show: as recorded, minus the drift offset if corrected.</summary>
    public double? Value(ReadingKind kind)
        => Get(kind) is { } raw ? ReadingsLog.Round(kind, raw - (Offset(kind) ?? 0)) : null;

    internal void Set(ReadingKind kind, double? value, ReadingSource source = ReadingSource.Scale)
    {
        var src = value is not null && source == ReadingSource.Crossing ? CrossingSourceName : null;
        if (kind == ReadingKind.Iaf) { Iaf = value; IafOffset = null; IafSource = src; }
        else                         { Max = value; MaxOffset = null; MaxSource = src; }
    }

    internal void SetOffset(ReadingKind kind, double? offset)
    {
        if (kind == ReadingKind.Iaf) IafOffset = offset; else MaxOffset = offset;
    }
}

/// <summary>
/// The READINGS pane on the iaf / max pages: a column of reading cards, one
/// per pen, each with an ID and an IAF and Max slot. Pure logic (no UI), so
/// it is unit-tested; the window calls <see cref="NewCard"/>,
/// <see cref="Record"/>, <see cref="DriftCorrect"/> and <see cref="Undo"/>, as
/// a remote action can later.
/// <para>A reading goes in the <see cref="Current"/> card's slot for its kind
/// (a card is created first if there are none). A filled slot is never
/// overwritten: <see cref="Record"/> returns <see cref="RecordResult.SlotFilled"/>.</para>
/// </summary>
public sealed class ReadingsLog
{
    private readonly List<ReadingCard> _cards = [];

    private enum UndoOp { CreateCard, Value, Correction, Duplicate, Delete, Erase }

    /// <summary>One entry per change Undo reverses, newest last. For a value,
    /// <c>CreatedCard</c> says recording it also created the card (no cards
    /// yet), so undoing it removes the card too. <c>PrevCurrent</c> is the
    /// current card before the change; <c>Position</c> is where a deleted card
    /// was (0-based). <c>Erased</c> is what an erase removed (value, drift
    /// offset, source), restored by undo. In memory only.</summary>
    private readonly record struct UndoEntry(UndoOp Op, ReadingCard Card, ReadingKind Kind,
                                             bool CreatedCard, ReadingCard? PrevCurrent, int Position = -1,
                                             ErasedValue? Erased = null);

    private sealed record ErasedValue(double Value, double? Offset, ReadingSource Source);

    private readonly List<UndoEntry> _undo = [];

    public IReadOnlyList<ReadingCard> Cards => _cards;

    /// <summary>The card readings go in; null only when there are no cards.</summary>
    public ReadingCard? Current { get; private set; }

    public bool CanUndo => _undo.Count > 0;

    /// <summary>Adds an empty card at the end and makes it current.</summary>
    public ReadingCard NewCard()
    {
        var prev = Current;
        var card = AddCard();
        _undo.Add(new UndoEntry(UndoOp.CreateCard, card, default, false, prev));
        return card;
    }

    private ReadingCard AddCard()
    {
        var card = new ReadingCard { Index = _cards.Count + 1 };
        _cards.Add(card);
        Current = card;
        return card;
    }

    /// <summary>Inserts a copy of card <paramref name="index"/> (1-based) right
    /// after it: ID, values, drift corrections and sources. The copy becomes
    /// current. Undo removes it. Null if no such card.</summary>
    public ReadingCard? Duplicate(int index)
    {
        if (index < 1 || index > _cards.Count) return null;
        var src = _cards[index - 1];
        var copy = new ReadingCard
        {
            Id = src.Id, Iaf = src.Iaf, Max = src.Max,
            IafOffset = src.IafOffset, MaxOffset = src.MaxOffset,
            IafSource = src.IafSource, MaxSource = src.MaxSource,
        };
        var prev = Current;
        _cards.Insert(index, copy);
        Renumber();
        Current = copy;
        _undo.Add(new UndoEntry(UndoOp.Duplicate, copy, default, false, prev));
        return copy;
    }

    /// <summary>Removes card <paramref name="index"/> (1-based). If it was
    /// current, the next card (or the previous one, if it was last) becomes
    /// current. Undo puts it back where it was and makes it current. False if
    /// no such card.</summary>
    public bool Delete(int index)
    {
        if (index < 1 || index > _cards.Count) return false;
        var card = _cards[index - 1];
        var prev = Current;
        _cards.RemoveAt(index - 1);
        Renumber();
        if (ReferenceEquals(Current, card))
            Current = _cards.Count == 0 ? null : _cards[Math.Min(index - 1, _cards.Count - 1)];
        _undo.Add(new UndoEntry(UndoOp.Delete, card, default, false, prev, index - 1));
        return true;
    }

    /// <summary>Empties card <paramref name="index"/>'s (1-based) IAF or Max
    /// slot as if it had never been recorded: value, drift correction and
    /// source go, and the slot can be recorded into again. The card becomes
    /// current. Undo puts all of it back. False if no such card or the slot is
    /// already empty.</summary>
    public bool Erase(int index, ReadingKind kind)
    {
        if (index < 1 || index > _cards.Count) return false;
        var card = _cards[index - 1];
        if (card.Get(kind) is not { } value) return false;
        var erased = new ErasedValue(value, card.Offset(kind), card.Source(kind));
        var prev = Current;
        card.Set(kind, null);
        Current = card;
        _undo.Add(new UndoEntry(UndoOp.Erase, card, kind, false, prev, Erased: erased));
        return true;
    }

    /// <summary>Makes card <paramref name="index"/> (1-based) current. False if no such card.</summary>
    public bool Select(int index)
    {
        if (index < 1 || index > _cards.Count) return false;
        Current = _cards[index - 1];
        return true;
    }

    /// <summary>Records a reading (rounded with <see cref="Round"/>) into the
    /// current card, creating one if there are none. A slot that already holds
    /// a value is left alone (<see cref="RecordResult.SlotFilled"/>).
    /// <paramref name="source"/> is kept with the value (shown and copied).</summary>
    public RecordResult Record(ReadingKind kind, double value, ReadingSource source = ReadingSource.Scale)
    {
        var prev = Current;
        if (Current is { } c && c.Get(kind) is not null) return RecordResult.SlotFilled;
        bool created = Current is null;
        var card = Current ?? AddCard();
        card.Set(kind, Round(kind, value), source);
        _undo.Add(new UndoEntry(UndoOp.Value, card, kind, created, prev));
        return RecordResult.Recorded;
    }

    /// <summary>The most recently recorded value (card and kind), or null.
    /// Card creations, duplicates, deletes and erases after it don't count; if
    /// its card has since been deleted, or the value erased, there is none. This is what
    /// <see cref="DriftCorrect"/> applies to.</summary>
    public (ReadingCard Card, ReadingKind Kind)? LastRecorded
    {
        get
        {
            for (int i = _undo.Count - 1; i >= 0; i--)
                if (_undo[i].Op is UndoOp.Value or UndoOp.Correction)
                    return _cards.Contains(_undo[i].Card) && _undo[i].Card.Get(_undo[i].Kind) is not null
                        ? (_undo[i].Card, _undo[i].Kind) : null;
            return null;
        }
    }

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
        if (last.Card.IsCorrected(last.Kind)) return DriftCorrectResult.AlreadyCorrected;
        last.Card.SetOffset(last.Kind, Round(last.Kind, scaleReading));
        _undo.Add(new UndoEntry(UndoOp.Correction, last.Card, last.Kind, false, Current));
        return DriftCorrectResult.Applied;
    }

    /// <summary>What <see cref="Undo"/> reverted.</summary>
    public enum UndoneKind { Correction, Value, Card, Duplicate, Delete, Erase }

    /// <summary>Reverts the last change, newest first: a drift correction (back
    /// to the recorded value), a recorded value (and its card, if recording it
    /// created the card), a card's creation or duplicate (removing it), or a
    /// delete (restoring the card where it was), or an erase (the value back
    /// with its drift correction and source). Returns what was
    /// undone, or null when nothing can be.</summary>
    public UndoneKind? Undo()
    {
        if (_undo.Count == 0) return null;
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        switch (e.Op)
        {
            case UndoOp.Correction:
                e.Card.SetOffset(e.Kind, null);
                Current = e.Card;
                return UndoneKind.Correction;

            case UndoOp.Value:
                e.Card.Set(e.Kind, null);
                if (e.CreatedCard) RemoveCard(e.Card, e.PrevCurrent);
                else Current = e.Card;
                return UndoneKind.Value;

            case UndoOp.Duplicate:
                RemoveCard(e.Card, e.PrevCurrent);
                return UndoneKind.Duplicate;

            case UndoOp.Delete:
                _cards.Insert(Math.Clamp(e.Position, 0, _cards.Count), e.Card);
                Renumber();
                Current = e.Card;
                return UndoneKind.Delete;

            case UndoOp.Erase when e.Erased is { } x:
                e.Card.Set(e.Kind, x.Value, x.Source);
                e.Card.SetOffset(e.Kind, x.Offset);
                Current = e.Card;
                return UndoneKind.Erase;

            default:
                RemoveCard(e.Card, e.PrevCurrent);
                return UndoneKind.Card;
        }
    }

    private void RemoveCard(ReadingCard card, ReadingCard? prevCurrent)
    {
        _cards.Remove(card);
        Renumber();
        if (ReferenceEquals(Current, card) || Current is null || !_cards.Contains(Current))
            Current = prevCurrent is not null && _cards.Contains(prevCurrent)
                ? prevCurrent
                : _cards.Count > 0 ? _cards[^1] : null;
    }

    public void Clear()
    {
        _cards.Clear();
        _undo.Clear();
        Current = null;
    }

    /// <summary>Sets card <paramref name="index"/>'s (1-based) ID. False if no such card.</summary>
    public bool SetId(int index, string id)
    {
        if (index < 1 || index > _cards.Count) return false;
        _cards[index - 1].Id = (id ?? "").Trim();
        return true;
    }

    /// <summary>IAF to 0.01 gf, Max to 0.1 gf.</summary>
    public static double Round(ReadingKind kind, double gf)
        => Math.Round(gf, kind == ReadingKind.Iaf ? 2 : 1, MidpointRounding.AwayFromZero);

    /// <summary>A value as shown on the cards and in the Markdown ("—" when empty).</summary>
    public static string Format(ReadingKind kind, double? gf)
        => gf is { } v ? v.ToString(kind == ReadingKind.Iaf ? "F2" : "F1", CultureInfo.InvariantCulture) : "—";

    /// <summary>A card's value as shown: corrected values get a trailing "*".</summary>
    public static string FormatValue(ReadingCard card, ReadingKind kind)
        => Format(kind, card.Value(kind)) + (card.IsCorrected(kind) ? "*" : "");

    /// <summary>"From the 50% crossing value", or null for a scale reading.</summary>
    public static string? SourceNote(ReadingCard card, ReadingKind kind)
        => card.Source(kind) == ReadingSource.Crossing ? "From the 50% crossing value" : null;

    /// <summary>The Markdown marker for a crossing value.</summary>
    public const string CrossingMarker = "(c)";

    public const string CrossingFootnote = "(c) = 50% crossing value from the accumulator.";

    /// <summary>A value as written in the Markdown: as shown, plus " (c)" for a crossing value.</summary>
    public static string MarkdownValue(ReadingCard card, ReadingKind kind)
        => FormatValue(card, kind) + (card.Source(kind) == ReadingSource.Crossing ? " " + CrossingMarker : "");

    /// <summary>"Drift-corrected: 10.60 − 3.10 = 7.50", or null when not corrected.</summary>
    public static string? CorrectionNote(ReadingCard card, ReadingKind kind)
        => card.IsCorrected(kind)
            ? $"Drift-corrected: {Format(kind, card.Get(kind))} − {Format(kind, card.Offset(kind))} = {Format(kind, card.Value(kind))}"
            : null;

    public const string CorrectedFootnote = "* drift-corrected: scale reading after lifting the pen was subtracted.";

    /// <summary>The cards as a Markdown table, one row each, numbers right-aligned;
    /// corrected values are marked "*" and crossing values "(c)", each explained
    /// under the table.</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.Append("| # | ID | IAF (gf) | Max (gf) |\n");
        sb.Append("|---|---|--:|--:|\n");
        foreach (var c in _cards)
        {
            var id = c.Id.Length == 0 ? "—" : c.Id.Replace("|", "\\|");
            sb.Append($"| {c.Index} | {id} | {MarkdownValue(c, ReadingKind.Iaf)} | {MarkdownValue(c, ReadingKind.Max)} |\n");
        }
        bool corrected = _cards.Any(c => c.IsCorrected(ReadingKind.Iaf) || c.IsCorrected(ReadingKind.Max));
        bool crossing  = _cards.Any(c => c.Source(ReadingKind.Iaf) == ReadingSource.Crossing || c.Source(ReadingKind.Max) == ReadingSource.Crossing);
        if (corrected || crossing) sb.Append('\n');
        if (corrected) sb.Append(CorrectedFootnote).Append('\n');
        if (crossing)  sb.Append(CrossingFootnote).Append('\n');
        return sb.ToString();
    }

    private void Renumber()
    {
        for (int i = 0; i < _cards.Count; i++) _cards[i].Index = i + 1;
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
        /// <summary>1-based number of the current card.</summary>
        [JsonPropertyName("current")] public int? Current { get; set; }
        [JsonPropertyName("cards")]   public List<ReadingCard>? Cards { get; set; }
        /// <summary>The earlier table format (pen-model name + paired values); read only, to migrate.</summary>
        [JsonPropertyName("rows")]    public List<ReadingCard>? Rows { get; set; }
    }

    /// <summary>Why the last <see cref="Load"/> couldn't read the file (it was
    /// set aside, see there), or null when it loaded fine or there was none.</summary>
    public string? LoadProblem { get; private set; }

    /// <summary>
    /// Loads saved cards. Never throws: a missing file gives an empty log. The
    /// undo history isn't saved. A file in the earlier table format becomes one
    /// card per row, values kept, IDs empty (the old Pen column was the pen
    /// model, not an ID), the last card current.
    /// <para>A file that can't be read or parsed is never overwritten: it is
    /// moved aside as <c>readings.corrupt-yyyyMMdd-HHmmss.json</c> (copied if it
    /// can't be moved) and <see cref="LoadProblem"/> says so. If it can't even be
    /// copied, saving is turned off for this session so it isn't lost.</para>
    /// </summary>
    public static ReadingsLog Load(string? path = null)
    {
        var log = new ReadingsLog();
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return log;
            var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), JsonOptions)
                        ?? throw new JsonException("The file is empty.");

            if (model.Cards is { } cards)
            {
                foreach (var c in cards)
                    if (c is not null) { c.Id ??= ""; log._cards.Add(c); }
            }
            else
            {
                foreach (var r in model.Rows ?? [])
                {
                    if (r is null || r.IsEmpty) continue;
                    r.Id = "";
                    log._cards.Add(r);
                }
            }
            log.Renumber();
            log.Current = model.Cards is not null && model.Current is int i && i >= 1 && i <= log._cards.Count
                ? log._cards[i - 1]
                : log._cards.LastOrDefault();
        }
        catch (Exception ex)
        {
            log.Clear();
            log.SetAsideUnreadable(path, ex);
        }
        return log;
    }

    /// <summary>When saving is off because an unreadable file couldn't be kept.</summary>
    public bool SaveBlocked { get; private set; }

    private void SetAsideUnreadable(string path, Exception ex)
    {
        var dir    = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var backup = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        try
        {
            try   { File.Move(path, backup); }
            catch { File.Copy(path, backup, overwrite: false); }
            LoadProblem = $"Couldn't read the saved readings ({ex.Message}). The file was kept as {Path.GetFileName(backup)}; starting empty.";
        }
        catch
        {
            SaveBlocked = true;
            LoadProblem = $"Couldn't read the saved readings ({ex.Message}), and couldn't back the file up, so readings won't be saved this session: {path}";
        }
    }

    /// <summary>
    /// Saves the cards, crash-safe: writes a temp file in the same folder,
    /// flushes it to disk, then swaps it in for the old file in one step, so a
    /// crash or power cut mid-save leaves either the old file or the new one,
    /// never a half-written one. Returns false (never throws) when the save
    /// failed or saving is off (<see cref="SaveBlocked"/>).
    /// </summary>
    public bool Save(string? path = null)
    {
        if (SaveBlocked) return false;
        path ??= DefaultPath;
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var model = new FileModel { Cards = _cards, Current = Current?.Index };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(model, JsonOptions);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);   // atomic replace on the same volume
            return true;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            return false;
        }
    }
}
