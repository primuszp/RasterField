using System;
using System.Collections.Generic;
using System.Threading;

namespace RasterField.Rasters
{
    /// <summary>
    /// Hydrological terrain derivatives from an elevation raster: D8 flow direction and the flow
    /// accumulation derived from it — the basis for delineating streams and catchments.
    /// </summary>
    /// <remarks>
    /// Uses the classic "D8" (eight-direction, steepest single descent) model with the standard
    /// Esri direction encoding (a power of two, clockwise from east):
    /// <code>
    /// 32  64  128
    /// 16   0    1
    ///  8   4    2
    /// </code>
    /// 0 marks a sink (no downhill neighbour — a local minimum or a cell whose only lower
    /// neighbours are no-data/out of bounds). D8's steepest-single-descent rule means elevation
    /// strictly decreases along every flow path, so the flow-direction graph can never contain a
    /// cycle — flow accumulation can always be computed in one topological pass, with no
    /// convergence loop needed.
    /// </remarks>
    public static class HydrologyAnalysis
    {
        /// <summary>
        /// Raises every depression to its spill level, and flats by the smallest possible step towards their outlet, so
        /// that each cell drains to the raster's edge or to a no-data cell (priority flood with an epsilon gradient:
        /// Barnes, Lehman &amp; Mulla, "Priority-flood", Computers &amp; Geosciences 62, 2014). Without it
        /// <see cref="FlowDirection"/> stops at every small pit. Real closed basins are filled too.
        /// </summary>
        public static Raster FillDepressions(Raster elevation, CancellationToken cancellationToken = default)
        {
            if (elevation == null) throw new ArgumentNullException(nameof(elevation));
            int w = elevation.Width, h = elevation.Height;
            var output = new Raster(w, h, (float[])elevation.Samples.Clone(), elevation.NoDataValue);
            float[] z = output.Samples;
            var done = new bool[z.Length];
            var open = new StableHeap<int>();
            var raised = new Queue<int>(); // cells of the depression being filled need no sorting

            for (int i = 0; i < z.Length; i++)
            {
                if (elevation.IsNoData(z[i])) { done[i] = true; continue; }
                int x = i % w, y = i / w;
                bool outlet = x == 0 || y == 0 || x == w - 1 || y == h - 1;
                for (int d = 0; d < 8 && !outlet; d++)
                    outlet = elevation.IsNoData(z[(y + D8FlowGraph.Directions[d].Dy) * w + x + D8FlowGraph.Directions[d].Dx]);
                if (outlet) { done[i] = true; open.Push(i, z[i]); }
            }

            for (int step = 0; raised.Count > 0 || open.Count > 0; step++)
            {
                if ((step & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                int cell = raised.Count > 0 ? raised.Dequeue() : open.Pop();
                float above = NextUp(z[cell]);
                foreach (var (_, dx, dy) in D8FlowGraph.Directions)
                {
                    int x = cell % w + dx, y = cell / w + dy;
                    if ((uint)x >= (uint)w || (uint)y >= (uint)h) continue;
                    int next = y * w + x;
                    if (done[next]) continue;
                    done[next] = true;
                    if (z[next] < above) { z[next] = above; raised.Enqueue(next); }
                    else open.Push(next, z[next]);
                }
            }
            return output;
        }

        // MathF.BitIncrement is missing from netstandard2.0.
        private static float NextUp(float value)
        {
            if (value == 0) return float.Epsilon;
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
            return BitConverter.ToSingle(BitConverter.GetBytes(value > 0 ? bits + 1 : bits - 1), 0);
        }

        /// <summary>
        /// Computes the D8 flow direction for every cell: the code (see the type remarks) of the
        /// neighbour with the steepest downhill slope. No-data elevation cells remain no-data.
        /// A valid cell without a strictly lower neighbour is a sink, represented by code 0.
        /// </summary>
        public static Raster FlowDirection(Raster elevation, double cellSizeX, double cellSizeY)
        {
            if (elevation == null) throw new ArgumentNullException(nameof(elevation));
            if (cellSizeX <= 0 || cellSizeY <= 0) throw new ArgumentOutOfRangeException(nameof(cellSizeX), "Cell sizes must be positive.");

            int w = elevation.Width, h = elevation.Height;
            var output = new Raster(w, h, noDataValue: -1);

            float[] samples = elevation.Samples;
            var directions = D8FlowGraph.Directions;
            var distances = Array.ConvertAll(directions, d => d.Dx == 0 ? cellSizeY : d.Dy == 0 ? cellSizeX
                : Math.Sqrt(cellSizeX * cellSizeX + cellSizeY * cellSizeY));

            ParallelRows.For(h, r =>
            {
                for (int c = 0; c < w; c++)
                {
                    float z = samples[r * w + c];
                    if (elevation.IsNoData(z)) { output.SetValueFast(r, c, float.NaN); continue; }

                    int bestCode = 0; // a sink unless some neighbour is a genuine descent
                    double bestSlope = 0.0;
                    for (int i = 0; i < directions.Length; i++)
                    {
                        var (code, dx, dy) = directions[i];
                        int nc = c + dx, nr = r + dy;
                        if ((uint)nc >= (uint)w || (uint)nr >= (uint)h) continue;

                        float nz = samples[nr * w + nc];
                        if (!(nz < z) || elevation.IsNoData(nz)) continue;
                        double slope = ((double)z - nz) / distances[i];
                        if (slope > bestSlope) { bestSlope = slope; bestCode = code; }
                    }
                    output.SetValueFast(r, c, bestCode);
                }
            });

            return output;
        }

        /// <summary>
        /// Computes flow accumulation from a <see cref="FlowDirection"/> raster: for every cell,
        /// the number of cells whose flow path passes through it (not counting the cell itself) —
        /// i.e. its upstream contributing cell count. A ridge/source cell (nothing flows into it)
        /// has accumulation 0; a cell downstream of <c>N</c> others has accumulation &#8805; <c>N</c>.
        /// No-data cells in <paramref name="flowDirection"/> get no-data in the result.
        /// </summary>
        /// <remarks>
        /// Processed as a single topological (Kahn's-algorithm) pass over the flow-direction DAG:
        /// a cell is finalised only once every cell that flows into it has already contributed,
        /// then its own total (contributors + itself) is added to whatever it flows into. O(cells).
        /// </remarks>
        /// <exception cref="ArgumentException">The supplied flow directions contain a cycle.</exception>
        public static Raster FlowAccumulation(Raster flowDirection)
        {
            if (flowDirection == null) throw new ArgumentNullException(nameof(flowDirection));
            var graph = D8FlowGraph.Build(flowDirection);
            var accumulation = new double[flowDirection.Samples.Length];
            foreach (int cell in graph.Order)
            {
                int next = graph.Downstream[cell];
                if (next >= 0) accumulation[next] += accumulation[cell] + 1;
            }
            var output = new Raster(flowDirection.Width, flowDirection.Height, noDataValue: -1);
            for (int i = 0; i < accumulation.Length; i++)
                output.Samples[i] = graph.Valid[i] ? (float)accumulation[i] : float.NaN;
            return output;
        }
    }
}
