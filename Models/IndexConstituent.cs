using System.ComponentModel;
using System.Globalization;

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
    private int _rank;
    private string _code = string.Empty;
    private string _name = string.Empty;
    private double _weight;
    private string _quoteSymbol = string.Empty;
    private double? _changePercent;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Rank
    {
        get => _rank;
        set => SetField(ref _rank, value, nameof(Rank));
    }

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

    /// <summary>Name prefixed with its index weight when known, e.g. "8.91% - HSBC Holdings".</summary>
    public string NameWithWeight => string.IsNullOrEmpty(WeightText)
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

    /// <summary>
    /// Copies every display value from <paramref name="source"/> into this instance,
    /// raising <see cref="PropertyChanged"/> only for values that actually changed.
    /// Used to refresh the bound heavyweight rows (and analysis snapshots) in place.
    /// </summary>
    public void CopyFrom(IndexConstituent source)
    {
        Rank = source.Rank;
        Code = source.Code;
        Name = source.Name;
        Weight = source.Weight;
        QuoteSymbol = source.QuoteSymbol;
        ChangePercent = source.ChangePercent;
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

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
