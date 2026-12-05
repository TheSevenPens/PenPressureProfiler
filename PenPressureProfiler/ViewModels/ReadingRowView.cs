using System.ComponentModel;
using PenPressureProfiler.Model;

namespace PenPressureProfiler.ViewModels;

/// <summary>
/// One row of the READINGS table on the iaf / max pages: a display copy of a
/// <see cref="ReadingRow"/>. The window rebuilds the list from the log after
/// each change; the flash and pen-edit flags change in place.
/// </summary>
public sealed class ReadingRowView : INotifyPropertyChanged
{
    public ReadingRowView(ReadingRow row, bool isCurrent)
    {
        Index     = row.Index;
        Pen       = row.Pen;
        IafText      = ReadingsLog.FormatValue(row, ReadingKind.Iaf);
        MaxText      = ReadingsLog.FormatValue(row, ReadingKind.Max);
        IafCorrected = row.IsCorrected(ReadingKind.Iaf);
        MaxCorrected = row.IsCorrected(ReadingKind.Max);
        IafTip       = ReadingsLog.CorrectionNote(row, ReadingKind.Iaf);
        MaxTip       = ReadingsLog.CorrectionNote(row, ReadingKind.Max);
        IsCurrent = isCurrent;
    }

    public int    Index     { get; }
    public string Number    => Index.ToString();
    public string Pen       { get; }
    public string IafText   { get; }
    public string MaxText   { get; }
    /// <summary>Drift-corrected values are drawn in their own colour, with the sum as a tooltip.</summary>
    public bool    IafCorrected { get; }
    public bool    MaxCorrected { get; }
    public string? IafTip       { get; }
    public string? MaxTip       { get; }
    /// <summary>The row the next reading may go in (marked ▸).</summary>
    public bool   IsCurrent { get; }
    public string Marker    => IsCurrent ? "▸" : "";

    private bool _iafFlash;
    /// <summary>Briefly true after an IAF lands in this row.</summary>
    public bool IafFlash { get => _iafFlash; set => Set(ref _iafFlash, value, nameof(IafFlash)); }

    private bool _maxFlash;
    public bool MaxFlash { get => _maxFlash; set => Set(ref _maxFlash, value, nameof(MaxFlash)); }

    private bool _isEditing;
    /// <summary>The Pen cell shows a text box (double-click to edit).</summary>
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value, nameof(IsEditing)); }

    private string _penEdit = "";
    public string PenEdit { get => _penEdit; set => Set(ref _penEdit, value, nameof(PenEdit)); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, string name)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
