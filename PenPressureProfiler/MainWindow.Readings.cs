using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PenPressureProfiler.ViewModels;

namespace PenPressureProfiler;

// READINGS pane on the iaf / max pages: a column of reading cards, one per
// pen (an ID over IAF and Max), filled from the live scale (Model/ReadingsLog).
// NewReadingCard, RecordReading (scale / crossing), DriftCorrectReading,
// UndoReading, DuplicateReadingCard and DeleteReadingCard return
// null on success or a short reason, so a remote action can call them later
// just like the buttons and hotkeys do.
public partial class MainWindow
{
    private readonly ReadingsLog _readings = ReadingsLog.Load();

    /// <summary>The value to highlight (card index, kind), until the flash timer clears it.</summary>
    private (int Card, ReadingKind Kind)? _readingFlash;
    private DispatcherTimer? _readingFlashTimer;
    private DispatcherTimer? _readingStatusTimer;
    /// <summary>Set while RefreshReadingsTable syncs the list's selection to the current card.</summary>
    private bool _suppressReadingsSelection;

    /// <summary>What a reading records on the page that's showing: IAF on iaf,
    /// Max on max; null on any other page.</summary>
    private ReadingKind? ActiveReadingKind()
    {
        if (_viewMode != "Accumulator" || page_analysis is null || !page_analysis.IsVisible) return null;
        return _accumulatorController.Target == AccumTarget.Iaf ? ReadingKind.Iaf : ReadingKind.Max;
    }

    private static string KindName(ReadingKind kind) => kind == ReadingKind.Iaf ? "IAF" : "Max";

    /// <summary>Adds an empty card at the bottom and makes it current.</summary>
    private string? NewReadingCard()
    {
        _readings.NewCard();
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote(null);
        return null;
    }

    private string? RecordReading()         => RecordReading(ReadingSource.Scale).Error;
    private string? RecordCrossingReading() => RecordReading(ReadingSource.Crossing).Error;

    /// <summary>The 50% crossing the range overview shows for the visible
    /// iaf / max page (same counts, same Min count filter), or null when it
    /// shows none.</summary>
    private double? CurrentCrossing() => chart_range_overview?.Data?.ShownCrossing50();

    /// <summary>Records into the current card (a card is created if there are
    /// none), on iaf / max only, never over a filled slot. Scale: the live
    /// reading, only while the scale is live (same rule as centering the range
    /// on the reading). Crossing: the range overview's 50% crossing, only when
    /// it shows one (the scale needn't be live). Returns the stored value, or
    /// the reason nothing was recorded.</summary>
    private (string? Error, double? Value, ReadingKind? Kind) RecordReading(ReadingSource source)
    {
        if (ActiveReadingKind() is not { } kind)
            return (ReadingsNote("Not on an accumulator page (iaf / max)."), null, null);
        if (_readings.Current?.Get(kind) is not null)
            return (ReadingsNote($"{KindName(kind)} already recorded on this card — press N for a new card."), null, kind);

        double value;
        if (source == ReadingSource.Crossing)
        {
            if (CurrentCrossing() is not { } cx)
                return (ReadingsNote("No crossing value right now — not recorded."), null, kind);
            value = cx;
        }
        else
        {
            if (CurrentScaleHealth() != ScaleHealthState.Live)
                return (ReadingsNote("Scale not live — not recorded."), null, kind);
            value = _physicalPressure;
        }

        if (_readings.Record(kind, value, source) != RecordResult.Recorded)
            return (ReadingsNote($"{KindName(kind)} already recorded on this card — press N for a new card."), null, kind);
        var card = _readings.Current!;
        FlashReading(card.Index, kind);
        ReadingsChanged();
        ReadingsNote(source == ReadingSource.Crossing
            ? $"Recorded the 50% crossing: {ReadingsLog.Format(kind, card.Get(kind))} gf." : null);
        return (null, card.Get(kind), kind);
    }

    /// <summary>Inserts a copy of card <paramref name="index"/> after it and makes it current.</summary>
    private string? DuplicateReadingCard(int index)
    {
        if (_readings.Duplicate(index) is null) return ReadingsNote("No such card.");
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote($"Card #{index} duplicated — Ctrl+Z to undo.");
        return null;
    }

    /// <summary>Deletes card <paramref name="index"/> (no confirmation: Ctrl+Z brings it back).</summary>
    private string? DeleteReadingCard(int index)
    {
        if (!_readings.Delete(index)) return ReadingsNote("No such card.");
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote($"Card #{index} deleted — Ctrl+Z to undo.");
        return null;
    }

    /// <summary>Empties a card's IAF or Max slot as if never recorded (value,
    /// drift correction, source); Ctrl+Z restores it.</summary>
    private string? EraseReading(int index, ReadingKind kind)
    {
        if (!_readings.Erase(index, kind)) return ReadingsNote($"No {KindName(kind)} on card #{index}.");
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote($"{KindName(kind)} erased from card #{index} — Ctrl+Z to undo.");
        return null;
    }

    /// <summary>Highlights a value for about a second (applied by RefreshReadingsTable).</summary>
    private void FlashReading(int cardIndex, ReadingKind kind)
    {
        _readingFlash = (cardIndex, kind);
        _readingFlashTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) =>
        {
            _readingFlashTimer!.Stop();
            _readingFlash = null;
            foreach (var v in listBox_readings.ItemsSource as IEnumerable<ReadingCardView> ?? [])
                v.IafFlash = v.MaxFlash = false;   // fades out (BrushTransition)
        });
        _readingFlashTimer.Stop();
        _readingFlashTimer.Start();
    }

    /// <summary>Drift correction: subtracts the live scale reading (pen lifted,
    /// scale drifted off zero) from the most recently recorded reading. Once per
    /// reading; Undo reverts it. Only while the scale is live, like Record.</summary>
    private string? DriftCorrectReading()
    {
        if (ActiveReadingKind() is null)
            return ReadingsNote("Not on an accumulator page (iaf / max).");
        if (_readings.LastRecorded is not { } last)
            return ReadingsNote("Nothing to drift-correct.");
        if (last.Card.IsCorrected(last.Kind))
            return ReadingsNote("Already drift-corrected.");
        if (CurrentScaleHealth() != ScaleHealthState.Live)
            return ReadingsNote("Scale not live — not corrected.");

        if (_readings.DriftCorrect(_physicalPressure) != DriftCorrectResult.Applied)
            return ReadingsNote("Already drift-corrected.");
        FlashReading(last.Card.Index, last.Kind);
        ReadingsChanged();
        ReadingsNote(ReadingsLog.CorrectionNote(last.Card, last.Kind));
        return null;
    }

    /// <summary>Undoes the last drift correction, reading or new card.</summary>
    private string? UndoReading()
    {
        if (_readings.Undo() is not { } undone) return ReadingsNote("Nothing to undo.");
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote(undone switch
        {
            ReadingsLog.UndoneKind.Correction => "Drift correction undone.",
            ReadingsLog.UndoneKind.Card       => "New card undone.",
            ReadingsLog.UndoneKind.Duplicate  => "Duplicate undone.",
            ReadingsLog.UndoneKind.Delete     => "Deleted card restored.",
            ReadingsLog.UndoneKind.Erase      => "Erased value restored.",
            _                                 => null,
        });
        return null;
    }

    private void ClearReadings()
    {
        _readings.Clear();
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote(null);
    }

    /// <summary>Saves the cards to disk right away (synchronously, crash-safe;
    /// see ReadingsLog.Save) and redraws the list. Every change goes through here.</summary>
    private void ReadingsChanged()
    {
        SaveReadings();
        RefreshReadingsTable();
    }

    /// <summary>Writes readings.json now; a failure is shown in the pane and
    /// stays there until a later save works.</summary>
    private void SaveReadings()
    {
        if (_readings.Save())
        {
            if (_readingsStickyNote is not null) { _readingsStickyNote = null; ReadingsNote(null); }
            return;
        }
        _readingsStickyNote = _readings.SaveBlocked
            ? _readings.LoadProblem
            : $"Couldn't save readings to {ReadingsLog.DefaultPath}. They're kept in the app, but won't survive a restart until a save works.";
        ReadingsNote(null);
    }

    /// <summary>Called once at startup: shows the cards, and any problem reading
    /// the saved file (shown until the next successful save).</summary>
    private void InitReadings()
    {
        RefreshReadingsTable();
        _readingsStickyNote = _readings.LoadProblem;
        ReadingsNote(null);
    }

    private void RefreshReadingsTable()
    {
        if (listBox_readings is null) return;
        var current = _readings.Current;
        ReadingCardView? currentView = null;
        var views = _readings.Cards.Select(c =>
        {
            var v = new ReadingCardView(c, ReferenceEquals(c, current));
            if (_readingFlash is { } f && f.Card == c.Index)
            {
                v.IafFlash = f.Kind == ReadingKind.Iaf;
                v.MaxFlash = f.Kind == ReadingKind.Max;
            }
            if (v.IsCurrent) currentView = v;
            return v;
        }).ToList();

        _suppressReadingsSelection = true;
        listBox_readings.ItemsSource  = views;
        listBox_readings.SelectedItem = currentView;
        _suppressReadingsSelection = false;
        if (currentView is not null) listBox_readings.ScrollIntoView(currentView);

        btn_readings_undo.IsEnabled  = _readings.CanUndo;
        btn_readings_clear.IsEnabled = _readings.Cards.Count > 0;
    }

    /// <summary>Clicking a card (or arrowing to it) makes it the current card.</summary>
    private void listBox_readings_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressReadingsSelection) return;
        if (listBox_readings.SelectedItem is not ReadingCardView v)
        {
            // Never leave no card selected while there is a current one.
            if (_readings.Current is not null) RefreshReadingsTable();
            return;
        }
        if (v.IsCurrent || !_readings.Select(v.Index)) return;
        // Update in place (no rebuild), so a double-click on the ID still lands.
        foreach (var other in listBox_readings.ItemsSource as IEnumerable<ReadingCardView> ?? [])
            other.IsCurrent = ReferenceEquals(other, v);
        SaveReadings();   // the current card is saved, so it survives a restart
    }

    /// <summary>A save / load problem: shown whenever no short note is.</summary>
    private string? _readingsStickyNote;

    /// <summary>Shows a short note under the cards for a few seconds (null
    /// clears it, back to any save / load problem). Returns the text, so
    /// failures can return it as their reason.</summary>
    private string? ReadingsNote(string? text)
    {
        if (txt_readings_status is null) return text;
        txt_readings_status.Text = text ?? _readingsStickyNote ?? "";
        _readingStatusTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Normal, (_, _) =>
        {
            _readingStatusTimer!.Stop();
            txt_readings_status.Text = _readingsStickyNote ?? "";
        });
        _readingStatusTimer.Stop();
        if (text is not null) _readingStatusTimer.Start();
        return text;
    }

    // ── Hotkeys (iaf / max): Enter = Record, Shift+Enter = Record crossing,
    //    N = New card, T = Drift-correct, Ctrl+Z = Undo

    /// <summary>Handles the READINGS hotkeys; false when the key isn't one of
    /// them here. Same guards as Space / Delete (see OnWindowKeyDown).</summary>
    private bool TryReadingsHotkey(KeyEventArgs e)
    {
        Func<string?>? action = (e.Key, e.KeyModifiers) switch
        {
            (Key.Enter, KeyModifiers.None)    => RecordReading,
            (Key.Enter, KeyModifiers.Shift)   => RecordCrossingReading,
            (Key.N,     KeyModifiers.None)    => NewReadingCard,
            (Key.T,     KeyModifiers.None)    => DriftCorrectReading,
            (Key.Z,     KeyModifiers.Control) => UndoReading,
            _ => null,
        };
        if (action is null || ActiveReadingKind() is null || IsKeyboardEntryFocused()) return false;

        e.Handled = true;
        if (_hotkeyHeld == e.Key) return true;   // auto-repeat while held
        _hotkeyHeld = e.Key;
        action();
        return true;
    }

    // ── Buttons ──────────────────────────────────────────────────────────────

    private void btn_readings_newcard_Click(object? sender, RoutedEventArgs e) => NewReadingCard();
    private void btn_readings_record_Click(object? sender, RoutedEventArgs e)  => RecordReading();
    private void btn_readings_record_crossing_Click(object? sender, RoutedEventArgs e) => RecordCrossingReading();

    // ── Card ⋯ menu ──────────────────────────────────────────────────────────

    /// <summary>The card whose ⋯ menu is open (the menu items act on it).</summary>
    private int? _readingsMenuCard;

    /// <summary>Opening a card's menu also makes that card current (as a click on it would).</summary>
    private void readings_card_menu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ReadingCardView v }) return;
        _readingsMenuCard = v.Index;
        if (!v.IsCurrent && _readings.Select(v.Index))
        {
            foreach (var other in listBox_readings.ItemsSource as IEnumerable<ReadingCardView> ?? [])
                other.IsCurrent = ReferenceEquals(other, v);
            _suppressReadingsSelection = true;
            listBox_readings.SelectedItem = v;
            _suppressReadingsSelection = false;
            SaveReadings();
        }
    }

    private void readings_card_duplicate_Click(object? sender, RoutedEventArgs e)
    {
        if (_readingsMenuCard is { } i) DuplicateReadingCard(i);
        _readingsMenuCard = null;
    }

    private void readings_card_delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_readingsMenuCard is { } i) DeleteReadingCard(i);
        _readingsMenuCard = null;
    }

    private void readings_card_erase_iaf_Click(object? sender, RoutedEventArgs e)
    {
        if (_readingsMenuCard is { } i) EraseReading(i, ReadingKind.Iaf);
        _readingsMenuCard = null;
    }

    private void readings_card_erase_max_Click(object? sender, RoutedEventArgs e)
    {
        if (_readingsMenuCard is { } i) EraseReading(i, ReadingKind.Max);
        _readingsMenuCard = null;
    }

    private void btn_readings_drift_Click(object? sender, RoutedEventArgs e)   => DriftCorrectReading();
    private void btn_readings_undo_Click(object? sender, RoutedEventArgs e)    => UndoReading();

    private async void btn_readings_copy_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(_readings.ToMarkdown());
        ReadingsNote("Copied as a Markdown table.");
    }

    private void btn_readings_clear_confirm_Click(object? sender, RoutedEventArgs e)
    {
        btn_readings_clear.Flyout?.Hide();
        ClearReadings();
    }

    // ── Card ID: double-click to edit ────────────────────────────────────────

    private void readings_id_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Panel { DataContext: ReadingCardView v } panel) return;
        v.IdEdit    = v.Id;
        v.IsEditing = true;
        if (panel.Children.OfType<TextBox>().FirstOrDefault() is { } box)
            Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Input);
        e.Handled = true;
    }

    private void readings_id_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ReadingCardView v }) return;
        if (e.Key == Key.Enter)       { CommitIdEdit(v); e.Handled = true; }
        else if (e.Key == Key.Escape) { v.IsEditing = false; e.Handled = true; }
    }

    private void readings_id_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ReadingCardView v }) CommitIdEdit(v);
    }

    private void CommitIdEdit(ReadingCardView v)
    {
        if (!v.IsEditing) return;
        v.IsEditing = false;
        if (_readings.SetId(v.Index, v.IdEdit)) ReadingsChanged();
    }
}
