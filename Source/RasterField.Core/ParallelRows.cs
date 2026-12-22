using System;
using System.Threading;
using System.Threading.Tasks;

namespace RasterField
{
    /// <summary>
    /// The per-row loop every raster algorithm and renderer uses: rows run in parallel when the
    /// raster is tall enough to pay for it (64 rows or more), sequentially otherwise, and
    /// cancellation is honoured either way.
    /// </summary>
    internal static class ParallelRows
    {
        /// <summary>Below this many rows the scheduling overhead outweighs the gain.</summary>
        public const int Threshold = 64;

        /// <summary>Runs <paramref name="row"/> for every row index 0 … <paramref name="height"/>−1.</summary>
        public static void For(int height, Action<int> row, CancellationToken cancellationToken = default)
        {
            if (height >= Threshold)
            {
                Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, row);
                return;
            }
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                row(y);
            }
        }

        /// <summary>
        /// Maps consecutive blocks of rows in parallel and returns their results in row order, for
        /// reductions. The block size is fixed, so the outcome does not depend on the processor count.
        /// </summary>
        public static T[] Blocks<T>(int height, Func<int, int, T> block)
        {
            var results = new T[(height + Threshold - 1) / Threshold];
            Parallel.For(0, results.Length, i => results[i] = block(i * Threshold, Math.Min(height, (i + 1) * Threshold)));
            return results;
        }
    }
}
