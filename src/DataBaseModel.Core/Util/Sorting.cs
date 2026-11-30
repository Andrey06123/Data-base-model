using System;

namespace DataBaseModel.Util
{
    /// <summary>Stable merge sort (O(n log n)) over the first <c>count</c> items of an array.</summary>
    public static class Sorting
    {
        public static void Sort<T>(T[] items, int count, Comparison<T> compare)
        {
            if (count < 2) return;
            T[] buffer = new T[count];
            SortRange(items, buffer, 0, count, compare);
        }

        public static void Sort<T>(DynamicArray<T> items, Comparison<T> compare)
        {
            Sort(items.Buffer, items.Count, compare);
        }

        private static void SortRange<T>(T[] a, T[] tmp, int lo, int hi, Comparison<T> cmp)
        {
            if (hi - lo <= 16)
            {
                // Insertion sort for small ranges.
                for (int i = lo + 1; i < hi; i++)
                {
                    T x = a[i];
                    int j = i - 1;
                    while (j >= lo && cmp(a[j], x) > 0)
                    {
                        a[j + 1] = a[j];
                        j--;
                    }
                    a[j + 1] = x;
                }
                return;
            }
            int mid = lo + (hi - lo) / 2;
            SortRange(a, tmp, lo, mid, cmp);
            SortRange(a, tmp, mid, hi, cmp);
            if (cmp(a[mid - 1], a[mid]) <= 0) return; // already in order
            int l = lo, r = mid, k = lo;
            while (l < mid && r < hi) tmp[k++] = cmp(a[r], a[l]) < 0 ? a[r++] : a[l++];
            while (l < mid) tmp[k++] = a[l++];
            while (r < hi) tmp[k++] = a[r++];
            for (int i = lo; i < hi; i++) a[i] = tmp[i];
        }
    }
}
