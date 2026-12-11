namespace Livestream.Monitor.Direct2D.Widgets;

/// <summary>A value for each index, such as each row's id or action, each made once when first asked for.</summary>
internal sealed class IndexedValues<T>(Func<int, T> create)
{
    private readonly List<T> values = [];

    public T this[int index]
    {
        get
        {
            for (var i = values.Count; i <= index; i++) values.Add(create(i));
            return values[index];
        }
    }
}
