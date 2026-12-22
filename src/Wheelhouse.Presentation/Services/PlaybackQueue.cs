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
    private List<long>? _nextRound;   // the next Repeat All round, once PeekNext has looked at it
    private int _shuffleStartCopy = -1;   // the starting-list copy of the song Shuffle was turned on with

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
            var playingAt = PlayingContextIndex();   // worked out in the old order, before the switch
            _shuffle = value;
            RebuildOrder(playingAt, dropQueued: true);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The list playing now is one to hear in order (a book, a show's episodes): Shuffle stays on for the next list
    /// but doesn't mix this one.</summary>
    public bool InOrder { get; private set; }

    private bool Shuffled => _shuffle && !InOrder;

    /// <summary>Files that a shuffled list leaves out (audiobooks and episodes in a playlist of songs), as the iPod does.</summary>
    public Func<long, bool>? NotInShuffle { get; set; }

    private void DropFromShuffle(List<long> list)
    {
        if (NotInShuffle is not { } skip || list.All(skip.Invoke)) return;   // never down to nothing
        list.RemoveAll(skip.Invoke);
    }

    public bool IsEmpty => Current == 0 && _userQueue.Count == 0 && _order.Count == 0;

    /// <summary>Starts playing from a list (e.g. double-clicking a song plays it and then the rest of the list).</summary>
    public void Start(IReadOnlyList<long> ids, int startIndex, string contextName, bool inOrder = false)
    {
        InOrder = inOrder;
        _context = ids.ToList();
        _nextRound = null;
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
        RebuildOrder(startIndex);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The song that would play after the current one, without moving. Used to pre-load for gapless playback.</summary>
    public long PeekNext()
    {
        if (Current == 0) return 0;
        if (Repeat == RepeatMode.One) return Current;
        if (_userQueue.Count > 0) return _userQueue[0];
        if (_pos + 1 < _order.Count) return _order[_pos + 1];
        if (Repeat == RepeatMode.All && _order.Count > 0) return NextRound()[0];
        return 0;
    }

    /// <summary>
    /// The order of the next Repeat All round: the starting list again (with songs dropped into it, without ones
    /// removed, and with a list song moved up into the queue back in its place), shuffled if Shuffle is on. Made once and
    /// kept, so the song <see cref="PeekNext"/> shows (and the player preloads) is the one <see cref="MoveNext"/> plays;
    /// any change to the lists or to Shuffle forgets it.
    /// </summary>
    private List<long> NextRound()
    {
        if (_nextRound is null)
        {
            _nextRound = (_context.Count > 0 ? _context : _order).ToList();
            if (Shuffled)
            {
                DropFromShuffle(_nextRound);
                Fisher(_nextRound);
            }
        }
        return _nextRound;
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
            // A new round: the order PeekNext showed.
            _order = NextRound();
            _nextRound = null;
            _shuffleStartCopy = -1;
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
        _nextRound = null;
        if (index < _userQueue.Count)
        {
            _userQueue.RemoveAt(index);
        }
        else
        {
            var i = _pos + 1 + (index - _userQueue.Count);
            if (i < _order.Count)
            {
                // Out of the starting list too (that one copy), so Repeat All and Shuffle don't bring it back.
                var ci = ContextIndexOfOrderPos(i);
                _order.RemoveAt(i);
                if (ci >= 0) _context.RemoveAt(ci);
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Reorders Up Next: the song at <paramref name="from"/> ends up at <paramref name="to"/> (indexes into
    /// <see cref="Upcoming"/>). Queued songs stay queued and the list's songs stay in the list (and in the list it was
    /// started from, so Repeat All and a later Shuffle change keep them); a song moved across the boundary joins the
    /// part it lands in.
    /// </summary>
    public void MoveUpcoming(int from, int to)
    {
        var count = _userQueue.Count + Math.Max(0, _order.Count - (_pos + 1));
        if (from < 0 || from >= count) return;
        to = Math.Clamp(to, 0, count - 1);
        if (to == from) return;
        _nextRound = null;
        long id;
        var wasQueued = from < _userQueue.Count;
        if (wasQueued)
        {
            id = _userQueue[from];
            _userQueue.RemoveAt(from);
        }
        else
        {
            var p = _pos + 1 + (from - _userQueue.Count);
            id = _order[p];
            // Moved up among the queued songs it plays from the queue now, but stays part of the starting list (Repeat
            // All plays it again on the next round; Shuffle keeps it). Moved within the list, it moves there too.
            var ci = to < _userQueue.Count ? -1 : ContextIndexOfOrderPos(p);
            _order.RemoveAt(p);
            if (ci >= 0) _context.RemoveAt(ci);
        }
        // Right at the boundary a list song stays in the list (it plays at the same place either way).
        InsertCore(to, [id], listAtBoundary: !wasQueued);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Puts songs into Up Next before the song at <paramref name="index"/> (an index into <see cref="Upcoming"/>; at or
    /// past the end = after the last song). Among the queued songs they join the queue there; further down they join the
    /// list being played at that place (and the list it was started from, so Repeat All plays them again and turning
    /// Shuffle on or off neither loses nor repeats them).
    /// </summary>
    public void InsertUpcoming(int index, IEnumerable<long> ids)
    {
        var adding = ids.ToList();
        if (adding.Count == 0) return;
        InsertCore(index, adding);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void InsertCore(int index, List<long> adding, bool listAtBoundary = false)
    {
        _nextRound = null;
        index = Math.Max(0, index);
        if (index < _userQueue.Count || (index == _userQueue.Count && !listAtBoundary))
        {
            _userQueue.InsertRange(index, adding);
            return;
        }
        var p = Math.Min(_pos + 1 + (index - _userQueue.Count), _order.Count);
        var ci = ContextInsertIndex(p);
        _order.InsertRange(p, adding);
        _context.InsertRange(ci, adding);
    }

    /// <summary>Where in the starting list the song at play-order place <paramref name="p"/> is; -1 if it isn't.</summary>
    private int ContextIndexOfOrderPos(int p)
    {
        if (p < 0 || p >= _order.Count) return -1;
        if (!Shuffled && _order.Count == _context.Count && _context[p] == _order[p]) return p;   // the usual case
        var id = _order[p];
        var start = Current != 0 ? Math.Max(0, _context.IndexOf(Current)) : 0;
        var i = _context.IndexOf(id, start);
        return i >= 0 ? i : _context.IndexOf(id);
    }

    /// <summary>Where in the starting list songs inserted before play-order place <paramref name="p"/> belong.</summary>
    private int ContextInsertIndex(int p)
    {
        if (!Shuffled)
        {
            if (p < _order.Count && ContextIndexOfOrderPos(p) is var before and >= 0) return before;
            if (p > 0 && ContextIndexOfOrderPos(p - 1) is var after and >= 0) return after + 1;
            return _context.Count;
        }
        // Shuffled: the starting list has no matching place; put them just after the song playing.
        var current = Current != 0 ? _context.IndexOf(Current) : -1;
        return current >= 0 ? current + 1 : _context.Count;
    }

    /// <summary>
    /// Clears Up Next: the queued songs and the rest of the list. Those songs leave the starting list too, so Repeat All
    /// loops only the songs played so far (and the one playing), and Shuffle doesn't bring the cleared ones back.
    /// </summary>
    public void ClearUpcoming()
    {
        _nextRound = null;
        _userQueue.Clear();
        if (_pos + 1 < _order.Count)
        {
            var from = _pos + 1;
            if (!Shuffled && _order.Count == _context.Count && _order.SequenceEqual(_context))
            {
                _context.RemoveRange(from, _context.Count - from);   // the usual case: the same list
            }
            else
            {
                // One copy each, taken from the end (the songs still to come are the later copies).
                var counts = new Dictionary<long, int>();
                for (var i = from; i < _order.Count; i++) counts[_order[i]] = counts.GetValueOrDefault(_order[i]) + 1;
                var kept = new List<long>(_context.Count);
                for (var i = _context.Count - 1; i >= 0; i--)
                {
                    var id = _context[i];
                    if (counts.TryGetValue(id, out var c) && c > 0) counts[id] = c - 1;
                    else kept.Add(id);
                }
                kept.Reverse();
                _context = kept;
            }
            _order.RemoveRange(from, _order.Count - from);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        Current = 0;
        _nextRound = null;
        _userQueue.Clear();
        _order.Clear();
        _context.Clear();
        _history.Clear();
        _pos = -1;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One of these songs is anywhere in the queue, its starting list or what Previous goes back to.</summary>
    public bool Contains(IReadOnlySet<long> ids) =>
        ids.Contains(Current) || _userQueue.Any(ids.Contains) || _order.Any(ids.Contains) || _context.Any(ids.Contains) || _history.Any(ids.Contains);

    public void RemoveTracks(IReadOnlySet<long> ids)
    {
        _nextRound = null;
        _userQueue.RemoveAll(ids.Contains);
        _context.RemoveAll(ids.Contains);
        // The place in the list stays the same: what is left up to and including it has been played, the rest hasn't.
        var keptUpToHere = 0;
        for (var i = 0; i <= _pos && i < _order.Count; i++) if (!ids.Contains(_order[i])) keptUpToHere++;
        _order.RemoveAll(ids.Contains);
        _pos = keptUpToHere - 1;
        // Nor does Previous go back to them.
        var history = _history.Where(id => !ids.Contains(id)).Reverse().ToList();
        _history.Clear();
        foreach (var id in history) _history.Push(id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ---------- Remembering the queue between runs ----------

    /// <summary>What to save when Wheelhouse closes (position not included); null when nothing is playing.</summary>
    public PlaybackQueueState? SaveState() => Current == 0 ? null : new PlaybackQueueState
    {
        CurrentId = Current,
        ContextName = ContextName,
        Context = _context.ToList(),
        Order = _order.ToList(),
        OrderPosition = _pos,
        UpNext = _userQueue.ToList(),
        Shuffle = _shuffle,
        InOrder = InOrder,
    };

    /// <summary>
    /// A copy of a saved queue without the songs <paramref name="exists"/> no longer knows. If the saved song itself is
    /// gone, the one that would have played next takes its place, from the start (with <paramref name="repeatAll"/>, the
    /// list's first song when it was the last). Null when no song is left. Pure, so it can run off the UI thread (a
    /// whole-library queue holds tens of thousands of ids).
    /// </summary>
    public static PlaybackQueueState? Clean(PlaybackQueueState state, Func<long, bool> exists, bool repeatAll = false)
    {
        var savedOrder = state.Order ?? new List<long>();
        var pos = state.OrderPosition >= 0 && state.OrderPosition < savedOrder.Count ? state.OrderPosition : -1;
        var order = new List<long>(savedOrder.Count);
        var keptBefore = 0;   // songs kept that came before the saved position
        var atPosKept = false;
        for (var i = 0; i < savedOrder.Count; i++)
        {
            if (!exists(savedOrder[i])) continue;
            if (i < pos) keptBefore++;
            if (i == pos) atPosKept = true;
            order.Add(savedOrder[i]);
        }
        var newPos = pos < 0 ? -1 : atPosKept ? keptBefore : keptBefore - 1;
        var upNext = (state.UpNext ?? new List<long>()).Where(exists).ToList();

        var current = state.CurrentId;
        var positionMs = Math.Max(0, state.PositionMs);
        if (current == 0 || !exists(current))   // below 0 is a CD's song (CdTracks)
        {
            positionMs = 0;
            if (upNext.Count > 0)
            {
                current = upNext[0];
                upNext.RemoveAt(0);
            }
            else if (newPos + 1 < order.Count)
            {
                current = order[++newPos];
            }
            else if (repeatAll && order.Count > 0)
            {
                newPos = 0;   // it was the last song: with Repeat All the list starts over
                current = order[0];
            }
            else return null;
        }

        return new PlaybackQueueState
        {
            CurrentId = current,
            PositionMs = positionMs,
            ContextName = state.ContextName ?? "",
            Context = (state.Context ?? new List<long>()).Where(exists).ToList(),
            Order = order,
            OrderPosition = Math.Clamp(newPos, -1, order.Count - 1),
            UpNext = upNext,
            Shuffle = state.Shuffle,
            InOrder = state.InOrder,
        };
    }

    /// <summary>Puts back a queue made by <see cref="Clean"/>. The lists are taken over, not copied. False (queue
    /// unchanged) when it has no song.</summary>
    public bool RestoreState(PlaybackQueueState state)
    {
        if (state.CurrentId == 0) return false;
        _nextRound = null;
        _shuffleStartCopy = -1;
        _history.Clear();
        _userQueue.Clear();
        _context = state.Context ?? new List<long>();
        _order = state.Order ?? new List<long>();
        _pos = Math.Clamp(state.OrderPosition, -1, _order.Count - 1);
        _userQueue.AddRange(state.UpNext ?? new List<long>());
        _shuffle = state.Shuffle;
        InOrder = state.InOrder;
        ContextName = state.ContextName ?? "";
        Current = state.CurrentId;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Rebuilds the play order from the starting list. <paramref name="playingAt"/> is the starting-list copy of the
    /// song playing (-1 or a wrong guess = its first copy). With <paramref name="dropQueued"/> (a Shuffle switch), list
    /// songs that are also waiting in the queued part are left out of the songs still to come, so they play once.
    /// </summary>
    private void RebuildOrder(int playingAt = -1, bool dropQueued = false)
    {
        _nextRound = null;
        _shuffleStartCopy = -1;
        if (Current == 0) playingAt = -1;
        else if (playingAt < 0 || playingAt >= _context.Count || _context[playingAt] != Current) playingAt = _context.IndexOf(Current);
        if (!Shuffled)
        {
            _order = _context.ToList();
            _pos = Current != 0 ? playingAt : -1;
            if (dropQueued) _order = WithoutQueued(_order, _pos + 1);
            return;
        }
        // Shuffle: the current song stays first, the rest of the context follows in random order. Only the playing copy
        // of the current song is taken out: a list holding it twice still plays it again.
        var rest = _context.ToList();
        if (playingAt >= 0) rest.RemoveAt(playingAt);
        _shuffleStartCopy = playingAt;
        if (dropQueued) rest = WithoutQueued(rest, 0);
        DropFromShuffle(rest);
        Fisher(rest);
        _order = new List<long>(rest.Count + 1);
        if (Current != 0) _order.Add(Current);
        _order.AddRange(rest);
        _pos = Current != 0 ? 0 : -1;
    }

    /// <summary>The list without one copy of each queued song, looking only from <paramref name="from"/> on.</summary>
    private List<long> WithoutQueued(List<long> list, int from)
    {
        if (_userQueue.Count == 0) return list;
        var counts = new Dictionary<long, int>();
        foreach (var id in _userQueue) counts[id] = counts.GetValueOrDefault(id) + 1;
        var kept = new List<long>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var id = list[i];
            if (i >= Math.Max(0, from) && counts.TryGetValue(id, out var c) && c > 0) counts[id] = c - 1;
            else kept.Add(id);
        }
        return kept;
    }

    /// <summary>
    /// Which starting-list copy of the current song is playing, from the order as it is now (-1 = unknown). Not shuffled:
    /// the copy at this place. Shuffled: copies keep their count, so with r copies still to come out of k, the playing one
    /// is copy k - r (0-based k - r - 1).
    /// </summary>
    private int PlayingContextIndex()
    {
        if (Current == 0 || _pos < 0 || _pos >= _order.Count || _order[_pos] != Current) return -1;
        if (!Shuffled) return ContextIndexOfOrderPos(_pos);
        // Still on the song Shuffle was turned on with: the copy it was then.
        if (_pos == 0 && _shuffleStartCopy >= 0 && _shuffleStartCopy < _context.Count && _context[_shuffleStartCopy] == Current)
            return _shuffleStartCopy;
        var left = 0;
        for (var i = _pos + 1; i < _order.Count; i++) if (_order[i] == Current) left++;
        var copies = new List<int>();
        for (var i = 0; i < _context.Count; i++) if (_context[i] == Current) copies.Add(i);
        return copies.Count == 0 ? -1 : copies[Math.Clamp(copies.Count - 1 - left, 0, copies.Count - 1)];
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
