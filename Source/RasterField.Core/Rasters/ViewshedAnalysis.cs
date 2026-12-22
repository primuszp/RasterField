using System;
using System.Threading;
using System.Threading.Tasks;

namespace RasterField.Rasters
{
    /// <summary>
    /// Line-of-sight visibility analysis from a single observer point over an elevation raster —
    /// the classic "R2" viewshed: straight-line-of-sight against the terrain profile,
    /// optionally lowered by earth curvature less the usual atmospheric refraction (k = 0.13).
    /// </summary>
    public static class ViewshedAnalysis
    {
        /// <summary>Cell value meaning "visible from the observer" in the returned raster.</summary>
        public const float Visible = 1f;

        /// <summary>Cell value meaning "not visible from the observer" in the returned raster.</summary>
        public const float NotVisible = 0f;

        /// <summary>
        /// Computes visibility from (<paramref name="observerCol"/>, <paramref name="observerRow"/>),
        /// whose eye is <paramref name="observerHeight"/> map units above the terrain there, out to
        /// every cell within <paramref name="maxDistance"/> (in the units of the cell sizes; unlimited by default). A target cell counts as
        /// visible when the straight line from the observer's eye to <paramref name="targetHeight"/>
        /// units above that cell's terrain never dips below the intervening terrain profile.
        /// <paramref name="earthCurvature"/> needs cell sizes and elevations in metres.
        /// </summary>
        /// <returns>
        /// A same-size raster: 1 = visible, 0 = not visible, no-data = outside
        /// <paramref name="maxDistance"/>, or the target's own elevation is no-data.
        /// </returns>
        public static Raster Compute(
            Raster elevation, int observerCol, int observerRow,
            double observerHeight = 1.8, double targetHeight = 0.0, double maxDistance = double.PositiveInfinity,
            double cellSizeX = 1, double cellSizeY = 1, bool earthCurvature = false,
            CancellationToken cancellationToken = default)
        {
            if (elevation == null) throw new ArgumentNullException(nameof(elevation));
            int w = elevation.Width, h = elevation.Height;
            if ((uint)observerCol >= (uint)w || (uint)observerRow >= (uint)h)
                throw new ArgumentOutOfRangeException(nameof(observerCol), "The observer point must be inside the raster.");
            if (elevation.IsNoData(elevation[observerRow, observerCol]))
                throw new ArgumentException("The observer's own cell is no-data.", nameof(observerCol));
            cancellationToken.ThrowIfCancellationRequested();

            if (!(maxDistance > 0)) throw new ArgumentOutOfRangeException(nameof(maxDistance));
            if (!(cellSizeX > 0) || !(cellSizeY > 0)) throw new ArgumentOutOfRangeException(nameof(cellSizeX), "Cell sizes must be positive.");
            double bend = earthCurvature ? (1 - 0.13) / (2 * 6371000.0) : 0; // drop = bend · distance²

            double observerZ = elevation[observerRow, observerCol] + observerHeight;
            var output = new Raster(w, h, noDataValue: -1);
            for (int i = 0; i < output.Samples.Length; i++) output.Samples[i] = float.NaN; // start "outside range"

            output.SetValueFast(observerRow, observerCol, Visible);

            int reachX = (int)Math.Min(w, Math.Ceiling(maxDistance / cellSizeX)), reachY = (int)Math.Min(h, Math.Ceiling(maxDistance / cellSizeY));
            int minCol = Math.Max(0, observerCol - reachX), maxCol = Math.Min(w - 1, observerCol + reachX);
            int minRow = Math.Max(0, observerRow - reachY), maxRow = Math.Min(h - 1, observerRow + reachY);
            double maxDistSq = maxDistance * maxDistance;

            var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };
            Parallel.For(minRow, maxRow + 1, parallelOptions, r =>
            {
                for (int c = minCol; c <= maxCol; c++)
                {
                    if (r == observerRow && c == observerCol) continue;

                    double dx = (c - observerCol) * cellSizeX, dy = (r - observerRow) * cellSizeY, distSq = dx * dx + dy * dy;
                    if (distSq > maxDistSq) continue;

                    float tz = elevation[r, c];
                    if (elevation.IsNoData(tz)) continue; // stays no-data: target itself unknown

                    output.SetValueFast(r, c, IsVisible(elevation, observerCol, observerRow,
                        observerZ, c, r, tz + targetHeight, bend * distSq, cancellationToken) ? Visible : NotVisible);
                }
            });

            return output;
        }

        private static bool IsVisible(Raster elevation, int oc, int or_, double observerZ,
            int tc, int tr, double targetZ, double drop, CancellationToken cancellationToken)
        {
            int steps = Math.Max(Math.Abs(tc - oc), Math.Abs(tr - or_));
            if (steps <= 1) return true; // adjacent cell: nothing can intervene

            const double epsilon = 1e-6;
            for (int i = 1; i < steps; i++)
            {
                if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                double t = (double)i / steps;
                double col = oc + (tc - oc) * t;
                double row = or_ + (tr - or_) * t;

                // RasterProfiler's bilinear sampler uses corner-addressed coordinates, where a
                // cell's own value sits at col+0.5/row+0.5 — offset accordingly.
                float? terrain = RasterProfiler.BilinearSample(elevation, col + 0.5, row + 0.5);
                if (terrain == null) continue; // unknown terrain here: assume it doesn't block

                double lineOfSight = observerZ + t * (targetZ - drop - observerZ);
                if (terrain.Value - drop * t * t > lineOfSight + epsilon) return false;
            }
            return true;
        }
    }
}
