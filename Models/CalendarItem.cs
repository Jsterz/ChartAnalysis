using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ChartAnalysis.Models;

/// <summary>
/// One economic-calendar event (time, country, impact, actual/expected/prior).
/// Clicking expands it to show the full details.
/// </summary>
public sealed class CalendarItem : INotifyPropertyChanged {
  private string _title = "";
  private string _countryDisplay = "";
  private string _impact = "Low";
  private DateTimeOffset _scheduled;
  private string _actual = "";
  private string _forecast = "";
  private string _previous = "";
  private string _revised = "";
  private bool _allDay;
  private bool _isPast;
  private bool _isNext;
  private bool _isFirstOfDay;
  private bool _isExpanded;

  // Cached per (Title, Impact); see NewsItem.IsImportant.
  private bool? _isImportant;

  // First number in a calendar value ("-$0.2B" -> "-0.2" with a B suffix, "3.1%" -> "3.1").
  private static readonly Regex CalendarValuePattern = new (
    @"[+-]?\d[\d,]*(?:\.\d+)?", RegexOptions.Compiled);

  public event PropertyChangedEventHandler? PropertyChanged;

  public string Title {
    get => _title;
    set {
      if (!SetField (ref _title, value, nameof (Title))) return;
      _isImportant = null;
      Raise (nameof (IsImportant));
    }
  }

  public string CountryDisplay {
    get => _countryDisplay;
    set => SetField (ref _countryDisplay, value, nameof (CountryDisplay));
  }

  public string Impact {
    get => _impact;
    set {
      if (!SetField (ref _impact, value, nameof (Impact))) return;
      _isImportant = null;
      Raise (nameof (IsImportant));
    }
  }

  public DateTimeOffset Scheduled {
    get => _scheduled;
    set {
      if (!SetField (ref _scheduled, value, nameof (Scheduled))) return;
      Raise (nameof (DateHeaderText));
      Raise (nameof (TimeText));
      Raise (nameof (DateText));
      Raise (nameof (ScheduledFullText));
      Raise (nameof (DetailTimingText));
    }
  }

  public string Actual {
    get => _actual;
    set {
      if (!SetField (ref _actual, value, nameof (Actual))) return;
      Raise (nameof (ActualDisplay));
      Raise (nameof (HasActual));
      Raise (nameof (ActualBeatsExpected));
      Raise (nameof (ActualMissesExpected));
    }
  }

  public string Forecast {
    get => _forecast;
    set {
      if (!SetField (ref _forecast, value, nameof (Forecast))) return;
      Raise (nameof (ExpectedDisplay));
      Raise (nameof (ActualBeatsExpected));
      Raise (nameof (ActualMissesExpected));
    }
  }

  public string Previous {
    get => _previous;
    set {
      if (!SetField (ref _previous, value, nameof (Previous))) return;
      Raise (nameof (PriorDisplay));
    }
  }

  public string Revised {
    get => _revised;
    set {
      if (!SetField (ref _revised, value, nameof (Revised))) return;
      Raise (nameof (HasRevised));
    }
  }

  public bool AllDay {
    get => _allDay;
    set {
      if (!SetField (ref _allDay, value, nameof (AllDay))) return;
      Raise (nameof (TimeText));
      Raise (nameof (ScheduledFullText));
      Raise (nameof (DetailTimingText));
    }
  }

  public bool IsPast {
    get => _isPast;
    set => SetField (ref _isPast, value, nameof (IsPast));
  }

  /// <summary>Set by the calendar service for the next upcoming shown (important G20) event.</summary>
  public bool IsNext {
    get => _isNext;
    set => SetField (ref _isNext, value, nameof (IsNext));
  }

  /// <summary>True for the first event of its local day (shows the date separator). Set by the service.</summary>
  public bool IsFirstOfDay {
    get => _isFirstOfDay;
    set {
      if (!SetField (ref _isFirstOfDay, value, nameof (IsFirstOfDay))) return;
      Raise (nameof (DateHeaderText));
    }
  }

  /// <summary>Date separator label, e.g. "Wednesday, 10 December 2026 · Today".</summary>
  public string DateHeaderText {
    get {
      var today = DateTimeOffset.Now.Date;
      var suffix = Scheduled.Date == today ? " · Today"
        : Scheduled.Date == today.AddDays (-1) ? " · Yesterday"
        : Scheduled.Date == today.AddDays (1) ? " · Tomorrow"
        : "";
      return $"{Scheduled.ToString ("dddd, d MMMM yyyy", CultureInfo.InvariantCulture)}{suffix}";
    }
  }

  public bool HasRevised => !string.IsNullOrWhiteSpace (Revised);

  // Major-release terms used only when the source provides no impact level
  // (MQL5-only events arrive as "Unknown"): rate decisions, FOMC/central-bank
  // events, inflation (CPI/PCE), jobs data, GDP and retail sales.
  private static readonly Regex ImportantTitlePattern = new (
    @"\b(rate decision|interest rate decision|monetary policy|fomc|federal reserve|central bank|ecb|bank of england|bank of japan|boe|boj|cpi|inflation|pce|nonfarm|payrolls|unemployment|jobless claims|gdp|retail sales)\b",
    RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds (1));

  /// <summary>
  /// True for important events: FXEmpire "High" impact, or an unknown-impact
  /// (MQL5-only) event whose title is a major release.
  /// </summary>
  public bool IsImportant => _isImportant ??= ComputeIsImportant ();

  private bool ComputeIsImportant () =>
    string.Equals (Impact, "High", StringComparison.OrdinalIgnoreCase)
    || (string.Equals (Impact, "Unknown", StringComparison.OrdinalIgnoreCase)
        && ImportantTitlePattern.IsMatch (Title));

  // G20 member countries (plus the EU as Euro Zone/EUR), keyed both by display country
  // name (FXEmpire, e.g. "UNITED STATES", "EURO ZONE") and by currency code (MQL5,
  // e.g. "USD", "EUR", "JPY"). Keys are stored normalized, see NormalizeCountry.
  private static readonly HashSet<string> G20CountryKeys = new (StringComparer.Ordinal) {
    "UNITED STATES", "USA", "US", "UNITED KINGDOM", "UK", "BRITAIN", "GREAT BRITAIN",
    "EURO ZONE", "EUROZONE", "EUROPEAN UNION", "EU",
    "JAPAN", "GERMANY", "FRANCE", "ITALY", "CANADA", "MEXICO", "BRAZIL", "ARGENTINA",
    "CHINA", "INDIA", "INDONESIA", "SOUTH KOREA", "KOREA SOUTH", "SAUDI ARABIA",
    "SOUTH AFRICA", "AUSTRALIA", "RUSSIA", "RUSSIAN FEDERATION", "TURKEY", "TURKIYE",
    "USD", "EUR", "GBP", "JPY", "CAD", "MXN", "BRL", "CNY", "INR", "KRW", "IDR",
    "SAR", "TRY", "ZAR", "AUD",
  };

  /// <summary>True when the event's country is a G20 member (or the Euro Zone).</summary>
  public bool IsG20Country => G20CountryKeys.Contains (NormalizeCountry (CountryDisplay));

  /// <summary>
  /// True for the events the calendar shows: important G20-country events. The calendar
  /// lists only these by default, so shown rows are not highlighted as important.
  /// </summary>
  public bool IsImportantG20 => IsG20Country && IsImportant;

  private static string NormalizeCountry (string? value) {
    if (string.IsNullOrWhiteSpace (value)) return "";
    var upper = value.Trim ().ToUpperInvariant ().Replace (".", "")
      .Replace ('-', ' ').Replace ('_', ' ');
    return string.Join (" ", upper.Split ((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
  }

  /// <summary>Whether the full-info detail area under this event is shown.</summary>
  public bool IsExpanded {
    get => _isExpanded;
    set => SetField (ref _isExpanded, value, nameof (IsExpanded));
  }

  /// <summary>
  /// Copies the feed values from <paramref name="fresh"/> into this instance (including
  /// the service-computed <see cref="IsNext"/>/<see cref="IsFirstOfDay"/> flags), raising
  /// <see cref="PropertyChanged"/> only for values that changed. Expansion state is kept,
  /// so a periodic refresh updates the bound row in place.
  /// </summary>
  public void UpdateFrom (CalendarItem fresh) {
    Title = fresh.Title;
    CountryDisplay = fresh.CountryDisplay;
    Impact = fresh.Impact;
    Scheduled = fresh.Scheduled;
    Actual = fresh.Actual;
    Forecast = fresh.Forecast;
    Previous = fresh.Previous;
    Revised = fresh.Revised;
    AllDay = fresh.AllDay;
    IsPast = fresh.IsPast;
    IsNext = fresh.IsNext;
    IsFirstOfDay = fresh.IsFirstOfDay;
  }

  public string TimeText => AllDay
    ? "All day"
    : Scheduled.ToString ("HH:mm", CultureInfo.InvariantCulture);

  public string DateText => Scheduled.ToString ("ddd MMM d", CultureInfo.InvariantCulture);

  public string ActualDisplay => string.IsNullOrWhiteSpace (Actual) ? "-" : Actual.Trim ();
  public string ExpectedDisplay => string.IsNullOrWhiteSpace (Forecast) ? "-" : Forecast.Trim ();
  public string PriorDisplay => string.IsNullOrWhiteSpace (Previous) ? "-" : Previous.Trim ();

  /// <summary>True once an actual value has been reported for this event.</summary>
  public bool HasActual => !string.IsNullOrWhiteSpace (Actual);

  /// <summary>True when the actual value is numerically above the expected (forecast)
  /// value. Purely directional, as briefed: beat = green, miss = red.</summary>
  public bool ActualBeatsExpected => CompareActualToExpected () > 0;

  /// <summary>True when the actual value is numerically below the expected value.</summary>
  public bool ActualMissesExpected => CompareActualToExpected () < 0;

  // 1 when actual beat expected, -1 when it fell short, 0 when equal or when either
  // side is missing/unparseable (the UI then keeps its neutral colour).
  private int CompareActualToExpected () {
    if (!TryParseCalendarValue (Actual, out var actual)
        || !TryParseCalendarValue (Forecast, out var expected)) return 0;

    var diff = actual - expected;
    var tolerance = Math.Max (1e-9, Math.Abs (actual) * 1e-9);
    return Math.Abs (diff) <= tolerance ? 0 : Math.Sign (diff);
  }

  private static bool TryParseCalendarValue (string? text, out double value) {
    value = 0;
    if (string.IsNullOrWhiteSpace (text)) return false;

    var match = CalendarValuePattern.Match (text);
    if (!match.Success) return false;
    if (!double.TryParse (match.Value.Replace (",", ""), NumberStyles.Float,
          CultureInfo.InvariantCulture, out var number)) return false;

    value = number;

    // An attached K/M/B/T suffix scales the value ("1.2B" == "1200M").
    var end = match.Index + match.Length;
    while (end < text.Length && text[end] == ' ') end++;
    if (end < text.Length) {
      var scale = char.ToUpperInvariant (text[end]) switch {
        'K' => 1e3,
        'M' => 1e6,
        'B' => 1e9,
        'T' => 1e12,
        _ => 1d,
      };
      value *= scale;
    }

    return true;
  }

  public string ScheduledFullText => AllDay
    ? $"{Scheduled.UtcDateTime.ToString ("ddd d MMM yyyy", CultureInfo.InvariantCulture)} · All day"
    : $"{Scheduled.ToString ("ddd d MMM HH:mm", CultureInfo.InvariantCulture)} local";

  /// <summary>e.g. "in 2h 14m" or "27m ago", evaluated when the detail is shown.</summary>
  public string DetailTimingText {
    get {
      if (AllDay) return "All day event";
      var diff = Scheduled - DateTimeOffset.Now;
      if (diff.TotalSeconds >= 0) {
        return diff.TotalHours >= 1
          ? $"in {(int)diff.TotalHours}h {diff.Minutes}m"
          : $"in {(int)diff.TotalMinutes}m {diff.Seconds}s";
      }
      var ago = -diff;
      return ago.TotalHours >= 1
        ? $"{(int)ago.TotalHours}h {ago.Minutes}m ago"
        : $"{(int)ago.TotalMinutes}m ago";
    }
  }

  private bool SetField<T> (ref T field, T value, string propertyName) {
    if (EqualityComparer<T>.Default.Equals (field, value)) return false;
    field = value;
    Raise (propertyName);
    return true;
  }

  private void Raise (string propertyName) =>
    PropertyChanged?.Invoke (this, new PropertyChangedEventArgs (propertyName));
}
