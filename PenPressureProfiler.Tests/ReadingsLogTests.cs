namespace PenPressureProfiler.Tests;

public class ReadingsLogTests
{
    // Cards as "index|id|iaf|max", "-" for an empty slot; values as shown (corrected).
    private static string[] Snap(ReadingsLog log)
        => log.Cards.Select(c => $"{c.Index}|{c.Id}|{S(c.Value(ReadingKind.Iaf))}|{S(c.Value(ReadingKind.Max))}").ToArray();
    private static string S(double? v) => v is { } d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-";

    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"readings-{Guid.NewGuid():N}.json");

    [Fact]
    public void NewCard_adds_an_empty_current_card_at_the_end()
    {
        var log = new ReadingsLog();
        var a = log.NewCard();
        var b = log.NewCard();
        Assert.Equal(new[] { "1||-|-", "2||-|-" }, Snap(log));
        Assert.Same(b, log.Current);
        Assert.Equal(2, b.Index);
        Assert.NotSame(a, b);
    }

    [Fact]
    public void Record_fills_the_current_cards_slots()
    {
        var log = new ReadingsLog();
        log.NewCard();
        Assert.Equal(RecordResult.Recorded, log.Record(ReadingKind.Iaf, 1.254));
        Assert.Equal(RecordResult.Recorded, log.Record(ReadingKind.Max, 412.04));
        Assert.Equal(new[] { "1||1.25|412" }, Snap(log));
    }

    [Fact]
    public void Max_can_come_before_Iaf_on_the_same_card()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.Record(ReadingKind.Max, 300);
        log.Record(ReadingKind.Iaf, 1.5);
        Assert.Equal(new[] { "1||1.5|300" }, Snap(log));
    }

    [Fact]
    public void Record_into_a_filled_slot_is_refused_and_changes_nothing()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.Record(ReadingKind.Iaf, 1.5);
        Assert.Equal(RecordResult.SlotFilled, log.Record(ReadingKind.Iaf, 2.5));
        Assert.Equal(new[] { "1||1.5|-" }, Snap(log));
        log.Undo();                              // the refused record left no undo entry
        Assert.Equal(new[] { "1||-|-" }, Snap(log));
    }

    [Fact]
    public void Record_with_no_cards_creates_one_and_undo_removes_it_again()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.5);
        Assert.Equal(new[] { "1||1.5|-" }, Snap(log));
        Assert.Same(log.Cards[0], log.Current);

        Assert.Equal(ReadingsLog.UndoneKind.Value, log.Undo());
        Assert.Empty(log.Cards);
        Assert.Null(log.Current);
    }

    [Fact]
    public void Select_makes_another_card_current()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.NewCard();
        Assert.True(log.Select(1));
        log.Record(ReadingKind.Max, 300);
        Assert.Equal(new[] { "1||-|300", "2||-|-" }, Snap(log));
        Assert.False(log.Select(3));
        Assert.Same(log.Cards[0], log.Current);
    }

    [Fact]
    public void Undo_order_is_correction_then_value_then_card()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.Record(ReadingKind.Iaf, 10.6);
        log.DriftCorrect(3.1);

        Assert.Equal(ReadingsLog.UndoneKind.Correction, log.Undo());
        Assert.Equal(new[] { "1||10.6|-" }, Snap(log));
        Assert.Equal(ReadingsLog.UndoneKind.Value, log.Undo());
        Assert.Equal(new[] { "1||-|-" }, Snap(log));
        Assert.Equal(ReadingsLog.UndoneKind.Card, log.Undo());
        Assert.Empty(log.Cards);
        Assert.Null(log.Undo());
        Assert.False(log.CanUndo);
    }

    [Fact]
    public void Undoing_a_new_card_goes_back_to_the_previous_current_card()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.NewCard();
        log.NewCard();
        log.Select(1);
        log.NewCard();                            // card 4, current
        log.Undo();
        Assert.Equal(3, log.Cards.Count);
        Assert.Same(log.Cards[0], log.Current);
    }

    [Fact]
    public void Undoing_a_value_makes_its_card_current()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.Record(ReadingKind.Iaf, 1);
        log.NewCard();
        log.Select(2);
        log.Undo();                               // removes card 2 (creation)
        log.Undo();                               // removes the IAF on card 1
        Assert.Same(log.Cards[0], log.Current);
        Assert.Equal(new[] { "1||-|-" }, Snap(log));
    }

    [Fact]
    public void Clear_empties_cards_and_undo()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1);
        log.Clear();
        Assert.Empty(log.Cards);
        Assert.Null(log.Current);
        Assert.False(log.CanUndo);
    }

    [Fact]
    public void SetId_sets_a_cards_inventory_id()
    {
        var log = new ReadingsLog();
        log.NewCard();
        Assert.True(log.SetId(1, "  HUP.0002 "));
        Assert.False(log.SetId(2, "X"));
        Assert.Equal("HUP.0002", log.Cards[0].Id);
    }

    [Fact]
    public void DriftCorrect_subtracts_once_from_the_last_reading()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6);
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(3.1));

        var card = log.Cards[0];
        Assert.Equal(10.6, card.Iaf);             // as recorded
        Assert.Equal(3.1, card.IafOffset);
        Assert.Equal(7.5, card.Value(ReadingKind.Iaf));
        Assert.Equal("Drift-corrected: 10.60 − 3.10 = 7.50", ReadingsLog.CorrectionNote(card, ReadingKind.Iaf));

        Assert.Equal(DriftCorrectResult.AlreadyCorrected, log.DriftCorrect(1.0));
        Assert.Equal(7.5, card.Value(ReadingKind.Iaf));
    }

    [Fact]
    public void DriftCorrect_still_targets_the_last_value_after_a_new_card()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Max, 412.3);
        log.NewCard();
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(2.04));   // Max: offset to 0.1 gf
        Assert.Equal(2.0, log.Cards[0].MaxOffset);
        Assert.Equal(410.3, log.Cards[0].Value(ReadingKind.Max));
    }

    [Fact]
    public void DriftCorrect_with_nothing_recorded_and_negative_results()
    {
        var log = new ReadingsLog();
        log.NewCard();
        Assert.Equal(DriftCorrectResult.NothingToCorrect, log.DriftCorrect(1));
        log.Record(ReadingKind.Iaf, 1.0);
        log.DriftCorrect(3.1);                    // not clamped
        Assert.Equal(-2.1, log.Cards[0].Value(ReadingKind.Iaf));
    }

    [Fact]
    public void After_undoing_a_later_reading_the_corrected_one_stays_corrected()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6);
        log.DriftCorrect(3.1);
        log.Record(ReadingKind.Max, 300);
        log.Undo();
        Assert.Equal(DriftCorrectResult.AlreadyCorrected, log.DriftCorrect(1));
    }

    [Fact]
    public void Markdown_lists_cards_with_ids_dashes_and_the_correction_footnote()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.SetId(1, "HUP.0002");
        log.Record(ReadingKind.Iaf, 10.6);
        log.DriftCorrect(3.1);
        log.Record(ReadingKind.Max, 400);
        log.NewCard();
        log.Record(ReadingKind.Max, 98.76);
        Assert.Equal(
            "| # | ID | IAF (gf) | Max (gf) |\n" +
            "|---|---|--:|--:|\n" +
            "| 1 | HUP.0002 | 7.50* | 400.0 |\n" +
            "| 2 | — | — | 98.8 |\n" +
            "\n" +
            "* drift-corrected: scale reading after lifting the pen was subtracted.\n",
            log.ToMarkdown());
    }

    [Fact]
    public void Markdown_without_corrections_has_no_footnote()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 1.25);
        Assert.Equal(
            "| # | ID | IAF (gf) | Max (gf) |\n" +
            "|---|---|--:|--:|\n" +
            "| 1 | — | 1.25 | — |\n",
            log.ToMarkdown());
    }

    [Fact]
    public void Save_and_Load_round_trip_with_current_card_and_corrections()
    {
        var path = TempPath();
        try
        {
            var log = new ReadingsLog();
            log.NewCard();
            log.SetId(1, "HUP.0002");
            log.Record(ReadingKind.Iaf, 10.6);
            log.DriftCorrect(3.1);
            log.NewCard();
            log.NewCard();
            log.Select(2);
            log.Save(path);

            var back = ReadingsLog.Load(path);
            Assert.Equal(Snap(log), Snap(back));
            Assert.Equal("HUP.0002", back.Cards[0].Id);
            Assert.Equal(10.6, back.Cards[0].Iaf);
            Assert.Equal(3.1, back.Cards[0].IafOffset);
            Assert.Same(back.Cards[1], back.Current);
            Assert.False(back.CanUndo);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_migrates_the_old_table_format()
    {
        var path = TempPath();
        try
        {
            File.WriteAllText(path, """
                { "rows": [
                  { "pen": "Pro Pen 3", "iaf": 10.6, "iafOffset": 3.1, "max": 400, "closed": true },
                  { "pen": "Huion PW550", "iaf": null, "max": 310.5, "closed": false }
                ] }
                """);
            var log = ReadingsLog.Load(path);
            Assert.Equal(new[] { "1||7.5|400", "2||-|310.5" }, Snap(log));
            Assert.True(log.Cards[0].IsCorrected(ReadingKind.Iaf));
            Assert.Same(log.Cards[1], log.Current);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_of_a_missing_file_is_empty_with_no_problem()
    {
        var log = ReadingsLog.Load(TempPath());
        Assert.Empty(log.Cards);
        Assert.Null(log.Current);
        Assert.Null(log.LoadProblem);
    }

    // ── Persistence: temp folder per test ──────────────────────────────────

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"readings-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Every_change_reloads_identically_after_each_save()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "readings.json");
            var log = new ReadingsLog();
            void SavedAndReloads()
            {
                Assert.True(log.Save(path));
                var back = ReadingsLog.Load(path);
                Assert.Equal(Snap(log), Snap(back));
                Assert.Equal(log.Cards.Select(c => c.Id), back.Cards.Select(c => c.Id));
                Assert.Equal(log.Cards.Select(c => (c.Iaf, c.IafOffset, c.Max, c.MaxOffset)),
                             back.Cards.Select(c => (c.Iaf, c.IafOffset, c.Max, c.MaxOffset)));
                Assert.Equal(log.Current?.Index, back.Current?.Index);
            }

            log.NewCard();                      SavedAndReloads();
            log.SetId(1, "HUP.0002");           SavedAndReloads();
            log.Record(ReadingKind.Iaf, 10.6);  SavedAndReloads();
            log.DriftCorrect(3.1);              SavedAndReloads();
            log.Record(ReadingKind.Max, 412.3); SavedAndReloads();
            log.NewCard();                      SavedAndReloads();
            log.Select(1);                      SavedAndReloads();
            log.Undo();                         SavedAndReloads();
            log.Clear();                        SavedAndReloads();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Save_creates_the_folder_and_leaves_no_temp_file()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "sub", "readings.json");
            var log = new ReadingsLog();
            log.Record(ReadingKind.Iaf, 1.25);
            Assert.True(log.Save(path));
            log.Record(ReadingKind.Max, 300);
            Assert.True(log.Save(path));        // replaces the existing file

            Assert.Equal(new[] { "readings.json" }, Directory.GetFiles(Path.Combine(dir, "sub")).Select(Path.GetFileName));
            Assert.Equal(new[] { "1||1.25|300" }, Snap(ReadingsLog.Load(path)));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    public void A_corrupt_file_is_kept_aside_not_overwritten(string content)
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "readings.json");
            File.WriteAllText(path, content);

            var log = ReadingsLog.Load(path);
            Assert.Empty(log.Cards);
            Assert.NotNull(log.LoadProblem);
            Assert.False(log.SaveBlocked);

            var backup = Assert.Single(Directory.GetFiles(dir, "readings.corrupt-*.json"));
            Assert.Equal(content, File.ReadAllText(backup));
            Assert.Contains(Path.GetFileName(backup), log.LoadProblem);
            Assert.False(File.Exists(path));

            // Saving afterwards writes a fresh file; the backup stays.
            log.Record(ReadingKind.Iaf, 2);
            Assert.True(log.Save(path));
            Assert.Equal(content, File.ReadAllText(backup));
            Assert.Equal(new[] { "1||2|-" }, Snap(ReadingsLog.Load(path)));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
