using System.Collections.Generic;

namespace RasterField.Rasters
{
    // Stable binary heap keeps Core portable to netstandard2.0.
    internal sealed class StableHeap<T>
    {
        private readonly List<(T Item, double Priority, long Sequence)> _items = new List<(T, double, long)>();
        private long _sequence;
        public int Count => _items.Count;
        public void Push(T value, double priority)
        {
            var item = (Item: value, Priority: priority, Sequence: _sequence++);
            int index = _items.Count;
            _items.Add(item);
            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (!Before(item, _items[parent])) break;
                _items[index] = _items[parent]; index = parent;
            }
            _items[index] = item;
        }
        public T Pop()
        {
            var result = _items[0].Item;
            var last = _items[_items.Count - 1];
            _items.RemoveAt(_items.Count - 1);
            if (_items.Count == 0) return result;
            int index = 0;
            while (2 * index + 1 < _items.Count)
            {
                int child = 2 * index + 1;
                if (child + 1 < _items.Count && Before(_items[child + 1], _items[child])) child++;
                if (!Before(_items[child], last)) break;
                _items[index] = _items[child]; index = child;
            }
            _items[index] = last;
            return result;
        }
        private static bool Before((T Item, double Priority, long Sequence) a, (T Item, double Priority, long Sequence) b) =>
            a.Priority < b.Priority || (a.Priority == b.Priority && a.Sequence < b.Sequence);
    }
}
