using System;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    /// <summary>
    /// Thread-safe LRU pool of read-only file streams (supporting both regular files and .split parts).
    /// Allows thousands of loaded .blk / bundle archives to remain backed on disk without exhausting OS file handles.
    /// </summary>
    public sealed class OpenFilePool : IDisposable
    {
        private sealed class HandleEntry
        {
            public readonly string Path;
            public readonly object ReadGate = new();
            public Stream Stream;
            public int ActiveReaders;
            public bool PendingDispose;

            public HandleEntry(string path, Stream stream)
            {
                Path = path;
                Stream = stream;
            }
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, LinkedListNode<HandleEntry>> _map = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<HandleEntry> _lru = new();
        private int _capacity;
        private bool _disposed;

        public OpenFilePool(int capacity = 128)
        {
            _capacity = Math.Max(8, capacity);
        }

        public int Capacity
        {
            get { lock (_gate) return _capacity; }
            set
            {
                lock (_gate)
                {
                    _capacity = Math.Max(8, value);
                    EvictIdleLocked();
                }
            }
        }

        public int OpenCount
        {
            get { lock (_gate) return _map.Count; }
        }

        public void ReadAt(string filePath, long offset, Span<byte> destination)
        {
            if (destination.Length == 0)
            {
                lock (_gate) ObjectDisposedException.ThrowIf(_disposed, this);
                return;
            }

            var entry = Acquire(filePath);
            try
            {
                lock (entry.ReadGate)
                {
                    var stream = entry.Stream ?? throw new ObjectDisposedException(nameof(OpenFilePool));
                    if (stream.Position != offset)
                        stream.Position = offset;
                    stream.ReadExactly(destination);
                }
            }
            finally
            {
                Release(entry);
            }
        }

        private HandleEntry Acquire(string filePath)
        {
            string fullPath = Path.GetFullPath(filePath);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_map.TryGetValue(fullPath, out var existing))
                {
                    if (!ReferenceEquals(_lru.First, existing))
                    {
                        _lru.Remove(existing);
                        _lru.AddFirst(existing);
                    }
                    existing.Value.ActiveReaders++;
                    return existing.Value;
                }
            }

            Stream opened = OpenReadOnly(fullPath);
            lock (_gate)
            {
                // Dispose may have completed while opening the file outside the lock.
                if (_disposed)
                {
                    opened.Dispose();
                    throw new ObjectDisposedException(nameof(OpenFilePool));
                }
                if (_map.TryGetValue(fullPath, out var winner))
                {
                    opened.Dispose();
                    if (!ReferenceEquals(_lru.First, winner))
                    {
                        _lru.Remove(winner);
                        _lru.AddFirst(winner);
                    }
                    winner.Value.ActiveReaders++;
                    return winner.Value;
                }

                var entry = new HandleEntry(fullPath, opened) { ActiveReaders = 1 };
                var node = new LinkedListNode<HandleEntry>(entry);
                _lru.AddFirst(node);
                _map[fullPath] = node;
                EvictIdleLocked();
                return entry;
            }
        }

        private void Release(HandleEntry entry)
        {
            Stream toDispose = null;
            lock (_gate)
            {
                entry.ActiveReaders--;
                if (entry.ActiveReaders == 0 && (entry.PendingDispose || _map.Count > _capacity))
                {
                    // Capacity can be exceeded only when all remaining entries were busy.
                    // A pending entry was already detached by CloseAll and its path may be reused.
                    if (!entry.PendingDispose)
                    {
                        _lru.Remove(_map[entry.Path]);
                        _map.Remove(entry.Path);
                    }
                    toDispose = entry.Stream;
                    entry.Stream = null;
                }
            }
            toDispose?.Dispose();
        }

        private static Stream OpenReadOnly(string fullPath)
        {
            if (File.Exists(fullPath))
                return File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (SplitFileStream.HasSplitParts(fullPath))
                return SplitFileStream.Open(fullPath);
            return File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }

        private void EvictIdleLocked()
        {
            var node = _lru.Last;
            while (_map.Count > _capacity && node != null)
            {
                var prev = node.Previous;
                var entry = node.Value;
                if (entry.ActiveReaders == 0)
                {
                    _lru.Remove(node);
                    _map.Remove(entry.Path);
                    entry.Stream?.Dispose();
                    entry.Stream = null;
                }
                node = prev;
            }
        }

        public void CloseAll() => CloseAll(disposing: false);

        private void CloseAll(bool disposing)
        {
            List<Stream> toDispose = new();
            lock (_gate)
            {
                if (disposing) _disposed = true;
                foreach (var entry in _lru)
                {
                    if (entry.ActiveReaders == 0)
                    {
                        if (entry.Stream != null)
                        {
                            toDispose.Add(entry.Stream);
                            entry.Stream = null;
                        }
                    }
                    else
                    {
                        entry.PendingDispose = true;
                    }
                }
                _lru.Clear();
                _map.Clear();
            }

            foreach (var s in toDispose)
            {
                try { s.Dispose(); } catch { }
            }
        }

        public void Dispose() => CloseAll(disposing: true);
    }
}
