namespace OpenDreamClient.Rendering;

/// <summary>Something that has to be updated when one of the things it was made from changes</summary>
public abstract class Watcher<TKey> where TKey : notnull {
    internal readonly List<TKey> Keys = new();
}

/// <summary>Finds the watchers of a changed thing</summary>
public sealed class WatchGraph<TKey> where TKey : notnull {
    private readonly Dictionary<TKey, List<Watcher<TKey>>> _watchers = new();
    private readonly Stack<List<Watcher<TKey>>> _pool = new();

    /// <summary>How many things are being watched</summary>
    public int Count => _watchers.Count;

    public void Watch(Watcher<TKey> watcher, TKey key) {
        if (watcher.Keys.Contains(key))
            return;

        watcher.Keys.Add(key);
        if (!_watchers.TryGetValue(key, out var list)) {
            list = _pool.Count > 0 ? _pool.Pop() : new List<Watcher<TKey>>();
            _watchers.Add(key, list);
        }

        list.Add(watcher);
    }

    /// <summary>Stops watching everything</summary>
    public void Forget(Watcher<TKey> watcher) {
        foreach (var key in watcher.Keys) {
            var list = _watchers[key];
            list.Remove(watcher);
            if (list.Count > 0)
                continue;
            _watchers.Remove(key);
            _pool.Push(list);
        }

        watcher.Keys.Clear();
    }

    /// <summary>The watchers of a thing, or null. Don't watch or forget anything while going through them.</summary>
    public IReadOnlyList<Watcher<TKey>>? Of(TKey key) => _watchers.GetValueOrDefault(key);
}
