using System;

namespace DataBaseModel.Util
{
    /// <summary>
    /// Hash table with separate chaining, keyed by a string compared without regard to
    /// letter case (table, column and index names are case-insensitive).
    /// </summary>
    public sealed class HashMap<TValue>
    {
        private sealed class Node
        {
            public string Key;
            public uint Hash;
            public TValue Value;
            public Node Next;
        }

        private Node[] _buckets = new Node[16];
        private int _count;

        public int Count => _count;

        public bool TryGet(string key, out TValue value)
        {
            Node node = Find(key, Hashing.HashIgnoreCase(key));
            if (node == null)
            {
                value = default(TValue);
                return false;
            }
            value = node.Value;
            return true;
        }

        public bool ContainsKey(string key) => Find(key, Hashing.HashIgnoreCase(key)) != null;

        /// <summary>Adds or replaces the value for the key.</summary>
        public void Set(string key, TValue value)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            uint hash = Hashing.HashIgnoreCase(key);
            Node node = Find(key, hash);
            if (node != null)
            {
                node.Value = value;
                return;
            }
            if (_count >= _buckets.Length * 3 / 4) Resize();
            int b = (int)(hash % (uint)_buckets.Length);
            _buckets[b] = new Node { Key = key, Hash = hash, Value = value, Next = _buckets[b] };
            _count++;
        }

        public bool Remove(string key)
        {
            uint hash = Hashing.HashIgnoreCase(key);
            int b = (int)(hash % (uint)_buckets.Length);
            Node prev = null;
            for (Node n = _buckets[b]; n != null; prev = n, n = n.Next)
            {
                if (n.Hash == hash && Text.EqualsIgnoreCase(n.Key, key))
                {
                    if (prev == null) _buckets[b] = n.Next;
                    else prev.Next = n.Next;
                    _count--;
                    return true;
                }
            }
            return false;
        }

        public DynamicArray<TValue> Values()
        {
            DynamicArray<TValue> values = new DynamicArray<TValue>(_count + 1);
            for (int b = 0; b < _buckets.Length; b++)
                for (Node n = _buckets[b]; n != null; n = n.Next) values.Add(n.Value);
            return values;
        }

        private Node Find(string key, uint hash)
        {
            int b = (int)(hash % (uint)_buckets.Length);
            for (Node n = _buckets[b]; n != null; n = n.Next)
                if (n.Hash == hash && Text.EqualsIgnoreCase(n.Key, key)) return n;
            return null;
        }

        private void Resize()
        {
            Node[] old = _buckets;
            _buckets = new Node[old.Length * 2];
            for (int b = 0; b < old.Length; b++)
            {
                Node n = old[b];
                while (n != null)
                {
                    Node next = n.Next;
                    int nb = (int)(n.Hash % (uint)_buckets.Length);
                    n.Next = _buckets[nb];
                    _buckets[nb] = n;
                    n = next;
                }
            }
        }
    }
}
