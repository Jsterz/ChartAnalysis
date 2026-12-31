using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace ChartAnalysis.Models;

/// <summary>
/// A single index constituent shown in the heavyweights drawer.
/// Values are updated in place as quotes refresh (see
/// <see cref="Services.HeavyweightSync"/>), so changes raise
/// <see cref="PropertyChanged"/> for the affected bindings instead of
/// rebuilding the whole list.
/// </summary>
public sealed class IndexConstituent : INotifyPropertyChanged
{
    private bool _isIndex;
    private int _rank;
    private string _code = string.Empty;
    private string _name = string.Empty;
    private double _weight;
    private string _quoteSymbol = string.Empty;
    private double? _changePercent;
    private double? _weeklyChangePercent;
    private double? _monthlyChangePercent;
    private IReadOnlyList<double> _trendCloses = Array.Empty<double>();
    private int _trendSlots;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// True for the synthetic index row shown at the top of the heavyweight list.
    /// Such a row shows a star instead of a rank and omits the weight prefix.
    /// </summary>
    public bool IsIndex
    {
        get => _isIndex;
        set
        {
            if (SetField(ref _isIndex, value, nameof(IsIndex)))
            {
                Raise(nameof(RankText));
                Raise(nameof(NameWithWeight));
            }
        }
    }

    public int Rank
    {
        get => _rank;
        set
        {
            if (SetField(ref _rank, value, nameof(Rank)))
            {
                Raise(nameof(RankText));
            }
        }
    }

    /// <summary>Formatted rank, e.g. "1", or a star for the synthetic index row.</summary>
    public string RankText => IsIndex ? "★" : Rank.ToString(CultureInfo.InvariantCulture);

    public string Code
    {
        get => _code;
        set => SetField(ref _code, value, nameof(Code));
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value, nameof(Name)))
            {
                Raise(nameof(NameWithWeight));
            }
        }
    }

    public double Weight
    {
        get => _weight;
        set
        {
            if (SetField(ref _weight, value, nameof(Weight)))
            {
                Raise(nameof(WeightText));
                Raise(nameof(NameWithWeight));
            }
        }
    }

    /// <summary>
    /// Feed symbol used for delayed quotes and daily history, for example
    /// <c>hk00700</c>, <c>usAAPL</c> or <c>sh600519</c>. Empty when the feed does
    /// not cover that market.
    /// </summary>
    public string QuoteSymbol
    {
        get => _quoteSymbol;
        set => SetField(ref _quoteSymbol, value, nameof(QuoteSymbol));
    }

    /// <summary>Formatted index weight, e.g. "8.91%". Empty when the weight is unknown.</summary>
    public string WeightText => Weight > 0
        ? Weight.ToString("0.00", CultureInfo.InvariantCulture) + "%"
        : string.Empty;

    /// <summary>
    /// Name prefixed with its index weight when known, e.g. "8.91% - HSBC Holdings".
    /// The synthetic index row is shown without a weight prefix.
    /// </summary>
    public string NameWithWeight => IsIndex || string.IsNullOrEmpty(WeightText)
        ? Name
        : $"{WeightText} - {Name}";

    public double? ChangePercent
    {
        get => _changePercent;
        set
        {
            if (SetField(ref _changePercent, value, nameof(ChangePercent)))
            {
                Raise(nameof(ChangeText));
                Raise(nameof(ChangeLevel));
            }
        }
    }

    public string ChangeText => ChangePercent is { } value && double.IsFinite(value)
        ? value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%"
        : "-";

    /// <summary>
    /// Bucket used by the drawer colours: strong green at +2% or more, dull green
    /// from 0% to +2%, dull red from -2% to 0%, and strong red at -2% or less.
    /// </summary>
    public string ChangeLevel => ChangePercent is { } value && double.IsFinite(value)
        ? value >= 2
            ? "Up"
            : value >= 0
                ? "UpDull"
                : value > -2 ? "DownDull" : "Down"
        : "None";

    public double? WeeklyChangePercent
    {
        get => _weeklyChangePercent;
        set
        {
            if (SetField(ref _weeklyChangePercent, value, nameof(WeeklyChangePercent)))
            {
                Raise(nameof(WeeklyChangeText));
                Raise(nameof(WeeklyChangeLevel));
            }
        }
    }

    public string WeeklyChangeText => WeeklyChangePercent is { } value && double.IsFinite(value)
        ? value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%"
        : "-";

    public string WeeklyChangeLevel => WeeklyChangePercent is { } value && double.IsFinite(value)
        ? value >= 2
            ? "Up"
            : value >= 0
                ? "UpDull"
                : value > -2 ? "DownDull" : "Down"
        : "None";

    public double? MonthlyChangePercent
    {
        get => _monthlyChangePercent;
        set
        {
            if (SetField(ref _monthlyChangePercent, value, nameof(MonthlyChangePercent)))
            {
                Raise(nameof(MonthlyChangeText));
                Raise(nameof(MonthlyChangeLevel));
            }
        }
    }

    public string MonthlyChangeText => MonthlyChangePercent is { } value && double.IsFinite(value)
        ? value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%"
        : "-";

    public string MonthlyChangeLevel => MonthlyChangePercent is { } value && double.IsFinite(value)
        ? value >= 2
            ? "Up"
            : value >= 0
                ? "UpDull"
                : value > -2 ? "DownDull" : "Down"
        : "None";

    /// <summary>
    /// Recent ascending daily closing prices used to draw the row's sparkline,
    /// oldest first, as supplied by the trend cache. Empty until history loads.
    /// Assigning a null list stores an empty one, and assigning values equal to
    /// the current ones raises nothing, so repeated quote syncs stay quiet.
    /// Assigned lists are stored as defensive copies, so later edits of the
    /// caller's list cannot silently change the trend.
    /// </summary>
    public IReadOnlyList<double> TrendCloses
    {
        get => _trendCloses;
        set
        {
            var closes = value ?? Array.Empty<double>();
            if (ClosesEqual(_trendCloses, closes)) return;
            // Defensive copy: the model never aliases the caller's list, so
            // in-place edits cannot silently change the stored values, and the
            // reference-equality fast path in ClosesEqual cannot swallow a
            // later reassignment of the same (edited) list.
            _trendCloses = closes.ToArray();
            Raise(nameof(TrendCloses));
            Raise(nameof(HasTrend));
        }
    }

    /// <summary>
    /// True when enough closes exist for the sparkline to draw a line (the
    /// control itself still filters non-finite values before rendering).
    /// </summary>
    public bool HasTrend => _trendCloses.Count >= 2;

    /// <summary>
    /// Total number of intraday slots in the full trading session. When greater
    /// than the number of plotted closes, the sparkline fills only the elapsed
    /// part of the day (and renders a single dot right at the open).
    /// </summary>
    public int TrendSlots
    {
        get => _trendSlots;
        set
        {
            if (SetField(ref _trendSlots, value, nameof(TrendSlots)))
            {
                Raise(nameof(HasTrend));
            }
        }
    }

    /// <summary>
    /// Copies display values from <paramref name="source"/> into this instance,
    /// raising <see cref="PropertyChanged"/> only for values that actually
    /// changed. Used to refresh the bound heavyweight rows (and analysis
    /// snapshots) in place.
    /// </summary>
    public void CopyFrom(IndexConstituent source)
    {
        IsIndex = source.IsIndex;
        Rank = source.Rank;
        Code = source.Code;
        Name = source.Name;
        Weight = source.Weight;
        QuoteSymbol = source.QuoteSymbol;
        ChangePercent = source.ChangePercent;
        // Weekly/monthly performance is only copied when the source actually
        // has a value: quote-only projections carry nulls and would otherwise
        // blank already loaded performance on every quote refresh.
        if (source.WeeklyChangePercent is not null)
        {
            WeeklyChangePercent = source.WeeklyChangePercent;
        }
        if (source.MonthlyChangePercent is not null)
        {
            MonthlyChangePercent = source.MonthlyChangePercent;
        }
        // Trend closes are only copied when the source has a usable trend
        // (two or more closes): every current sync source is a quote-only
        // projection with no trend of its own, and overwriting from those
        // would blank the bound row's sparkline on every quote refresh.
        // Clone/snapshot copies that do carry closes still transfer them, and
        // identical values stay quiet because the TrendCloses setter compares
        // values and copies defensively.
        if (source.TrendCloses.Count >= 2 || source.TrendSlots > 0)
        {
            TrendSlots = source.TrendSlots;
            TrendCloses = source.TrendCloses.ToArray();
        }
    }

    /// <summary>An independent copy, so bound rows never mutate catalog/snapshot entries.</summary>
    public IndexConstituent Clone()
    {
        var clone = new IndexConstituent();
        clone.CopyFrom(this);
        return clone;
    }

    private bool SetField<T>(ref T field, T value, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(propertyName);
        return true;
    }

    /// <summary>
    /// Value equality for the trend closes (plain reference equality would make
    /// every defensive <see cref="CopyFrom"/> copy look like a change).
    /// </summary>
    private static bool ClosesEqual(IReadOnlyList<double> left, IReadOnlyList<double> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (!left[i].Equals(right[i])) return false;
        }
        return true;
    }

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
