using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ChartAnalysis.Models;

/// <summary>One short-form headline shown in the news list. Clicking opens it in the article summary card.</summary>
public sealed class NewsItem : INotifyPropertyChanged {
  private string _title = "";
  private string _link = "";
  private string _source = "";
  private string _summary = "";
  private DateTimeOffset _published;
  private bool _isExpanded;

  // IsImportant applies a regex; cache the result per title (invalidated on Title change)
  // instead of re-running it on every binding/filter evaluation.
  private bool? _isImportant;

  public event PropertyChangedEventHandler? PropertyChanged;

  public string Title {
    get => _title;
    set {
      if (!SetField (ref _title, value, nameof (Title))) return;
      _isImportant = null;
      Raise (nameof (IsImportant));
    }
  }

  public string Link {
    get => _link;
    set {
      if (!SetField (ref _link, value, nameof (Link))) return;
      Raise (nameof (HasLink));
    }
  }

  public string Source {
    get => _source;
    set => SetField (ref _source, value, nameof (Source));
  }

  public string Summary {
    get => _summary;
    set => SetField (ref _summary, value, nameof (Summary));
  }

  public DateTimeOffset Published {
    get => _published;
    set {
      if (!SetField (ref _published, value, nameof (Published))) return;
      Raise (nameof (TimeText));
      Raise (nameof (FullTimeText));
    }
  }

  public bool HasLink => !string.IsNullOrWhiteSpace (Link);

  // Market-moving headline terms (monetary policy, key data releases, tariffs,
  // earnings/guidance, sharp market moves, oil/geopolitical supply shocks).
  private static readonly Regex ImportantTitlePattern = new (
    @"\b(fed|federal reserve|fomc|powell|central bank|ecb|bank of england|bank of japan|pboc|interest rates?|rate (?:cut|hike|decision)|inflation|cpi|pce|nonfarm|payrolls|unemployment|jobless claims|gdp|recession|tariffs?|trade war|debt ceiling|government shutdown|earnings|guidance|market crash|stock market crash|plunge|surge|sell-?off|opec|oil prices?|sanctions|ceasefire|missile|airstrike)\b",
    RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds (1));

  /// <summary>True for market-moving headlines (see <see cref="ImportantTitlePattern"/>); the row is highlighted.</summary>
  public bool IsImportant => _isImportant ??= ImportantTitlePattern.IsMatch (Title);

  /// <summary>Legacy inline-expansion state kept for compatibility; headlines now open in the article summary card instead of expanding inline.</summary>
  public bool IsExpanded {
    get => _isExpanded;
    set => SetField (ref _isExpanded, value, nameof (IsExpanded));
  }

  /// <summary>
  /// Copies the feed values from <paramref name="fresh"/> into this instance, raising
  /// <see cref="PropertyChanged"/> only for values that changed. Expansion state is
  /// deliberately kept, so a periodic refresh can update the bound row in place.
  /// </summary>
  public void UpdateFrom (NewsItem fresh) {
    Title = fresh.Title;
    Link = fresh.Link;
    Source = fresh.Source;
    Summary = fresh.Summary;
    Published = fresh.Published;
  }

  /// <summary>e.g. "09:31  Dec 10 · 27m ago" (items are always &lt; 24h old).</summary>
  public string TimeText {
    get {
      var local = Published.ToLocalTime ();
      var ago = DateTimeOffset.Now - Published;
      var relative = ago.TotalMinutes switch {
        < 1 => "just now",
        < 60 => $"{(int)ago.TotalMinutes}m ago",
        _ => $"{(int)ago.TotalHours}h ago",
      };
      return $"{local.ToString ("HH:mm", CultureInfo.InvariantCulture)}  {local.ToString ("MMM d", CultureInfo.InvariantCulture)} · {relative}";
    }
  }

  /// <summary>Full timestamp for the article summary card header.</summary>
  public string FullTimeText =>
    Published.ToLocalTime ().ToString ("dddd, d MMMM yyyy HH:mm (zzz)", CultureInfo.InvariantCulture);

  private bool SetField<T> (ref T field, T value, string propertyName) {
    if (EqualityComparer<T>.Default.Equals (field, value)) return false;
    field = value;
    Raise (propertyName);
    return true;
  }

  private void Raise (string propertyName) =>
    PropertyChanged?.Invoke (this, new PropertyChangedEventArgs (propertyName));
}
