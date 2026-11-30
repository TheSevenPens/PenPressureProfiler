using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PenPressureProfiler.Sessions;

namespace PenPressureProfiler.Views;

/// <summary>
/// TEMPORARY diagnostic: sends candidate tare/zero/print commands to the scale
/// so we can discover whether it accepts any input over serial (the manufacturer
/// documents none). Non-modal; readings are pushed in from <c>MainWindow</c> via
/// <see cref="FeedReading"/>, raw lines arrive through
/// <see cref="ScaleSessionManager.RawLineReceived"/>.
/// </summary>
public partial class ScaleProbeWindow : Window
{
    private const int MaxReceivedLines = 40;
    private const int MaxSentLines     = 200;

    // 0x54 ("T") and 0x5A ("Z") with no terminator are the bare "T" / "Z" rows.
    private static readonly byte[][] Candidates =
    [
        "T"u8.ToArray(),
        "T\r"u8.ToArray(),
        "T\n"u8.ToArray(),
        "T\r\n"u8.ToArray(),
        "t\r\n"u8.ToArray(),
        "Z"u8.ToArray(),
        "Z\r"u8.ToArray(),
        "Z\r\n"u8.ToArray(),
        "TARE\r\n"u8.ToArray(),
        "TAR\r\n"u8.ToArray(),
        "R\r\n"u8.ToArray(),
        "Q\r\n"u8.ToArray(),
        "P\r\n"u8.ToArray(),
        "PRT\r\n"u8.ToArray(),
        "SI\r\n"u8.ToArray(),
        "S\r\n"u8.ToArray(),
        [0x1B, 0x54],   // ESC T
        [0x1B, 0x50],   // ESC P
    ];

    private readonly ScaleSessionManager? _scale;   // null only in the designer
    private readonly DispatcherTimer     _stateTimer;
    private readonly List<Button>        _sendButtons = [];
    private readonly LinkedList<string>  _received = new();
    private readonly LinkedList<string>  _sent     = new();
    private bool _wasOpen;

    // Designer support.
    public ScaleProbeWindow() : this(null) { }

    public ScaleProbeWindow(ScaleSessionManager? scale)
    {
        InitializeComponent();
        _scale = scale;

        BuildCandidateRows();

        if (_scale is not null)
            _scale.RawLineReceived += OnRawLine;

        _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _stateTimer.Tick += (_, _) => UpdatePortState();
        _stateTimer.Start();
        UpdatePortState();

        Closed += (_, _) =>
        {
            _stateTimer.Stop();
            if (_scale is not null) _scale.RawLineReceived -= OnRawLine;
        };
    }

    // ── Live feed (UI thread) ────────────────────────────────────────────────

    public void FeedReading(string formatted)
        => txt_reading.Text = $"{formatted} gf";

    private void OnRawLine(string line)
    {
        _received.AddFirst($"{Stamp()}  {Display(Encoding.Latin1.GetBytes(line))}");
        while (_received.Count > MaxReceivedLines) _received.RemoveLast();
        txt_received.Text = string.Join(Environment.NewLine, _received);
    }

    // ── Port state ───────────────────────────────────────────────────────────

    private void UpdatePortState()
    {
        bool open = _scale?.IsPortOpen == true;
        txt_hint.IsVisible = !open;
        foreach (var b in _sendButtons) b.IsEnabled = open;
        btn_custom_send.IsEnabled = open;
        chk_dtr.IsEnabled = open;
        chk_rts.IsEnabled = open;

        // A freshly opened port starts with DTR/RTS off; re-apply the checkboxes.
        if (open && !_wasOpen)
        {
            if (chk_dtr.IsChecked == true) _scale!.SetDtr(true);
            if (chk_rts.IsChecked == true) _scale!.SetRts(true);
        }
        _wasOpen = open;
    }

    private void chk_dtr_Changed(object? sender, RoutedEventArgs e)
    {
        bool on = chk_dtr.IsChecked == true;
        _scale?.SetDtr(on);
        LogSent($"DTR {(on ? "ON" : "OFF")}");
    }

    private void chk_rts_Changed(object? sender, RoutedEventArgs e)
    {
        bool on = chk_rts.IsChecked == true;
        _scale?.SetRts(on);
        LogSent($"RTS {(on ? "ON" : "OFF")}");
    }

    // ── Sending ──────────────────────────────────────────────────────────────

    private void BuildCandidateRows()
    {
        foreach (var bytes in Candidates)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };

            var label = new TextBlock
            {
                Text = Display(bytes),
                FontFamily = new FontFamily("Consolas,Menlo,monospace"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var hex = new TextBlock
            {
                Text = Hex(bytes),
                Opacity = 0.6,
                FontSize = 11,
                Margin = new Avalonia.Thickness(8, 0),
                FontFamily = new FontFamily("Consolas,Menlo,monospace"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var btn = new Button { Content = "Send", MinWidth = 64, Padding = new Avalonia.Thickness(8, 2) };
            btn.Click += (_, _) => Send(bytes);

            Grid.SetColumn(label, 0);
            Grid.SetColumn(hex, 1);
            Grid.SetColumn(btn, 2);
            row.Children.Add(label);
            row.Children.Add(hex);
            row.Children.Add(btn);

            _sendButtons.Add(btn);
            panel_candidates.Children.Add(row);
        }
    }

    private void btn_custom_send_Click(object? sender, RoutedEventArgs e) => SendCustom();

    private void txt_custom_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SendCustom(); e.Handled = true; }
    }

    private void SendCustom()
    {
        if (!TryParseEscapes(txt_custom.Text ?? "", out var bytes, out var error))
        {
            LogSent($"(not sent: {error})");
            return;
        }
        if (bytes.Length == 0) return;
        Send(bytes);
    }

    private void Send(byte[] bytes)
    {
        if (_scale?.IsPortOpen != true)
        {
            LogSent("(not sent: scale not running)");
            return;
        }
        _scale.SendRaw(bytes);
        LogSent($"{Display(bytes),-18} [{Hex(bytes)}]");
    }

    private void LogSent(string text)
    {
        _sent.AddFirst($"{Stamp()}  {text}");
        while (_sent.Count > MaxSentLines) _sent.RemoveLast();
        txt_sent.Text = string.Join(Environment.NewLine, _sent);
    }

    // ── Formatting / parsing ─────────────────────────────────────────────────

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    /// <summary>Readable form, e.g. <c>T⏎ (CR LF)</c>, <c>&lt;ESC&gt;T</c>.</summary>
    internal static string Display(byte[] bytes)
    {
        var sb = new StringBuilder();
        int end = bytes.Length;
        string suffix = "";
        if (end >= 2 && bytes[end - 2] == 0x0D && bytes[end - 1] == 0x0A) { end -= 2; suffix = "⏎ (CR LF)"; }
        else if (end >= 1 && bytes[end - 1] == 0x0D)                      { end -= 1; suffix = "⏎ (CR)"; }
        else if (end >= 1 && bytes[end - 1] == 0x0A)                      { end -= 1; suffix = "⏎ (LF)"; }

        for (int i = 0; i < end; i++)
        {
            byte b = bytes[i];
            sb.Append(b switch
            {
                0x1B => "<ESC>",
                0x0D => "<CR>",
                0x0A => "<LF>",
                0x09 => "<TAB>",
                >= 0x20 and < 0x7F => ((char)b).ToString(),
                _ => $"<x{b:X2}>",
            });
        }
        if (suffix.Length == 0) suffix = " (no terminator)";
        return sb.Append(suffix).ToString();
    }

    private static string Hex(byte[] bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));

    /// <summary>Parses text with <c>\r \n \t \\ \xNN</c> escapes into bytes.</summary>
    internal static bool TryParseEscapes(string text, out byte[] bytes, out string error)
    {
        var list = new List<byte>();
        error = "";
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '\\')
            {
                if (c > 0xFF) { bytes = []; error = $"non-byte character '{c}'"; return false; }
                list.Add((byte)c);
                continue;
            }
            if (i + 1 >= text.Length) { bytes = []; error = "trailing backslash"; return false; }
            char n = text[++i];
            switch (n)
            {
                case 'r':  list.Add(0x0D); break;
                case 'n':  list.Add(0x0A); break;
                case 't':  list.Add(0x09); break;
                case '\\': list.Add((byte)'\\'); break;
                case 'x':
                case 'X':
                    if (text.Length - i - 1 < 2 ||
                        !byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber,
                                       CultureInfo.InvariantCulture, out var hb))
                    {
                        bytes = []; error = "\\x needs two hex digits"; return false;
                    }
                    list.Add(hb);
                    i += 2;
                    break;
                default:
                    bytes = []; error = $"unknown escape \\{n}"; return false;
            }
        }
        bytes = [.. list];
        return true;
    }
}
