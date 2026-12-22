using System;

namespace RasterField.Rasters
{
    /// <summary>Units for <see cref="TerrainAnalysis.Slope"/>.</summary>
    public enum SlopeUnits
    {
        /// <summary>0&#8211;90&#176;, flat to vertical.</summary>
        Degrees,
        /// <summary>Rise/run &#215; 100 (unbounded above, 100 = 45&#176;).</summary>
        Percent,
    }

    /// <summary>Which curvature <see cref="TerrainAnalysis.Curvature"/> reports.</summary>
    public enum CurvatureType
    {
        /// <summary>Overall surface curvature (profile + plan combined) — positive on a dome/ridge, negative in a bowl/valley, zero on a plane.</summary>
        General,
        /// <summary>Curvature measured along the direction of steepest slope — governs how flow accelerates/decelerates down the slope.</summary>
        Profile,
        /// <summary>Curvature measured across the direction of steepest slope (along a contour) — governs whether flow converges or diverges.</summary>
        Plan,
    }

    /// <summary>
    /// Terrain derivatives from an elevation raster: slope, aspect and hillshade, using Horn's
    /// 3&#215;3 method for the gradient (Horn, B.K.P., "Hill Shading and the Reflectance Map",
    /// Proceedings of the IEEE, 69(1), 1981 — the default algorithm behind
    /// <c>gdaldem slope/aspect/hillshade</c> and Esri's Slope/Aspect/Hillshade tools) and the
    /// standard Lambertian reflectance model for hillshade.
    /// </summary>
    /// <remarks>
    /// Beyond the edge the surface continues in a straight line (as <c>gdaldem -compute_edges</c>), so a plane keeps
    /// its slope there and the result has the size of the input; curvature is less exact in edge cells. A 3&#215;3
    /// window touching a no-data cell propagates no-data to the output cell.
    /// </remarks>
    public static class TerrainAnalysis
    {

        /// <summary>Computes slope (steepness), in <paramref name="units"/>.</summary>
        public static Raster Slope(Raster elevation, double cellSizeX, double cellSizeY, SlopeUnits units = SlopeUnits.Degrees, double zFactor = 1.0)
        {
            return Compute(elevation, cellSizeX, cellSizeY, (in Window3x3 z) =>
            {
                var (dzdx, dzdy) = Gradient(z, cellSizeX, cellSizeY, zFactor);
                double riseRun = Math.Sqrt(dzdx * dzdx + dzdy * dzdy);
                return units == SlopeUnits.Percent ? riseRun * 100.0 : Math.Atan(riseRun) * 180.0 / Math.PI;
            });
        }

        /// <summary>
        /// Computes aspect — compass direction of steepest descent, in degrees (0&#176; = north,
        /// 90&#176; = east, clockwise). Flat cells (zero gradient) report -1.
        /// </summary>
        public static Raster Aspect(Raster elevation, double cellSizeX, double cellSizeY)
        {
            return Compute(elevation, cellSizeX, cellSizeY, (in Window3x3 z) =>
            {
                var (dzdx, dzdy) = Gradient(z, cellSizeX, cellSizeY, 1.0);
                if (dzdx == 0 && dzdy == 0) return -1.0;
                double aspect = Math.Atan2(dzdy, -dzdx) * 180.0 / Math.PI;
                // Convert from mathematical (CCW from east) to compass (CW from north) bearing.
                double compass = 90.0 - aspect;
                if (compass < 0) compass += 360.0;
                if (compass >= 360) compass -= 360.0;
                return compass;
            });
        }

        /// <summary>
        /// Computes a hillshade (0-255 illumination) as if lit by a sun at
        /// <paramref name="azimuthDegrees"/> (compass bearing, default 315 = NW) and
        /// <paramref name="altitudeDegrees"/> above the horizon (default 45&#176;).
        /// </summary>
        public static Raster Hillshade(Raster elevation, double cellSizeX, double cellSizeY,
            double azimuthDegrees = 315.0, double altitudeDegrees = 45.0, double zFactor = 1.0)
        {
            double zenithRad = (90.0 - altitudeDegrees) * Math.PI / 180.0;
            double azimuthRad = azimuthDegrees * Math.PI / 180.0;
            double cosZenith = Math.Cos(zenithRad), sinZenith = Math.Sin(zenithRad);
            double cosAzimuth = Math.Cos(azimuthRad), sinAzimuth = Math.Sin(azimuthRad);

            return Compute(elevation, cellSizeX, cellSizeY, (in Window3x3 z) =>
            {
                var (dzdx, dzdy) = Gradient(z, cellSizeX, cellSizeY, zFactor);
                // cosZ·cos(slope) + sinZ·sin(slope)·cos(azimuth − aspect) with slope = atan(|∇z|) and
                // aspect = atan2(−dzdx, dzdy) (rows increase southwards), reduced to algebra.
                double shade = (cosZenith + sinZenith * (cosAzimuth * dzdy - sinAzimuth * dzdx)) / Math.Sqrt(1 + dzdx * dzdx + dzdy * dzdy);
                return shade < 0 ? 0 : shade * 255.0;
            });
        }

        /// <summary>
        /// Computes surface curvature using the quadratic-surface method of Zevenbergen, L.W. &amp;
        /// Thorne, C.R., "Quantitative Analysis of Land Surface Topography", Earth Surface
        /// Processes and Landforms 12(1), 1987 — the standard behind Esri's Curvature tool
        /// (though this returns raw units, not &#215;100). A positive value means the surface is
        /// convex (dome/ridge-like) there; negative means concave (bowl/valley-like); zero means
        /// planar. <see cref="CurvatureType.Profile"/>/<see cref="CurvatureType.Plan"/> are
        /// direction-dependent quantities that become undefined at a perfectly flat gradient (no
        /// downslope direction left to measure along/across); there, this reports the average of
        /// the directional formula over every possible approach direction, which has the clean
        /// closed form <c>-(D+E)</c> — exactly half of <see cref="CurvatureType.General"/> — and
        /// happens to also be the exact (not just averaged) value at an isotropic extremum, such
        /// as the apex of a rotationally symmetric hill.
        /// </summary>
        public static Raster Curvature(Raster elevation, double cellSizeX, double cellSizeY, CurvatureType type = CurvatureType.General)
        {
            double cx2 = cellSizeX * cellSizeX, cy2 = cellSizeY * cellSizeY;
            return Compute(elevation, cellSizeX, cellSizeY, (in Window3x3 z) =>
            {
                // z[0..8] row-major 3x3 (Z1..Z9 in Zevenbergen & Thorne's own numbering).
                double d = ((z.Z3 + z.Z5) / 2.0 - z.Z4) / cx2;
                double e = ((z.Z1 + z.Z7) / 2.0 - z.Z4) / cy2;
                double f = (-z.Z0 + z.Z2 + z.Z6 - z.Z8) / (4.0 * cellSizeX * cellSizeY);
                double g = (z.Z5 - z.Z3) / (2.0 * cellSizeX);
                double h = (z.Z1 - z.Z7) / (2.0 * cellSizeY);

                double general = -2.0 * (d + e);
                double gh2 = g * g + h * h;
                if (type == CurvatureType.General) return general;
                if (gh2 < 1e-12) return general / 2.0; // directional average over all approach angles (see remarks)
                return type == CurvatureType.Profile
                    ? -2.0 * (d * g * g + e * h * h + f * g * h) / gh2
                    : -2.0 * (d * h * h + e * g * g - f * g * h) / gh2;
            });
        }

        private delegate double Derive(in Window3x3 z);

        /// <summary>Horn's gradient: z[0..8] = a..i, row-major 3&#215;3 (a b c / d e f / g h i).</summary>
        private static (double Dzdx, double Dzdy) Gradient(in Window3x3 z, double cellSizeX, double cellSizeY, double zFactor) => (
            ((z.Z2 + 2 * z.Z5 + z.Z8) - (z.Z0 + 2 * z.Z3 + z.Z6)) / (8 * cellSizeX) * zFactor,
            ((z.Z6 + 2 * z.Z7 + z.Z8) - (z.Z0 + 2 * z.Z1 + z.Z2)) / (8 * cellSizeY) * zFactor);

        private static Raster Compute(Raster elevation, double cellSizeX, double cellSizeY, Derive derive)
        {
            if (elevation == null) throw new ArgumentNullException(nameof(elevation));
            if (cellSizeX <= 0 || cellSizeY <= 0) throw new ArgumentOutOfRangeException(nameof(cellSizeX), "Cell sizes must be positive.");

            int w = elevation.Width, h = elevation.Height;
            var output = new Raster(w, h, double.NaN);
            ParallelRows.For(h, r =>
            {
                for (int c = 0; c < w; c++)
                    output.SetValueFast(r, c, TryGetWindow(elevation, c, r, out Window3x3 z) ? (float)derive(z) : float.NaN);
            });
            return output;
        }

        /// <summary>Gathers the 3&#215;3 neighbourhood around (col,row), continuing the surface past the edge; <see langword="false"/> if any cell is no-data.</summary>
        private static bool TryGetWindow(Raster raster, int col, int row, out Window3x3 z)
        {
            int width = raster.Width;
            int top = Clamp(row - 1, raster.Height) * width;
            int middle = row * width;
            int bottom = Clamp(row + 1, raster.Height) * width;
            int left = Clamp(col - 1, width);
            int right = Clamp(col + 1, width);
            float[] samples = raster.Samples;

            float z0 = samples[top + left], z1 = samples[top + col], z2 = samples[top + right];
            float z3 = samples[middle + left], z4 = samples[middle + col], z5 = samples[middle + right];
            float z6 = samples[bottom + left], z7 = samples[bottom + col], z8 = samples[bottom + right];

            if (raster.IsNoData(z0) || raster.IsNoData(z1) || raster.IsNoData(z2) ||
                raster.IsNoData(z3) || raster.IsNoData(z4) || raster.IsNoData(z5) ||
                raster.IsNoData(z6) || raster.IsNoData(z7) || raster.IsNoData(z8))
            {
                z = default;
                return false;
            }

            if (left == col || right == col || top == middle || bottom == middle)
            {
                double a = z0, b = z1, c = z2, d = z3, e = z4, f = z5, g = z6, h = z7, i = z8;
                if (left == col) { a = 2 * b - c; d = 2 * e - f; g = 2 * h - i; }
                else if (right == col) { c = 2 * b - a; f = 2 * e - d; i = 2 * h - g; }
                if (top == middle) { a = 2 * d - g; b = 2 * e - h; c = 2 * f - i; }
                else if (bottom == middle) { g = 2 * d - a; h = 2 * e - b; i = 2 * f - c; }
                z = new Window3x3(a, b, c, d, e, f, g, h, i);
                return true;
            }
            z = new Window3x3(z0, z1, z2, z3, z4, z5, z6, z7, z8);
            return true;
        }

        /// <summary>
        /// Stack-only neighbourhood value. The earlier double[9] representation allocated one
        /// managed object per output cell, which dominated both GC traffic and terrain-analysis
        /// time on large rasters.
        /// </summary>
        private readonly struct Window3x3
        {
            public readonly double Z0, Z1, Z2, Z3, Z4, Z5, Z6, Z7, Z8;

            public Window3x3(double z0, double z1, double z2, double z3, double z4, double z5, double z6, double z7, double z8)
            {
                Z0 = z0; Z1 = z1; Z2 = z2;
                Z3 = z3; Z4 = z4; Z5 = z5;
                Z6 = z6; Z7 = z7; Z8 = z8;
            }
        }

        private static int Clamp(int v, int length) => v < 0 ? 0 : v >= length ? length - 1 : v;
    }
}
