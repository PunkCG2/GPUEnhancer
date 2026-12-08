using System.Collections;
using System.Collections.Specialized;

namespace GpuEnhancer.App.ViewModels;

// A list whose changes are announced through a dispatch callback (the captured synchronization context), so
// that a WPF ItemsControl bound to it always receives CollectionChanged on the UI thread. The list itself is
// guarded by its own lock; readers get a consistent snapshot.
internal sealed class ObservedList<T> : IReadOnlyList<T>, INotifyCollectionChanged where T : class
{
    private readonly List<T> _items = new();
    private readonly Action<Action> _dispatch;

    public ObservedList(Action<Action> dispatch)
    {
        _dispatch = dispatch;
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int Count
    {
        get
        {
            lock (_items)
            {
                return _items.Count;
            }
        }
    }

    public T this[int index]
    {
        get
        {
            lock (_items)
            {
                return _items[index];
            }
        }
    }

    public int IndexOf(T item)
    {
        lock (_items)
        {
            return _items.IndexOf(item);
        }
    }

    public bool Contains(T item) => IndexOf(item) >= 0;

    public void Add(T item)
    {
        int index;
        lock (_items)
        {
            index = _items.Count;
            _items.Add(item);
        }
        Announce(NotifyCollectionChangedAction.Add, item, index);
    }

    public void RemoveAt(int index)
    {
        T item;
        lock (_items)
        {
            item = _items[index];
            _items.RemoveAt(index);
        }
        Announce(NotifyCollectionChangedAction.Remove, item, index);
    }

    public IEnumerator<T> GetEnumerator()
    {
        T[] snapshot;
        lock (_items)
        {
            snapshot = _items.ToArray();
        }
        return ((IEnumerable<T>)snapshot).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Announce(NotifyCollectionChangedAction action, T item, int index)
    {
        var args = new NotifyCollectionChangedEventArgs(action, item, index);
        _dispatch(() => CollectionChanged?.Invoke(this, args));
    }
}
