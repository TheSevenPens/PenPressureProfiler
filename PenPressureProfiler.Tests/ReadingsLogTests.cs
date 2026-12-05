namespace PenPressureProfiler.Tests;

public class ReadingsLogTests
{
    // Rows as "index|pen|iaf|max", "-" for an empty slot.
    private static string[] Snap(ReadingsLog log)
        => log.Rows.Select(r => $"{r.Index}|{r.Pen}|{S(r.Iaf)}|{S(r.Max)}").ToArray();
    private static string S(double? v) => v is { } d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-";

    [Fact]
    public void Iaf_then_Max_pair_into_one_row()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.254, "Pro Pen 3");
        log.Record(ReadingKind.Max, 412.04, "ignored");
        Assert.Equal(new[] { "1|Pro Pen 3|1.25|412" }, Snap(log));
    }

    [Fact]
    public void Iaf_Iaf_makes_two_rows()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.0, "A");
        log.Record(ReadingKind.Iaf, 2.0, "B");
        Assert.Equal(new[] { "1|A|1|-", "2|B|2|-" }, Snap(log));
    }

    [Fact]
    public void Max_Max_makes_two_rows()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Max, 300, "A");
        log.Record(ReadingKind.Max, 310, "A");
        Assert.Equal(new[] { "1|A|-|300", "2|A|-|310" }, Snap(log));
    }

    [Fact]
    public void Max_then_Iaf_starts_a_new_row()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Max, 300, "A");
        log.Record(ReadingKind.Iaf, 1.5, "B");
        Assert.Equal(new[] { "1|A|-|300", "2|B|1.5|-" }, Snap(log));
    }

    [Fact]
    public void NewPen_then_Max_starts_a_new_row()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.5, "A");
        Assert.True(log.NewPen());
        log.Record(ReadingKind.Max, 300, "B");
        Assert.Equal(new[] { "1|A|1.5|-", "2|B|-|300" }, Snap(log));
    }

    [Fact]
    public void NewPen_is_a_noop_without_a_row_or_on_a_closed_row()
    {
        var log = new ReadingsLog();
        Assert.False(log.NewPen());
        log.Record(ReadingKind.Iaf, 1, "A");
        Assert.True(log.NewPen());
        Assert.False(log.NewPen());
        Assert.Single(log.Rows);
    }

    [Fact]
    public void Undo_removes_the_last_value_and_an_emptied_row()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.5, "A");
        log.Record(ReadingKind.Max, 300, "A");
        log.Record(ReadingKind.Iaf, 2.5, "B");

        var u = log.Undo();
        Assert.Equal(ReadingKind.Iaf, u!.Value.Kind);
        Assert.Equal(new[] { "1|A|1.5|300" }, Snap(log));

        log.Undo();
        Assert.Equal(new[] { "1|A|1.5|-" }, Snap(log));
        // The row is current and open again: a Max pairs with it.
        log.Record(ReadingKind.Max, 280, "x");
        Assert.Equal(new[] { "1|A|1.5|280" }, Snap(log));

        log.Undo(); log.Undo();
        Assert.Empty(log.Rows);
        Assert.Null(log.Undo());
        Assert.False(log.CanUndo);
    }

    [Fact]
    public void Undo_keeps_a_row_closed_by_NewPen()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.5, "A");
        log.NewPen();
        log.Record(ReadingKind.Max, 300, "B");
        log.Undo();
        Assert.Single(log.Rows);
        Assert.True(log.Current!.Closed);
        log.Record(ReadingKind.Max, 310, "C");
        Assert.Equal(new[] { "1|A|1.5|-", "2|C|-|310" }, Snap(log));
    }

    [Fact]
    public void Clear_empties_rows_and_undo()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1, "A");
        log.Clear();
        Assert.Empty(log.Rows);
        Assert.False(log.CanUndo);
    }

    [Fact]
    public void Markdown_has_header_alignment_and_dashes_for_empty_slots()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.25, "Pro Pen 3");
        log.Record(ReadingKind.Max, 412, "");
        log.Record(ReadingKind.Max, 98.76, "Pen|X");
        Assert.Equal(
            "| # | Pen | IAF (gf) | Max (gf) |\n" +
            "|---|---|--:|--:|\n" +
            "| 1 | Pro Pen 3 | 1.25 | 412.0 |\n" +
            "| 2 | Pen\\|X | — | 98.8 |\n",
            log.ToMarkdown());
    }

    [Fact]
    public void SetPen_renames_a_row()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1, "A");
        Assert.True(log.SetPen(1, "  B "));
        Assert.False(log.SetPen(2, "C"));
        Assert.Equal("B", log.Rows[0].Pen);
    }

    [Fact]
    public void Save_and_Load_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"readings-{Guid.NewGuid():N}.json");
        try
        {
            var log = new ReadingsLog();
            log.Record(ReadingKind.Iaf, 1.25, "A");
            log.Record(ReadingKind.Max, 400, "A");
            log.Record(ReadingKind.Iaf, 2, "B");
            log.NewPen();
            log.Save(path);

            var back = ReadingsLog.Load(path);
            Assert.Equal(Snap(log), Snap(back));
            Assert.True(back.Current!.Closed);
            Assert.False(back.CanUndo);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DriftCorrect_subtracts_once_from_the_last_reading()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, "A");
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(3.1));

        var row = log.Rows[0];
        Assert.Equal(10.6, row.Iaf);              // as recorded
        Assert.Equal(3.1, row.IafOffset);
        Assert.Equal(7.5, row.Value(ReadingKind.Iaf));
        Assert.True(row.IsCorrected(ReadingKind.Iaf));
        Assert.Equal("Drift-corrected: 10.60 − 3.10 = 7.50", ReadingsLog.CorrectionNote(row, ReadingKind.Iaf));

        // A second correction is refused and changes nothing.
        Assert.Equal(DriftCorrectResult.AlreadyCorrected, log.DriftCorrect(1.0));
        Assert.Equal(7.5, row.Value(ReadingKind.Iaf));
    }

    [Fact]
    public void DriftCorrect_applies_to_the_most_recent_reading_and_rounds_by_kind()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.5, "A");
        log.Record(ReadingKind.Max, 412.3, "A");
        log.DriftCorrect(2.04);                   // Max: offset to 0.1 gf
        var row = log.Rows[0];
        Assert.False(row.IsCorrected(ReadingKind.Iaf));
        Assert.Equal(2.0, row.MaxOffset);
        Assert.Equal(410.3, row.Value(ReadingKind.Max));
    }

    [Fact]
    public void DriftCorrect_with_nothing_recorded_and_negative_results()
    {
        var log = new ReadingsLog();
        Assert.Equal(DriftCorrectResult.NothingToCorrect, log.DriftCorrect(1));
        log.Record(ReadingKind.Iaf, 1.0, "A");
        log.DriftCorrect(3.1);                    // not clamped
        Assert.Equal(-2.1, log.Rows[0].Value(ReadingKind.Iaf));
    }

    [Fact]
    public void Undo_reverts_a_correction_then_removes_the_reading()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, "A");
        log.DriftCorrect(3.1);

        var u = log.Undo();
        Assert.True(u!.Value.WasCorrection);
        Assert.Equal("1|A|10.6|-", Snap(log)[0]);
        Assert.False(log.Rows[0].IsCorrected(ReadingKind.Iaf));
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(0.5));   // correctable again
        Assert.Equal(10.1, log.Rows[0].Value(ReadingKind.Iaf));

        log.Undo(); log.Undo();
        Assert.Empty(log.Rows);
    }

    [Fact]
    public void After_undoing_a_later_reading_the_corrected_one_stays_corrected()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, "A");
        log.DriftCorrect(3.1);
        log.Record(ReadingKind.Max, 300, "A");
        log.Undo();                                // removes the Max
        Assert.Equal(DriftCorrectResult.AlreadyCorrected, log.DriftCorrect(1));
    }

    [Fact]
    public void Markdown_marks_corrected_values_and_adds_a_footnote()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, "A");
        log.DriftCorrect(3.1);
        log.Record(ReadingKind.Max, 400, "A");
        Assert.Equal(
            "| # | Pen | IAF (gf) | Max (gf) |\n" +
            "|---|---|--:|--:|\n" +
            "| 1 | A | 7.50* | 400.0 |\n" +
            "\n" +
            "* drift-corrected: scale reading after lifting the pen was subtracted.\n",
            log.ToMarkdown());
    }

    [Fact]
    public void Corrections_survive_save_and_load_and_old_files_still_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"readings-{Guid.NewGuid():N}.json");
        try
        {
            var log = new ReadingsLog();
            log.Record(ReadingKind.Iaf, 10.6, "A");
            log.DriftCorrect(3.1);
            log.Save(path);

            var back = ReadingsLog.Load(path);
            Assert.Equal(10.6, back.Rows[0].Iaf);
            Assert.Equal(3.1, back.Rows[0].IafOffset);
            Assert.Equal(7.5, back.Rows[0].Value(ReadingKind.Iaf));

            // A file written before drift correction existed.
            File.WriteAllText(path, """{ "rows": [ { "pen": "B", "iaf": 1.25, "max": null, "closed": false } ] }""");
            var old = ReadingsLog.Load(path);
            Assert.Equal(1.25, old.Rows[0].Value(ReadingKind.Iaf));
            Assert.False(old.Rows[0].IsCorrected(ReadingKind.Iaf));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_of_a_missing_or_corrupt_file_is_empty()
    {
        var path = Path.Combine(Path.GetTempPath(), $"readings-{Guid.NewGuid():N}.json");
        Assert.Empty(ReadingsLog.Load(path).Rows);
        try
        {
            File.WriteAllText(path, "{ not json");
            Assert.Empty(ReadingsLog.Load(path).Rows);
        }
        finally { File.Delete(path); }
    }
}
