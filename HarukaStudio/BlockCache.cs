using System;
using System.Collections.Generic;
using System.Threading;

namespace HarukaStudio
{
    /// <summary>
    /// Thread-safe byte-budgeted LRU cache for decompressed archive storage blocks.
    /// Keeps peak memory bounded when browsing large Genshin .blk / UnityFS / Planet containers.
    /// </summary>
    public sealed class BlockCache
    {
        public readonly record struct BlockKey(long ArchiveId, int BlockIndex);

        private sealed class CacheEntry
        {
            public readonly BlockKey Key;
            public readonly byte[] Data;

            public CacheEntry(BlockKey key, byte[] data)
            {
                Key = key;
                Data = data;
            }
        }

        public static BlockCache Shared { get; } = new BlockCache(256L * 1024 * 1024);

        private readonly object _gate = new();
        private readonly Dictionary<BlockKey, LinkedListNode<CacheEntry>> _map = new();
        private readonly LinkedList<CacheEntry> _lru = new();
        private long _capacity;
        private long _currentBytes;
        private long _hitCount;
        private long _missCount;

        public BlockCache(long capacityBytes)
        {
            _capacity = Math.Max(16L * 1024 * 1024, capacityBytes);
        }

        public long Capacity
        {
            get => Volatile.Read(ref _capacity);
            set
            {
                long clamped = Math.Max(16L * 1024 * 1024, value);
                lock (_gate)
                {
                    _capacity = clamped;
                    TrimToCapacityLocked();
                }
            }
        }

        public long CurrentBytes
        {
            get { lock (_gate) return _currentBytes; }
        }

        public int EntryCount
        {
            get { lock (_gate) return _map.Count; }
        }

        public long HitCount => Volatile.Read(ref _hitCount);
        public long MissCount => Volatile.Read(ref _missCount);

        public byte[] GetOrAdd(long archiveId, int blockIndex, Func<byte[]> decodeBlock)
        {
            var key = new BlockKey(archiveId, blockIndex);
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var node))
                {
                    if (!ReferenceEquals(_lru.First, node))
                    {
                        _lru.Remove(node);
                        _lru.AddFirst(node);
                    }
                    Interlocked.Increment(ref _hitCount);
                    return node.Value.Data;
                }
            }

            Interlocked.Increment(ref _missCount);
            byte[] decoded = decodeBlock();

            // Do not cache single giant blocks (e.g. huge monolithic LZMA blocks) that would evict half the cache.
            long maxCacheable = Volatile.Read(ref _capacity) / 2;
            if (decoded == null || decoded.Length == 0 || decoded.Length > maxCacheable)
                return decoded;

            lock (_gate)
            {
                if (_map.TryGetValue(key, out var existing))
                {
                    if (!ReferenceEquals(_lru.First, existing))
                    {
                        _lru.Remove(existing);
                        _lru.AddFirst(existing);
                    }
                    return existing.Value.Data;
                }

                var entry = new CacheEntry(key, decoded);
                var node = new LinkedListNode<CacheEntry>(entry);
                _lru.AddFirst(node);
                _map[key] = node;
                _currentBytes += decoded.Length;
                TrimToCapacityLocked();
                return decoded;
            }
        }

        public void EvictArchive(long archiveId)
        {
            lock (_gate)
            {
                var node = _lru.First;
                while (node != null)
                {
                    var next = node.Next;
                    if (node.Value.Key.ArchiveId == archiveId)
                    {
                        _lru.Remove(node);
                        _map.Remove(node.Value.Key);
                        _currentBytes -= node.Value.Data.Length;
                    }
                    node = next;
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _map.Clear();
                _lru.Clear();
                _currentBytes = 0;
            }
        }

        private void TrimToCapacityLocked()
        {
            while (_currentBytes > _capacity && _lru.Last != null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _map.Remove(tail.Value.Key);
                _currentBytes -= tail.Value.Data.Length;
            }
        }
    }
}
