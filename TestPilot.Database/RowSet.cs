using SqlSugar;

namespace TestPilot.Database;

/// <summary>以业务键比较同一项目的两版行集。只提交新增、变更和移除的行。</summary>
public sealed class RowSet<T, TKey>(SqlSugarClient db, IEnumerable<T> rows, Func<T, TKey> key)
    where T : class, new() where TKey : notnull
{
    public Dictionary<TKey, T> Existing { get; } = rows.ToDictionary(key);
    private readonly HashSet<TKey> retained = new();

    public bool Put(T row)
    {
        var id = key(row);
        if (!retained.Add(id)) throw new InvalidDataException($"重复的 {typeof(T).Name} 记录。");
        if (!Existing.TryGetValue(id, out var old)) db.Insertable(row).ExecuteCommand();
        else
        {
            if (Equal(old, row)) return false;
            db.Updateable(row).ExecuteCommand();
        }
        return true;
    }

    private static readonly System.Reflection.PropertyInfo[] Columns = typeof(T).GetProperties();

    private static bool Equal(T first, T second) => Columns.All(c =>
        c.GetValue(first) is byte[] x && c.GetValue(second) is byte[] y
            ? x.AsSpan().SequenceEqual(y) : Equals(c.GetValue(first), c.GetValue(second)));

    public bool IsRetained(T row) => retained.Contains(key(row));

    public bool RemoveUnused()
    {
        var removed = false;
        foreach (var item in Existing)
            if (!retained.Contains(item.Key))
            {
                db.Deleteable(item.Value).ExecuteCommand();
                removed = true;
            }
        return removed;
    }
}
