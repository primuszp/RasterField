using System;
using RasterField.Interpolation;
using RasterField.Rasters;
using Xunit;

namespace RasterField.Tests;

public class RoadEarthworkTests
{
    private static WorldSurfaceSampler Surface(Func<double, double, double> height)
    {
        var raster = new Raster(300, 300);
        for (int r = 0; r < 300; r++)
            for (int c = 0; c < 300; c++) raster[r, c] = (float)height((c + 0.5) * 2, 600 - (r + 0.5) * 2);
        return new WorldSurfaceSampler(SurfaceSampler.BSpline(raster), new RasterGeoReference(300, 300, 0, 2, 0, 600, 0, -2));
    }

    private static RoadRules Rules(double platform = 8, double cut = 1.5, double fill = 2) =>
        new() { MinimumRadius = 40, PlatformWidth = platform, CutSlope = cut, FillSlope = fill };

    private static RoadEarthwork Measure(WorldSurfaceSampler surface, RoadRules rules, params (double, double)[] line) =>
        RoadEarthwork.Measure(surface, RoadCurve.Create(surface, line, rules), rules)!;

    [Fact]
    public void Even_cross_slope_matches_the_triangles_worked_out_by_hand()
    {
        // 20 % across the road, level along it. Half platform 4 m: 0.8 m at the edge, area a·b·c by similar triangles.
        double Half(double run) => 0.2 * 16 / 2 / (1 - 0.2 * run);
        var volumes = Measure(Surface((_, y) => 0.2 * y), Rules(), (200, 300), (400, 300));
        Assert.InRange(volumes.Cut, 200 * Half(1.5) * 0.995, 200 * Half(1.5) * 1.005);
        Assert.InRange(volumes.Fill, 200 * Half(2) * 0.995, 200 * Half(2) * 1.005);
        Assert.Equal(0, volumes.IncompleteLength);
        // Vertical walls leave only the platform.
        Assert.InRange(Measure(Surface((_, y) => 0.2 * y), Rules(cut: 0, fill: 0), (200, 300), (400, 300)).Cut, 319, 321);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Ridge_and_valley_are_all_cut_or_all_fill(int sign)
    {
        // 3 m high between chainage 60 and 140 with 20 m ramps; the exact trapezium area is 8h + 1.5h² or 8h + 2h².
        double H(double x) => 3 * Math.Clamp(Math.Min(x - 240, 360 - x) / 20, 0, 1);
        var volumes = Measure(Surface((x, _) => sign * H(x)), Rules(), (200, 300), (400, 300));
        double run = sign > 0 ? 1.5 : 2, expected = 80 * (24 + run * 9) + 2 * 20 * (8 * 3 / 2.0 + run * 9 / 3);
        Assert.InRange(sign > 0 ? volumes.Cut : volumes.Fill, expected * 0.98, expected * 1.02);
        Assert.InRange(sign > 0 ? volumes.Fill : volumes.Cut, 0, expected * 0.01);
    }

    [Fact]
    public void Curved_road_matches_a_cell_by_cell_sum_over_the_ground_plan()
    {
        double Ground(double x, double y) => 0.15 * x + 0.1 * y + 2 * Math.Sin(x / 25);
        var surface = Surface(Ground);
        var road = RoadCurve.Create(surface, new[] { (200.0, 300.0), (320.0, 300.0), (320.0, 420.0) }, Rules());
        Assert.InRange(road.SmallestRadius, 40, 130);
        var volumes = RoadEarthwork.Measure(surface, road, Rules())!;

        const double Cell = 0.5;
        double cut = 0, fill = 0;
        var p = road.Samples;
        for (double x = 170; x < 370; x += Cell)
            for (double y = 250; y < 450; y += Cell)
            {
                double nearest = double.MaxValue, level = 0;
                for (int i = 1; i < p.Count; i++)
                {
                    double dx = p[i].X - p[i - 1].X, dy = p[i].Y - p[i - 1].Y, t = ((x - p[i - 1].X) * dx + (y - p[i - 1].Y) * dy) / (dx * dx + dy * dy);
                    if ((i == 1 && t < 0) || (i == p.Count - 1 && t > 1)) continue; // beyond the ends
                    t = Math.Clamp(t, 0, 1);
                    double d = Math.Sqrt(Math.Pow(x - p[i - 1].X - t * dx, 2) + Math.Pow(y - p[i - 1].Y - t * dy, 2));
                    if (d < nearest) { nearest = d; level = road.GradeLine[i - 1].Value!.Value * (1 - t) + road.GradeLine[i].Value!.Value * t; }
                }
                double beyond = Math.Max(0, nearest - 4), height = Ground(x, y) - level;
                cut += Math.Max(0, height - beyond / 1.5) * Cell * Cell;
                fill += Math.Max(0, -height - beyond / 2) * Cell * Cell;
            }
        Assert.True(cut > 500 && fill > 500);
        Assert.InRange(volumes.Cut / cut, 0.98, 1.02);
        Assert.InRange(volumes.Fill / fill, 0.98, 1.02);
    }

    [Fact]
    public void Slope_that_never_meets_the_terrain_is_reported_and_no_width_means_no_volumes()
    {
        // Terrain rising 1:1 is steeper than the 1:1.5 slope.
        Assert.InRange(Measure(Surface((_, y) => y), Rules(), (200, 300), (400, 300)).IncompleteLength, 199, 201);
        var surface = Surface((_, y) => 0.2 * y);
        var rules = Rules(platform: 0);
        Assert.Null(RoadEarthwork.Measure(surface, RoadCurve.Create(surface, new[] { (200.0, 300.0), (400.0, 300.0) }, rules), rules));
    }
}
