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

    // ── Crossing-sourced values ────────────────────────────────────────────

    [Fact]
    public void Record_from_crossing_keeps_the_source_and_rounds_by_kind()
    {
        var log = new ReadingsLog();
        Assert.Equal(RecordResult.Recorded, log.Record(ReadingKind.Iaf, 7.4567, ReadingSource.Crossing));
        Assert.Equal(RecordResult.Recorded, log.Record(ReadingKind.Max, 441.66));
        var c = log.Cards[0];
        Assert.Equal(7.46, c.Iaf);
        Assert.Equal(ReadingSource.Crossing, c.Source(ReadingKind.Iaf));
        Assert.Equal(ReadingSource.Scale, c.Source(ReadingKind.Max));
        Assert.Equal("From the 50% crossing value", ReadingsLog.SourceNote(c, ReadingKind.Iaf));
        Assert.Null(ReadingsLog.SourceNote(c, ReadingKind.Max));
    }

    [Fact]
    public void Crossing_record_is_refused_on_a_filled_slot_and_undo_clears_the_source()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 7.5, ReadingSource.Crossing);
        Assert.Equal(RecordResult.SlotFilled, log.Record(ReadingKind.Iaf, 8, ReadingSource.Crossing));
        log.Undo();
        Assert.Empty(log.Cards);

        log.NewCard();
        log.Record(ReadingKind.Iaf, 7.5, ReadingSource.Crossing);
        log.Undo();
        Assert.Null(log.Cards[0].IafSource);
        log.Record(ReadingKind.Iaf, 9);                       // a scale value now
        Assert.Equal(ReadingSource.Scale, log.Cards[0].Source(ReadingKind.Iaf));
    }

    [Fact]
    public void A_crossing_value_can_be_drift_corrected_once()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(3.1));
        Assert.Equal(DriftCorrectResult.AlreadyCorrected, log.DriftCorrect(3.1));
        var c = log.Cards[0];
        Assert.Equal(7.5, c.Value(ReadingKind.Iaf));
        Assert.Equal(ReadingSource.Crossing, c.Source(ReadingKind.Iaf));
    }

    [Fact]
    public void Markdown_marks_crossing_values_with_a_footnote()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
        log.DriftCorrect(3.1);
        log.Record(ReadingKind.Max, 400);
        log.NewCard();
        log.Record(ReadingKind.Iaf, 1.25, ReadingSource.Crossing);
        Assert.Equal(
            "| # | ID | IAF (gf) | Max (gf) |\n" +
            "|---|---|--:|--:|\n" +
            "| 1 | — | 7.50* (c) | 400.0 |\n" +
            "| 2 | — | 1.25 (c) | — |\n" +
            "\n" +
            "* drift-corrected: scale reading after lifting the pen was subtracted.\n" +
            "(c) = 50% crossing value from the accumulator.\n",
            log.ToMarkdown());
    }

    [Fact]
    public void Crossing_source_is_saved_and_older_files_read_as_scale()
    {
        var path = TempPath();
        try
        {
            var log = new ReadingsLog();
            log.Record(ReadingKind.Iaf, 7.5, ReadingSource.Crossing);
            log.Record(ReadingKind.Max, 400);
            log.Save(path);
            var back = ReadingsLog.Load(path);
            Assert.Equal(ReadingSource.Crossing, back.Cards[0].Source(ReadingKind.Iaf));
            Assert.Equal(ReadingSource.Scale, back.Cards[0].Source(ReadingKind.Max));

            File.WriteAllText(path, """{ "current": 1, "cards": [ { "id": "X", "iaf": 2.5 } ] }""");
            Assert.Equal(ReadingSource.Scale, ReadingsLog.Load(path).Cards[0].Source(ReadingKind.Iaf));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RangeOverviewData_crossing_uses_the_filtered_counts_the_chart_draws()
    {
        // Buckets 0–1, 1–2, 2–3: 0%, 40%, 80% over; with Min count 10 the
        // second bucket's 8 "over" samples read as 0.
        var d = new RangeOverviewData("IAF", 0, 30, 0, 3, 1.5, 1,
            Under: [20, 12, 4], Over: [0, 8, 16],
            0, 0, 0, 0, null, null, false, 2, MinCount: 0);
        Assert.Equal(RangeOverviewMath.Crossing50(0, 1, d.Under, d.Over), d.ShownCrossing50());
        var filtered = d with { MinCount = 10 };
        Assert.Equal(RangeOverviewMath.Crossing50(0, 1, filtered.ShownUnder(), filtered.ShownOver()), filtered.ShownCrossing50());
        Assert.NotEqual(d.ShownCrossing50(), filtered.ShownCrossing50());
        Assert.Null((d with { Under = [20, 20, 20], Over = [0, 0, 0] }).ShownCrossing50());
    }

    // ── Duplicate / delete ─────────────────────────────────────────────────

    [Fact]
    public void Duplicate_inserts_a_full_copy_after_the_card_and_makes_it_current()
    {
        var log = new ReadingsLog();
        log.NewCard();
        log.SetId(1, "HUP.0002");
        log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
        log.DriftCorrect(3.1);
        log.NewCard();
        log.Record(ReadingKind.Max, 300);

        var copy = log.Duplicate(1)!;
        Assert.Equal(new[] { "1|HUP.0002|7.5|-", "2|HUP.0002|7.5|-", "3||-|300" }, Snap(log));
        Assert.Same(copy, log.Current);
        Assert.NotSame(log.Cards[0], copy);
        Assert.Equal(3.1, copy.IafOffset);
        Assert.Equal(ReadingSource.Crossing, copy.Source(ReadingKind.Iaf));
        Assert.Null(log.Duplicate(9));

        Assert.Equal(ReadingsLog.UndoneKind.Duplicate, log.Undo());
        Assert.Equal(new[] { "1|HUP.0002|7.5|-", "2||-|300" }, Snap(log));
        Assert.Same(log.Cards[1], log.Current);            // back to the card current before
    }

    [Fact]
    public void Delete_moves_current_to_the_next_card_or_the_previous_when_last()
    {
        var log = new ReadingsLog();
        log.NewCard(); log.NewCard(); log.NewCard();
        log.SetId(1, "A"); log.SetId(2, "B"); log.SetId(3, "C");

        log.Select(2);
        Assert.True(log.Delete(2));
        Assert.Equal(new[] { "1|A|-|-", "2|C|-|-" }, Snap(log));
        Assert.Equal("C", log.Current!.Id);                // the next one

        Assert.True(log.Delete(2));
        Assert.Equal("A", log.Current!.Id);                // was last: the previous one

        log.Select(1);
        log.NewCard();                                     // a new empty card, current
        Assert.True(log.Delete(1));                        // not current: current stays
        Assert.Equal("", log.Current!.Id);
        Assert.False(log.Delete(5));
    }

    [Fact]
    public void Undo_of_delete_restores_the_card_in_place_and_makes_it_current()
    {
        var log = new ReadingsLog();
        log.NewCard(); log.SetId(1, "A");
        log.NewCard(); log.SetId(2, "B");
        log.Record(ReadingKind.Iaf, 2.5);
        log.NewCard(); log.SetId(3, "C");

        log.Delete(2);
        Assert.Equal(ReadingsLog.UndoneKind.Delete, log.Undo());
        Assert.Equal(new[] { "1|A|-|-", "2|B|2.5|-", "3|C|-|-" }, Snap(log));
        Assert.Equal("B", log.Current!.Id);
    }

    [Fact]
    public void Deleting_the_card_of_the_last_reading_leaves_nothing_to_drift_correct()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 2.5);
        log.Delete(1);
        Assert.Equal(DriftCorrectResult.NothingToCorrect, log.DriftCorrect(1));
        log.Undo();                                        // restored
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(1));
    }

    [Fact]
    public void Duplicate_and_delete_are_saved()
    {
        var path = TempPath();
        try
        {
            var log = new ReadingsLog();
            log.NewCard(); log.SetId(1, "A"); log.Record(ReadingKind.Iaf, 1.5);
            log.Duplicate(1);
            log.Delete(1);
            log.Save(path);
            var back = ReadingsLog.Load(path);
            Assert.Equal(new[] { "1|A|1.5|-" }, Snap(back));
            Assert.Same(back.Cards[0], back.Current);
        }
        finally { File.Delete(path); }
    }

    // ── Erase IAF / Max ───────────────────────────────────────────────────

    [Fact]
    public void Erase_empties_the_slot_completely_and_makes_the_card_current()
    {
        var log = new ReadingsLog();
        log.NewCard(); log.SetId(1, "A");
        log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
        log.Record(ReadingKind.Max, 400);
        log.DriftCorrect(3.1);                              // corrects Max
        log.NewCard();                                      // card 2 current

        Assert.True(log.Erase(1, ReadingKind.Max));
        var c = log.Cards[0];
        Assert.Same(c, log.Current);
        Assert.Null(c.Max); Assert.Null(c.MaxOffset); Assert.Null(c.MaxSource);
        Assert.Equal(new[] { "1|A|10.6|-", "2||-|-" }, Snap(log));

        Assert.True(log.Erase(1, ReadingKind.Iaf));
        Assert.Null(c.Iaf); Assert.Null(c.IafSource);
        Assert.Equal(ReadingSource.Scale, c.Source(ReadingKind.Iaf));
        Assert.Equal("A", c.Id);                            // the card and its ID stay
    }

    [Fact]
    public void Erase_refuses_an_empty_slot_or_a_missing_card()
    {
        var log = new ReadingsLog();
        log.NewCard();
        Assert.False(log.Erase(1, ReadingKind.Iaf));
        Assert.False(log.Erase(2, ReadingKind.Iaf));
        Assert.False(log.Erase(0, ReadingKind.Max));
    }

    [Fact]
    public void Undoing_an_erase_restores_value_drift_and_source()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
        log.DriftCorrect(3.1);
        log.NewCard();
        log.Erase(1, ReadingKind.Iaf);

        Assert.Equal(ReadingsLog.UndoneKind.Erase, log.Undo());
        var c = log.Cards[0];
        Assert.Same(c, log.Current);
        Assert.Equal(10.6, c.Iaf);
        Assert.Equal(3.1, c.IafOffset);
        Assert.Equal(ReadingSource.Crossing, c.Source(ReadingKind.Iaf));
        Assert.Equal(7.5, c.Value(ReadingKind.Iaf));
    }

    [Fact]
    public void An_erased_slot_can_be_recorded_again()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
        log.DriftCorrect(3.1);
        log.Erase(1, ReadingKind.Iaf);

        Assert.Equal(RecordResult.Recorded, log.Record(ReadingKind.Iaf, 8.2));
        var c = log.Cards[0];
        Assert.Equal(8.2, c.Value(ReadingKind.Iaf));
        Assert.False(c.IsCorrected(ReadingKind.Iaf));
        Assert.Equal(ReadingSource.Scale, c.Source(ReadingKind.Iaf));
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(0.2));   // a fresh value, correctable once
    }

    [Fact]
    public void Erasing_the_last_reading_leaves_nothing_to_drift_correct()
    {
        var log = new ReadingsLog();
        log.Record(ReadingKind.Iaf, 2.5);
        log.Erase(1, ReadingKind.Iaf);
        Assert.Equal(DriftCorrectResult.NothingToCorrect, log.DriftCorrect(1));
        log.Undo();                                         // restored
        Assert.Equal(DriftCorrectResult.Applied, log.DriftCorrect(1));
    }

    [Fact]
    public void Erase_is_saved()
    {
        var path = TempPath();
        try
        {
            var log = new ReadingsLog();
            log.Record(ReadingKind.Iaf, 10.6, ReadingSource.Crossing);
            log.Record(ReadingKind.Max, 400);
            log.DriftCorrect(3.1);
            log.Erase(1, ReadingKind.Max);
            log.Save(path);
            var back = ReadingsLog.Load(path).Cards[0];
            Assert.Equal(10.6, back.Iaf);
            Assert.Equal(ReadingSource.Crossing, back.Source(ReadingKind.Iaf));
            Assert.Null(back.Max); Assert.Null(back.MaxOffset); Assert.Null(back.MaxSource);
            Assert.DoesNotContain("max", File.ReadAllText(path));    // nothing left of it in the file
        }
        finally { File.Delete(path); }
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
