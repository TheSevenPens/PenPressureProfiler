using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PenPressureProfiler.ViewModels;

namespace PenPressureProfiler;

// READINGS pane on the iaf / max pages: a log of per-pen IAF and max-pressure
// readings taken from the live scale (Model/ReadingsLog). RecordReading,
// NewPenReading, DriftCorrectReading and UndoReading return null on success or a short reason, so
// a remote action can call them later just like the buttons and hotkeys do.
public partial class MainWindow
{
    private readonly ReadingsLog _readings = ReadingsLog.Load();

    /// <summary>The cell to highlight after a recording (row index, kind), until the flash timer clears it.</summary>
    private (int Row, ReadingKind Kind)? _readingFlash;
    private DispatcherTimer? _readingFlashTimer;
    private DispatcherTimer? _readingStatusTimer;

    /// <summary>What a reading records on the page that's showing: IAF on iaf,
    /// Max on max; null on any other page.</summary>
    private ReadingKind? ActiveReadingKind()
    {
        if (_viewMode != "Accumulator" || page_analysis is null || !page_analysis.IsVisible) return null;
        return _accumulatorController.Target == AccumTarget.Iaf ? ReadingKind.Iaf : ReadingKind.Max;
    }

    /// <summary>Records the live scale reading into the READINGS table. Only on
    /// iaf / max and only while the scale is live (same rule as centering the
    /// range on the reading).</summary>
    private string? RecordReading()
    {
        if (ActiveReadingKind() is not { } kind)
            return ReadingsNote("Not on an accumulator page (iaf / max).");
        if (CurrentScaleHealth() != ScaleHealthState.Live)
            return ReadingsNote("Scale not live — not recorded.");

        var row = _readings.Record(kind, _physicalPressure, _metadata.Pen);
        FlashReading(row.Index, kind);
        ReadingsChanged();
        ReadingsNote(null);
        return null;
    }

    /// <summary>Highlights a cell for about a second (applied by RefreshReadingsTable).</summary>
    private void FlashReading(int rowIndex, ReadingKind kind)
    {
        _readingFlash = (rowIndex, kind);
        _readingFlashTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) =>
        {
            _readingFlashTimer!.Stop();
            _readingFlash = null;
            foreach (var v in listBox_readings.ItemsSource as IEnumerable<ReadingRowView> ?? [])
                v.IafFlash = v.MaxFlash = false;   // fades out (BrushTransition)
        });
        _readingFlashTimer.Stop();
        _readingFlashTimer.Start();
    }

    /// <summary>Finishes the current row: the next reading starts a new one.</summary>
    private string? NewPenReading()
    {
        if (!_readings.NewPen())
            return ReadingsNote("Nothing to finish: the next reading already starts a new row.");
        ReadingsChanged();
        ReadingsNote(null);
        return null;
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
        if (last.Row.IsCorrected(last.Kind))
            return ReadingsNote("Already drift-corrected.");
        if (CurrentScaleHealth() != ScaleHealthState.Live)
            return ReadingsNote("Scale not live — not corrected.");

        if (_readings.DriftCorrect(_physicalPressure) != DriftCorrectResult.Applied)
            return ReadingsNote("Already drift-corrected.");
        FlashReading(last.Row.Index, last.Kind);
        ReadingsChanged();
        ReadingsNote(ReadingsLog.CorrectionNote(last.Row, last.Kind));
        return null;
    }

    /// <summary>Undoes the last reading, or the last drift correction.</summary>
    private string? UndoReading()
    {
        if (_readings.Undo() is not { } undone) return ReadingsNote("Nothing to undo.");
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote(undone.WasCorrection ? "Drift correction undone." : null);
        return null;
    }

    private void ClearReadings()
    {
        _readings.Clear();
        _readingFlash = null;
        ReadingsChanged();
        ReadingsNote(null);
    }

    /// <summary>Saves the log and redraws the table.</summary>
    private void ReadingsChanged()
    {
        _readings.Save();
        RefreshReadingsTable();
    }

    private void RefreshReadingsTable()
    {
        if (listBox_readings is null) return;
        var current = _readings.Current;
        var views = _readings.Rows.Select(r =>
        {
            // The marked row is where the next reading may go; a closed row isn't.
            var v = new ReadingRowView(r, ReferenceEquals(r, current) && !r.Closed);
            if (_readingFlash is { } f && f.Row == r.Index)
            {
                v.IafFlash = f.Kind == ReadingKind.Iaf;
                v.MaxFlash = f.Kind == ReadingKind.Max;
            }
            return v;
        }).ToList();
        listBox_readings.ItemsSource = views;
        if (views.Count > 0) listBox_readings.ScrollIntoView(views[^1]);
        btn_readings_undo.IsEnabled  = _readings.CanUndo;
        btn_readings_clear.IsEnabled = _readings.Rows.Count > 0;
    }

    /// <summary>Shows a short note under the table for a few seconds (null
    /// clears it). Returns the text, so failures can return it as their reason.</summary>
    private string? ReadingsNote(string? text)
    {
        if (txt_readings_status is null) return text;
        txt_readings_status.Text = text ?? "";
        _readingStatusTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Normal, (_, _) =>
        {
            _readingStatusTimer!.Stop();
            txt_readings_status.Text = "";
        });
        _readingStatusTimer.Stop();
        if (text is not null) _readingStatusTimer.Start();
        return text;
    }

    // ── Hotkeys (iaf / max): Enter = Record, N = New pen, T = Drift-correct, Ctrl+Z = Undo

    /// <summary>Handles the READINGS hotkeys; false when the key isn't one of
    /// them here. Same guards as Space / Delete (see OnWindowKeyDown).</summary>
    private bool TryReadingsHotkey(KeyEventArgs e)
    {
        Func<string?>? action = (e.Key, e.KeyModifiers) switch
        {
            (Key.Enter, KeyModifiers.None)    => RecordReading,
            (Key.N,     KeyModifiers.None)    => NewPenReading,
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

    private void btn_readings_record_Click(object? sender, RoutedEventArgs e) => RecordReading();
    private void btn_readings_newpen_Click(object? sender, RoutedEventArgs e) => NewPenReading();
    private void btn_readings_undo_Click(object? sender, RoutedEventArgs e)   => UndoReading();
    private void btn_readings_drift_Click(object? sender, RoutedEventArgs e)  => DriftCorrectReading();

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

    // ── Pen cell: double-click to rename ─────────────────────────────────────

    private void readings_pen_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Panel { DataContext: ReadingRowView v } panel) return;
        v.PenEdit   = v.Pen;
        v.IsEditing = true;
        if (panel.Children.OfType<TextBox>().FirstOrDefault() is { } box)
            Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Input);
        e.Handled = true;
    }

    private void readings_pen_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ReadingRowView v }) return;
        if (e.Key == Key.Enter)       { CommitPenEdit(v); e.Handled = true; }
        else if (e.Key == Key.Escape) { v.IsEditing = false; e.Handled = true; }
    }

    private void readings_pen_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ReadingRowView v }) CommitPenEdit(v);
    }

    private void CommitPenEdit(ReadingRowView v)
    {
        if (!v.IsEditing) return;
        v.IsEditing = false;
        if (_readings.SetPen(v.Index, v.PenEdit)) ReadingsChanged();
    }
}
