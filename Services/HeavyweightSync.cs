using System.Collections.ObjectModel;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Keeps the bound heavyweight rows in sync without replacing the item list:
/// when the constituents are the same codes in the same order, values are
/// copied into the existing row objects (raising change notifications only
/// for fields that moved), so virtualized containers, scroll position and
/// focus survive a quote refresh. A different index shape rebuilds the
/// collection from clones, so catalog/snapshot entries are never mutated
/// through the bound rows.
/// </summary>
public static class HeavyweightSync {
  public static void Sync (ObservableCollection<IndexConstituent> target, IReadOnlyList<IndexConstituent> source) {
    if (!HasSameShape (target, source)) {
      target.Clear ();
      foreach (var constituent in source) {
        target.Add (constituent.Clone ());
      }
      return;
    }

    for (var i = 0; i < source.Count; i++) {
      target[i].CopyFrom (source[i]);
    }
  }

  /// <summary>Independent copies for an analysis snapshot, frozen at capture time.</summary>
  public static IReadOnlyList<IndexConstituent> SnapshotCopies (IEnumerable<IndexConstituent> source) =>
    source.Select (constituent => constituent.Clone ()).ToArray ();

  private static bool HasSameShape (
    ObservableCollection<IndexConstituent> target, IReadOnlyList<IndexConstituent> source) {
    if (target.Count != source.Count) return false;

    for (var i = 0; i < source.Count; i++) {
      if (!string.Equals (target[i].Code, source[i].Code, StringComparison.Ordinal)
          || !string.Equals (target[i].QuoteSymbol, source[i].QuoteSymbol, StringComparison.Ordinal)) {
        return false;
      }
    }

    return true;
  }
}
