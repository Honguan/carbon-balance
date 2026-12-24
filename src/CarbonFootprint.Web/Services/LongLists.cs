namespace CarbonFootprint.Web.Services;

/// <summary>Shortens lists that repeat the same kind of entry many times.</summary>
public static class LongLists
{
    public const int Limit = 20;

    /// <summary>Keeps the first <see cref="Limit"/> items per key; the last kept item carries how many were left out.</summary>
    public static IEnumerable<(T Item, int Hidden)> FirstOfEach<T, TKey>(this IEnumerable<T> items, Func<T, TKey> key) =>
        items.GroupBy(key).SelectMany(group =>
        {
            var all = group.ToArray();
            return all.Take(Limit).Select((item, index) => (item, index == Limit - 1 ? all.Length - Limit : 0));
        });
}
