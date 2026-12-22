using System;
using System.Threading;
using RasterField.Interpolation;

namespace RasterField.Rasters
{
    /// <summary>
    /// Cut and fill of a road axis from cross-sections: a level platform with side slopes down or up to the terrain.
    /// The volume between neighbouring sections is their mean area times the length; in curves every strip of a
    /// section counts with the length of its own path, so the inside weighs less than the outside.
    /// </summary>
    public sealed class RoadEarthwork
    {
        // shortcut: side slopes are followed for 50 m and legs that lie closer than their slopes count twice; needs a merged surface when that matters.
        private const double Reach = 50, Step = 0.5;

        private RoadEarthwork(double cut, double fill, double incomplete) { Cut = cut; Fill = fill; IncompleteLength = incomplete; }

        /// <summary>Volume to excavate, in cubic metres of undisturbed ground.</summary>
        public double Cut { get; }
        /// <summary>Volume to fill, in cubic metres.</summary>
        public double Fill { get; }
        /// <summary>Length of road where a side slope does not reach the terrain or terrain is missing, so the volumes are too small.</summary>
        public double IncompleteLength { get; }

        /// <summary>Measures the road with the platform and slopes in <paramref name="rules"/>; null when the platform has no width.</summary>
        public static RoadEarthwork? Measure(WorldSurfaceSampler surface, RoadCurve road, RoadRules rules, CancellationToken token = default)
        {
            if (surface == null) throw new ArgumentNullException(nameof(surface));
            if (road == null) throw new ArgumentNullException(nameof(road));
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            rules.Validate();
            if (rules.PlatformWidth <= 0) return null;

            var p = road.Samples;
            double cut = 0, fill = 0, incomplete = 0;
            (double Cut, double Fill, bool Complete) previous = default;
            for (int i = 0; i < p.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var section = Section(i);
                if (i > 0)
                {
                    double length = p[i].Distance - p[i - 1].Distance;
                    cut += (previous.Cut + section.Cut) / 2 * length;
                    fill += (previous.Fill + section.Fill) / 2 * length;
                    if (!previous.Complete || !section.Complete) incomplete += length;
                }
                previous = section;
            }
            return new RoadEarthwork(cut, fill, incomplete);

            (double Cut, double Fill, bool Complete) Section(int i)
            {
                int a = Math.Max(i - 1, 0), b = Math.Min(i + 1, p.Count - 1);
                double before = Math.Atan2(p[i].Y - p[a].Y, p[i].X - p[a].X), after = Math.Atan2(p[b].Y - p[i].Y, p[b].X - p[i].X);
                if (a == i) before = after;
                if (b == i) after = before;
                double turn = Math.Atan2(Math.Sin(after - before), Math.Cos(after - before));
                double curvature = a == i || b == i ? 0 : turn / ((p[b].Distance - p[a].Distance) / 2);
                double heading = before + turn / 2, level = road.GradeLine[i].Value!.Value, cutArea = 0, fillArea = 0;
                bool complete = true;
                foreach (int side in new[] { -1, 1 })
                {
                    double half = rules.PlatformWidth / 2, offset = 0;
                    double? height = Height(0);
                    while (height.HasValue && offset < half)
                    {
                        double next = Math.Min(half, offset + Step);
                        var there = Height(next);
                        if (there.HasValue) Add(offset, height.Value, next, there.Value);
                        offset = next; height = there;
                    }
                    if (!height.HasValue) { complete = false; continue; }

                    int sign = Math.Sign(height.Value);
                    double run = sign > 0 ? rules.CutSlope : rules.FillSlope;
                    if (run <= 0) continue; // a retaining wall
                    while (height.HasValue && height.Value * sign > 0 && offset < half + Reach)
                    {
                        double next = offset + Step;
                        var there = Height(next) - sign * (next - half) / run;
                        if (there.HasValue)
                        {
                            double end = there.Value * sign >= 0 ? next : offset + Step * height.Value / (height.Value - there.Value);
                            Add(offset, height.Value, end, there.Value * sign >= 0 ? there.Value : 0);
                        }
                        offset = next; height = there;
                    }
                    if (!height.HasValue || height.Value * sign > 0) complete = false;

                    // Terrain above the platform level.
                    double? Height(double distance)
                    {
                        var s = surface.Sample(p[i].X - side * distance * Math.Sin(heading), p[i].Y + side * distance * Math.Cos(heading));
                        return s.IsValid && s.Flags == SurfaceSampleFlags.None ? s.Value - level : null;
                    }

                    void Add(double from, double h0, double to, double h1)
                    {
                        if (h0 * h1 < 0)
                        {
                            double zero = from + (to - from) * h0 / (h0 - h1);
                            Add(from, h0, zero, 0); Add(zero, 0, to, h1);
                            return;
                        }
                        double area = (h0 + h1) / 2 * (to - from) * Math.Max(0, 1 - curvature * side * (from + to) / 2);
                        if (area > 0) cutArea += area; else fillArea -= area;
                    }
                }
                return (cutArea, fillArea, complete);
            }
        }
    }
}
