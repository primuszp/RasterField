using System;
using System.Collections.Generic;
using System.Linq;
using RasterField.Rasters;
using Xunit;

namespace RasterField.Tests;

public sealed class SkidTrailPlannerTests
{
    private const int Size = 121; // 600 m in 5 m cells, cell centres on whole multiples of 5
    private static readonly RasterGeoReference Geo = new(Size, Size, -2.5, 5, 0, 602.5, 0, -5);
    private static readonly (double X, double Y)[] Road = { (0, 0), (600, 0) };

    /// <summary>A hillside rising to the north with the road along its foot.</summary>
    private static Raster Hillside(double slope, Func<double, double, bool>? missing = null)
    {
        var raster = new Raster(Size, Size, -9999);
        for (int r = 0; r < Size; r++)
            for (int c = 0; c < Size; c++) raster[r, c] = missing?.Invoke(c * 5, 600 - r * 5) == true ? -9999 : (float)((600 - r * 5) * slope);
        return raster;
    }

    private static IReadOnlyList<SkidTrail> Plan(Raster terrain, double grade = 30, double length = 400, IReadOnlyList<(double X, double Y)>? area = null) =>
        SkidTrailPlanner.Plan(terrain, Geo, new[] { Road }, area == null ? null : new[] { area }, new SkidTrailOptions { Reach = 20, MaximumGradePercent = grade, MaximumLength = length });

    [Fact]
    public void Trails_climb_straight_up_the_slope_two_reaches_apart()
    {
        var trails = Plan(Hillside(0.2), area: new[] { (100.0, 0.0), (500.0, 0.0), (500.0, 300.0), (100.0, 300.0) });
        Assert.InRange(trails.Count, 10, 14); // 400 m of road, 30 to 40 m apart
        Assert.All(trails, t =>
        {
            Assert.Equal(0, t.Points[0].Y, 6); // exactly on the road
            Assert.InRange(t.DistanceToRoad, 60, 400);
            Assert.True(Math.Abs(t.Points[^1].X - t.Points[0].X) < 0.2 * t.Length);
        });
    }

    [Fact]
    public void Steep_ground_is_climbed_obliquely_within_the_grade_and_the_longest_way()
    {
        var trails = Plan(Hillside(0.5));
        Assert.NotEmpty(trails);
        foreach (var t in trails)
        {
            Assert.InRange(t.DistanceToRoad, 0, 400);
            foreach (var (a, b) in t.Points.Zip(t.Points.Skip(1)))
                Assert.True(Math.Abs(b.Y - a.Y) * 0.5 <= 0.3 * Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)) + 1e-6);
        }
        Assert.Empty(Plan(Hillside(0.5), length: 50));
    }

    [Fact]
    public void Trails_go_round_missing_terrain_and_every_one_joins_the_network()
    {
        bool Lake(double x, double y) => x is > 200 and < 400 && y is > 100 and < 200;
        var trails = Plan(Hillside(0.1, Lake), length: 700);
        var nodes = new HashSet<(double, double)>();
        foreach (var t in trails)
        {
            Assert.True(t.Points[0].Y == 0 || nodes.Contains(t.Points[0]));
            Assert.All(t.Points, p => Assert.False(Lake(p.X, p.Y)));
            nodes.UnionWith(t.Points);
        }
        Assert.Contains(trails, t => t.Points.Any(p => p.X is > 220 and < 380 && p.Y > 200)); // the ground behind the lake is reached
        Assert.Throws<ArgumentOutOfRangeException>(() => Plan(Hillside(0.1), grade: 0));
        Assert.Throws<ArgumentException>(() => SkidTrailPlanner.Plan(Hillside(0.1), Geo, new[] { Road }, null, new SkidTrailOptions { Reach = 3 }));
    }
}
