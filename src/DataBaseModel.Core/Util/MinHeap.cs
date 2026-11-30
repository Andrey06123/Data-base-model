using System;

namespace DataBaseModel.Util
{
    /// <summary>Binary min-heap (priority queue) ordered by a comparison delegate.</summary>
    public sealed class MinHeap<T>
    {
        private readonly DynamicArray<T> _items = new DynamicArray<T>();
        private readonly Comparison<T> _compare;

        public MinHeap(Comparison<T> compare)
        {
            _compare = compare;
        }

        public int Count => _items.Count;

        public T Peek()
        {
            if (_items.Count == 0) throw new InvalidOperationException("The heap is empty.");
            return _items[0];
        }

        public void Push(T item)
        {
            _items.Add(item);
            int i = _items.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (_compare(_items[i], _items[parent]) >= 0) break;
                Swap(i, parent);
                i = parent;
            }
        }

        public T Pop()
        {
            T top = Peek();
            T last = _items.RemoveLast();
            if (_items.Count > 0)
            {
                _items[0] = last;
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < _items.Count && _compare(_items[l], _items[m]) < 0) m = l;
                    if (r < _items.Count && _compare(_items[r], _items[m]) < 0) m = r;
                    if (m == i) break;
                    Swap(i, m);
                    i = m;
                }
            }
            return top;
        }

        private void Swap(int a, int b)
        {
            T t = _items[a];
            _items[a] = _items[b];
            _items[b] = t;
        }
    }
}
