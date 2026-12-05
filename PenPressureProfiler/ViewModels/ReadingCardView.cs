using System.ComponentModel;
using PenPressureProfiler.Model;

namespace PenPressureProfiler.ViewModels;

/// <summary>
/// One reading card in the READINGS pane on the iaf / max pages: a display
/// copy of a <see cref="ReadingCard"/>. The window rebuilds the list from the
/// log after each change; the flash and ID-edit flags change in place.
/// </summary>
public sealed class ReadingCardView : INotifyPropertyChanged
{
    public ReadingCardView(ReadingCard card, bool isCurrent)
    {
        Index        = card.Index;
        Id           = card.Id;
        IafText      = ReadingsLog.FormatValue(card, ReadingKind.Iaf);
        MaxText      = ReadingsLog.FormatValue(card, ReadingKind.Max);
        IafCorrected = card.IsCorrected(ReadingKind.Iaf);
        MaxCorrected = card.IsCorrected(ReadingKind.Max);
        IafCrossing  = card.Source(ReadingKind.Iaf) == ReadingSource.Crossing;
        MaxCrossing  = card.Source(ReadingKind.Max) == ReadingSource.Crossing;
        HasIaf       = card.Iaf is not null;
        HasMax       = card.Max is not null;
        IafTip       = Tip(card, ReadingKind.Iaf);
        MaxTip       = Tip(card, ReadingKind.Max);
        _isCurrent   = isCurrent;
    }

    public int    Index     { get; }
    public string Number    => $"#{Index}";
    /// <summary>The pen's inventory ID (e.g. "HUP.0002"); empty when not entered.</summary>
    public string Id        { get; }
    public string IdText    => Id.Length == 0 ? "—" : Id;
    public string IafText   { get; }
    public string MaxText   { get; }
    /// <summary>Drift-corrected values are drawn in their own colour, with the sum as a tooltip.</summary>
    public bool    IafCorrected { get; }
    public bool    MaxCorrected { get; }
    public string? IafTip       { get; }
    public string? MaxTip       { get; }
    /// <summary>The slot holds a value (enables Erase IAF / Erase Max in the ⋯ menu).</summary>
    public bool    HasIaf       { get; }
    public bool    HasMax       { get; }
    /// <summary>The value came from the 50% crossing (small "c" marker).</summary>
    public bool    IafCrossing  { get; }
    public bool    MaxCrossing  { get; }

    /// <summary>The source and drift-correction notes, one per line, or null.</summary>
    private static string? Tip(ReadingCard card, ReadingKind kind)
    {
        var lines = new[] { ReadingsLog.SourceNote(card, kind), ReadingsLog.CorrectionNote(card, kind) }
            .Where(s => s is not null).ToArray();
        return lines.Length == 0 ? null : string.Join("\n", lines);
    }
    private bool _isCurrent;
    /// <summary>The card readings go in (accent border). Changes in place when
    /// another card is clicked, so a double-click lands on the same card.</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value, nameof(IsCurrent)); }

    private bool _iafFlash;
    /// <summary>Briefly true after an IAF lands on (or is corrected on) this card.</summary>
    public bool IafFlash { get => _iafFlash; set => Set(ref _iafFlash, value, nameof(IafFlash)); }

    private bool _maxFlash;
    public bool MaxFlash { get => _maxFlash; set => Set(ref _maxFlash, value, nameof(MaxFlash)); }

    private bool _isEditing;
    /// <summary>The ID shows a text box (double-click to edit).</summary>
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value, nameof(IsEditing)); }

    private string _idEdit = "";
    public string IdEdit { get => _idEdit; set => Set(ref _idEdit, value, nameof(IdEdit)); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, string name)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
