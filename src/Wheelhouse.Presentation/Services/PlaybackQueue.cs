namespace Wheelhouse.Presentation.Services;

/// <summary>
/// What plays next. Two parts, like Up Next in iTunes/Music:
/// - songs the person queued explicitly (Play Next / Add to Up Next), which always come first;
/// - the "context": the list playback was started from (an album, a playlist, the library), shuffled or not.
/// </summary>
public sealed class PlaybackQueue
{
    private List<long> _context = new();
    private List<long> _order = new();
    private int _pos = -1;
    private readonly List<long> _userQueue = new();
    private readonly Stack<long> _history = new();
    private readonly Random _random;
    private bool _shuffle;

    public PlaybackQueue(Random? random = null) => _random = random ?? new Random();

    public event EventHandler? Changed;

    public long Current { get; private set; }

    public string ContextName { get; private set; } = "";

    public RepeatMode Repeat { get; set; }

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (_shuffle == value) return;
            _shuffle = value;
            RebuildOrder();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsEmpty => Current == 0 && _userQueue.Count == 0 && _order.Count == 0;

    /// <summary>Starts playing from a list (e.g. double-clicking a song plays it and then the rest of the list).</summary>
    public void Start(IReadOnlyList<long> ids, int startIndex, string contextName)
    {
        _context = ids.ToList();
        ContextName = contextName;
        _history.Clear();
        if (_context.Count == 0)
        {
            Current = 0;
            _order = new List<long>();
            _pos = -1;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        startIndex = Math.Clamp(startIndex, 0, _context.Count - 1);
        Current = _context[startIndex];
        _pos = startIndex;
        RebuildOrder();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The song that would play after the current one, without moving. Used to pre-load for gapless playback.</summary>
    public long PeekNext()
    {
        if (Current == 0) return 0;
        if (Repeat == RepeatMode.One) return Current;
        if (_userQueue.Count > 0) return _userQueue[0];
        if (_pos + 1 < _order.Count) return _order[_pos + 1];
        if (Repeat == RepeatMode.All && _order.Count > 0) return _order[0];
        return 0;
    }

    /// <summary>Moves to the next song. <paramref name="userInitiated"/> (the Next button) skips past Repeat One.</summary>
    public long MoveNext(bool userInitiated = false)
    {
        if (Current == 0) return 0;
        if (Repeat == RepeatMode.One && !userInitiated) return Current;

        long next;
        if (_userQueue.Count > 0)
        {
            next = _userQueue[0];
            _userQueue.RemoveAt(0);
        }
        else if (_pos + 1 < _order.Count)
        {
            next = _order[++_pos];
        }
        else if (Repeat != RepeatMode.Off && _order.Count > 0)
        {
            if (_shuffle) ShuffleAll();
            _pos = 0;
            next = _order[0];
        }
        else
        {
            return 0;
        }

        _history.Push(Current);
        Current = next;
        Changed?.Invoke(this, EventArgs.Empty);
        return next;
    }

    public long MovePrevious()
    {
        if (_history.Count > 0)
        {
            var prev = _history.Pop();
            var idx = _order.IndexOf(prev);
            if (idx >= 0) _pos = idx;
            Current = prev;
            Changed?.Invoke(this, EventArgs.Empty);
            return prev;
        }
        if (_pos > 0)
        {
            Current = _order[--_pos];
            Changed?.Invoke(this, EventArgs.Empty);
            return Current;
        }
        return 0;
    }

    /// <summary>Called when the player has already moved on by itself (gapless hand-over). Keeps the queue in step.</summary>
    public void SyncTo(long trackId)
    {
        if (trackId == Current) return;
        if (PeekNext() == trackId)
        {
            MoveNext();
            return;
        }
        _history.Push(Current);
        Current = trackId;
        var idx = _order.IndexOf(trackId);
        if (idx >= 0) _pos = idx;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void PlayNext(IEnumerable<long> ids)
    {
        _userQueue.InsertRange(0, ids);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void AddToUpNext(IEnumerable<long> ids)
    {
        _userQueue.AddRange(ids);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Upcoming songs in play order: queued songs first, then the rest of the context.</summary>
    public IReadOnlyList<(long id, bool queued)> Upcoming(int max = 200)
    {
        var list = new List<(long, bool)>(Math.Min(max, _userQueue.Count + _order.Count));
        foreach (var id in _userQueue)
        {
            if (list.Count >= max) return list;
            list.Add((id, true));
        }
        for (var i = _pos + 1; i < _order.Count && list.Count < max; i++) list.Add((_order[i], false));
        return list;
    }

    public void RemoveUpcomingAt(int index)
    {
        if (index < 0) return;
        if (index < _userQueue.Count)
        {
            _userQueue.RemoveAt(index);
        }
        else
        {
            var i = _pos + 1 + (index - _userQueue.Count);
            if (i < _order.Count) _order.RemoveAt(i);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reorders Up Next. The whole upcoming list becomes explicitly queued so the new order sticks.</summary>
    public void MoveUpcoming(int from, int to)
    {
        var upcoming = Upcoming(int.MaxValue).Select(x => x.id).ToList();
        if (from < 0 || from >= upcoming.Count) return;
        to = Math.Clamp(to, 0, upcoming.Count - 1);
        var item = upcoming[from];
        upcoming.RemoveAt(from);
        upcoming.Insert(to, item);
        _userQueue.Clear();
        _userQueue.AddRange(upcoming);
        if (_pos + 1 < _order.Count) _order.RemoveRange(_pos + 1, _order.Count - _pos - 1);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ClearUpcoming()
    {
        _userQueue.Clear();
        if (_pos + 1 < _order.Count) _order.RemoveRange(_pos + 1, _order.Count - _pos - 1);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        Current = 0;
        _userQueue.Clear();
        _order.Clear();
        _context.Clear();
        _history.Clear();
        _pos = -1;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveTracks(IReadOnlySet<long> ids)
    {
        _userQueue.RemoveAll(ids.Contains);
        _context.RemoveAll(ids.Contains);
        var currentPos = _pos >= 0 && _pos < _order.Count ? _order[_pos] : 0;
        _order.RemoveAll(ids.Contains);
        _pos = currentPos != 0 ? _order.IndexOf(currentPos) : -1;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildOrder()
    {
        if (!_shuffle)
        {
            _order = _context.ToList();
            _pos = Current != 0 ? _order.IndexOf(Current) : -1;
            return;
        }
        // Shuffle: the current song stays first, the rest of the context follows in random order.
        var rest = _context.Where(id => id != Current).ToList();
        Fisher(rest);
        _order = new List<long>(rest.Count + 1);
        if (Current != 0) _order.Add(Current);
        _order.AddRange(rest);
        _pos = Current != 0 ? 0 : -1;
    }

    private void ShuffleAll()
    {
        Fisher(_order);
    }

    private void Fisher(List<long> list)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
