using System;

namespace DataBaseModel.Util
{
    /// <summary>
    /// Growable array (the project's replacement for List&lt;T&gt;).
    /// The capacity doubles when full, so Add is amortised O(1).
    /// </summary>
    public sealed class DynamicArray<T>
    {
        private T[] _items;
        private int _count;

        public DynamicArray() : this(4) { }

        public DynamicArray(int capacity)
        {
            _items = new T[capacity < 1 ? 1 : capacity];
        }

        public int Count => _count;

        public T this[int index]
        {
            get
            {
                CheckIndex(index);
                return _items[index];
            }
            set
            {
                CheckIndex(index);
                _items[index] = value;
            }
        }

        public void Add(T item)
        {
            if (_count == _items.Length) Grow(_count + 1);
            _items[_count++] = item;
        }

        public void Insert(int index, T item)
        {
            if (index < 0 || index > _count) throw new ArgumentOutOfRangeException(nameof(index));
            if (_count == _items.Length) Grow(_count + 1);
            for (int i = _count; i > index; i--) _items[i] = _items[i - 1];
            _items[index] = item;
            _count++;
        }

        public void RemoveAt(int index)
        {
            CheckIndex(index);
            for (int i = index; i < _count - 1; i++) _items[i] = _items[i + 1];
            _count--;
            _items[_count] = default(T);
        }

        public T RemoveLast()
        {
            if (_count == 0) throw new InvalidOperationException("The array is empty.");
            T item = _items[--_count];
            _items[_count] = default(T);
            return item;
        }

        public void Clear()
        {
            for (int i = 0; i < _count; i++) _items[i] = default(T);
            _count = 0;
        }

        public T[] ToArray()
        {
            T[] result = new T[_count];
            for (int i = 0; i < _count; i++) result[i] = _items[i];
            return result;
        }

        /// <summary>Direct access to the backing store (valid up to Count).</summary>
        internal T[] Buffer => _items;

        private void Grow(int min)
        {
            int capacity = _items.Length * 2;
            if (capacity < min) capacity = min;
            T[] bigger = new T[capacity];
            for (int i = 0; i < _count; i++) bigger[i] = _items[i];
            _items = bigger;
        }

        private void CheckIndex(int index)
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        }
    }
}
