using System.Collections.ObjectModel;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Reconciles a freshly fetched news/calendar list into the bound collection
/// incrementally: rows that still exist keep their instance (and therefore
/// expansion state, selection and scroll identity), values are updated in
/// place via <see cref="NewsItem.UpdateFrom"/>/<see cref="CalendarItem.UpdateFrom"/>,
/// and only genuinely new/removed/reordered rows touch the collection.
/// The previous clear-and-rebuild raised one change event per row and forced
/// every ListView container to be regenerated on each periodic refresh.
/// </summary>
public static class NewsfeedMerge {
  public static void MergeNews (ObservableCollection<NewsItem> target, IReadOnlyList<NewsItem> fresh) {
    var existingByKey = new Dictionary<string, NewsItem> (StringComparer.OrdinalIgnoreCase);
    foreach (var item in target) {
      existingByKey.TryAdd (NewsKey (item), item);
    }

    var desired = new List<NewsItem> (fresh.Count);
    foreach (var freshItem in fresh) {
      if (existingByKey.TryGetValue (NewsKey (freshItem), out var existing)) {
        existing.UpdateFrom (freshItem);
        desired.Add (existing);
      }
      else {
        desired.Add (freshItem);
      }
    }

    Reconcile (target, desired);
  }

  public static void MergeCalendar (ObservableCollection<CalendarItem> target, IReadOnlyList<CalendarItem> fresh) {
    var existingByKey = new Dictionary<(DateTimeOffset Scheduled, string Title), CalendarItem> ();
    foreach (var item in target) {
      existingByKey.TryAdd (CalendarKey (item), item);
    }

    var desired = new List<CalendarItem> (fresh.Count);
    foreach (var freshItem in fresh) {
      if (existingByKey.TryGetValue (CalendarKey (freshItem), out var existing)) {
        existing.UpdateFrom (freshItem);
        desired.Add (existing);
      }
      else {
        desired.Add (freshItem);
      }
    }

    Reconcile (target, desired);
  }

  // Same fallback shape as NewsService.KeyOf (source + title) so a linkless
  // fresh item still matches the bound row it replaces instead of duplicating.
  public static string NewsKey (NewsItem item) =>
    !string.IsNullOrWhiteSpace (item.Link) ? item.Link.Trim () : $"title:{item.Source}:{item.Title.Trim ()}";

  private static (DateTimeOffset Scheduled, string Title) CalendarKey (CalendarItem item) =>
    (item.Scheduled, item.Title);

  /// <summary>Removes stale rows, then inserts/moves rows until the order matches <paramref name="desired"/>.</summary>
  private static void Reconcile<T> (ObservableCollection<T> target, List<T> desired) where T : class {
    var desiredSet = new HashSet<T> (desired, ReferenceEqualityComparer.Instance);
    for (var i = target.Count - 1; i >= 0; i--) {
      if (!desiredSet.Contains (target[i])) {
        target.RemoveAt (i);
      }
    }

    for (var i = 0; i < desired.Count; i++) {
      var item = desired[i];
      if (i < target.Count && ReferenceEquals (target[i], item)) continue;

      var existingIndex = IndexOfReference (target, item);
      if (existingIndex >= 0) {
        target.Move (existingIndex, i);
      }
      else {
        target.Insert (i, item);
      }
    }
  }

  private static int IndexOfReference<T> (ObservableCollection<T> target, T item) where T : class {
    for (var i = 0; i < target.Count; i++) {
      if (ReferenceEquals (target[i], item)) return i;
    }
    return -1;
  }
}
