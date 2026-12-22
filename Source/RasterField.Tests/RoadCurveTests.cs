using System;
using System.Collections.Generic;
using System.Linq;
using RasterField.Interpolation;
using RasterField.Rasters;
using Xunit;

namespace RasterField.Tests;

public class RoadCurveTests
{
    // An even slope rising 12.5 % to the east.
    private static WorldSurfaceSampler Slope(bool hole = false)
    {
        var raster = new Raster(300, 300);
        for (int r = 0; r < 300; r++)
            for (int c = 0; c < 300; c++) raster[r, c] = hole && c > 150 ? float.NaN : (float)(100 + 0.125 * (c + 0.5) * 5);
        return new WorldSurfaceSampler(SurfaceSampler.BSpline(raster), new RasterGeoReference(300, 300, 0, 5, 0, 1500, 0, -5));
    }

    /// <summary>A 5 % line up the slope: north-east, then doubling back south-east.</summary>
    private static List<(double X, double Y)> Switchback(double x = 500)
    {
        double east = 20 * 0.4, north = 20 * Math.Sqrt(1 - 0.16);
        return Enumerable.Range(0, 31).Select(i => (x + i * east, 700 + Math.Min(i, 30 - i) * north)).ToList();
    }

    // Independent of the builder: the radius seen in the finished points.
    private static double MeasuredRadius(IReadOnlyList<ProfileSample> p)
    {
        double smallest = double.PositiveInfinity;
        for (int i = 1; i < p.Count - 1; i++)
        {
            double a = Math.Atan2(p[i].Y - p[i - 1].Y, p[i].X - p[i - 1].X), b = Math.Atan2(p[i + 1].Y - p[i].Y, p[i + 1].X - p[i].X);
            double turn = Math.Abs(Math.Atan2(Math.Sin(b - a), Math.Cos(b - a)));
            if (turn > 1e-6) smallest = Math.Min(smallest, (p[i + 1].Distance - p[i - 1].Distance) / 2 / turn);
        }
        return smallest;
    }

    [Theory]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(30)]
    public void Switchback_becomes_a_bend_of_the_smallest_radius_with_exact_ends_and_nearly_the_same_grade(double radius)
    {
        var line = Switchback();
        var road = RoadCurve.Create(Slope(), line, new RoadRules { MinimumRadius = radius });
        Assert.Empty(road.Violations);
        Assert.True(road.SmallestRadius >= radius - 1e-6);
        Assert.True(MeasuredRadius(road.Samples) >= radius * 0.99);
        Assert.Equal((line[0], line[^1]), ((road.Samples[0].X, road.Samples[0].Y), (road.Samples[^1].X, road.Samples[^1].Y)));
        Assert.InRange(road.Length, 585, 615);
        Assert.Equal(30, road.GradePercent / 100 * road.Length, 3);
        // The bend spans about two radii across the slope, so half of that rise is cut or filled.
        Assert.InRange(Math.Max(road.MaximumCut, road.MaximumFill), 0, 2 * radius * 0.125);
        // No kinks and no jumps: chords match the chainage.
        for (int i = 1; i < road.Samples.Count; i++)
        {
            var (a, b) = (road.Samples[i - 1], road.Samples[i]);
            Assert.InRange(b.Distance - a.Distance - Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)), -1e-6, 0.05);
        }
    }

    [Fact]
    public void Bend_on_a_gentle_grade_does_not_shorten_the_line_and_lift_its_legs_off_the_ground()
    {
        double east = 20 * 0.08, north = 20 * Math.Sqrt(1 - 0.08 * 0.08); // 1 % on the 12.5 % slope
        var line = Enumerable.Range(0, 61).Select(i => (500 + i * east, 700 + Math.Min(i, 60 - i) * north)).ToList();
        Assert.InRange(RoadCurve.Create(Slope(), line, new RoadRules { MinimumRadius = 20 }).Length, 1180, 1220);
    }

    [Fact]
    public void Gentle_corners_keep_the_largest_fitting_arc_and_a_straight_line_stays_straight()
    {
        var gentle = RoadCurve.Create(Slope(), new[] { (500.0, 500.0), (600.0, 500.0), (700.0, 510.0) }, new RoadRules { MinimumRadius = 12 });
        Assert.True(gentle.SmallestRadius > 900);
        Assert.Equal(0, gentle.Hairpins);
        var straight = RoadCurve.Create(Slope(), new[] { (500.0, 500.0), (700.0, 500.0) }, new RoadRules { MinimumRadius = 12 });
        Assert.True(double.IsPositiveInfinity(straight.SmallestRadius));
        Assert.Equal(200, straight.Length, 9);
    }

    [Fact]
    public void Corner_without_room_is_reported_instead_of_hidden()
    {
        var road = RoadCurve.Create(Slope(), new[] { (500.0, 500.0), (510.0, 500.0), (510.0, 510.0) }, new RoadRules { MinimumRadius = 100 });
        Assert.Contains(road.Violations, v => v.Rule == RoadRule.Radius && v.Limit == 100);
        Assert.True(road.SmallestRadius < 100);
        Assert.Throws<ArgumentOutOfRangeException>(() => RoadCurve.Create(Slope(), Switchback(), new RoadRules { MinimumRadius = 0 }));
        Assert.Throws<ArgumentException>(() => RoadCurve.Create(Slope(hole: true), Switchback(700), new RoadRules { MinimumRadius = 12 }));
    }

    [Theory]
    [InlineData(30, 12, 21)]
    [InlineData(60, 15, 32)]
    public void Transition_curves_let_the_curvature_change_gradually_up_to_each_radius_limit(double radius, double switchback, double parameter)
    {
        var road = RoadCurve.Create(Slope(), Switchback(), new RoadRules { MinimumRadius = radius, SwitchbackRadius = switchback, TransitionParameter = parameter });
        Assert.Empty(road.Violations);
        Assert.InRange(road.SmallestRadius, switchback - 1e-6, radius);
        Assert.InRange(MeasuredRadius(road.Samples), switchback * 0.98, 1e9);
        // In a clothoid dk/ds = 1 / A²; switchbacks scale A with the radius.
        double steepest = 1 / Math.Pow(parameter * switchback / radius, 2);
        var p = road.Samples;
        double Heading(int i) => Math.Atan2(p[i + 1].Y - p[i].Y, p[i + 1].X - p[i].X);
        double Curvature(int i) { double t = Heading(i) - Heading(i - 1); return Math.Atan2(Math.Sin(t), Math.Cos(t)) / ((p[i + 1].Distance - p[i - 1].Distance) / 2); }
        for (int i = 2; i < p.Count - 1; i++)
            Assert.InRange(Math.Abs(Curvature(i) - Curvature(i - 1)) / ((p[i + 1].Distance - p[i - 2].Distance) / 2), 0, steepest * 1.35);
    }

    [Fact]
    public void Every_broken_rule_is_listed_with_its_value_and_limit()
    {
        // Nearly all of this short line is a tight curve, so no straight can make up for a gentler grade there.
        var road = RoadCurve.Create(Slope(), new[] { (500.0, 500.0), (540.0, 500.0), (540.0, 540.0) }, new RoadRules { MinimumRadius = 30, MaximumGradePercent = 8, CurveGradeReductionPercent = 30 });
        var grade = Assert.Single(road.Violations);
        Assert.Equal((RoadRule.CurveGrade, 5.6), (grade.Rule, Math.Round(grade.Limit, 9)));
        Assert.Equal(road.GradePercent, road.CurveGradePercent);
        Assert.Equal(road.GradePercent, grade.Value, 9);
        Assert.Contains(RoadCurve.Create(Slope(), Switchback(), new RoadRules { MinimumRadius = 30, MaximumEarthwork = 0.5 }).Violations, v => v.Rule == RoadRule.Earthwork && v.Value > 0.5 && v.Limit == 0.5);
        Assert.Contains(RoadCurve.Create(Slope(), Switchback(), new RoadRules { MinimumRadius = 30, MaximumGradePercent = 4 }).Violations, v => v.Rule == RoadRule.MaximumGrade);
        Assert.Contains(RoadCurve.Create(Slope(), Switchback(), new RoadRules { MinimumRadius = 30, MinimumGradePercent = 6 }).Violations, v => v.Rule == RoadRule.MinimumGrade);
        // Two opposite corners 60 m apart cannot have 100 m between them; both still become curves.
        var zigzag = RoadCurve.Create(Slope(), new[] { (500.0, 500.0), (600.0, 500.0), (640.0, 545.0), (740.0, 545.0) }, new RoadRules { MinimumRadius = 12, MinimumStraight = 100 });
        Assert.Contains(zigzag.Violations, v => v.Rule == RoadRule.Straight && v.Value < 100);
        Assert.True(MeasuredRadius(zigzag.Samples) >= 11.9);
        Assert.Throws<ArgumentOutOfRangeException>(() => RoadCurve.Create(Slope(), Switchback(), new RoadRules { MaximumEarthwork = -1 }));
    }

    [Fact]
    public void Two_point_search_lowers_the_grade_only_in_tight_curves()
    {
        var rules = new RoadRules { MinimumRadius = 30, SwitchbackRadius = 12, TransitionParameter = 21, MaximumGradePercent = 8, CurveGradeReductionPercent = 30, MaximumEarthwork = 5 };
        var found = NeutralConnector.Connect(Slope(), 400, 700, 800, 700, 8, 20, 5000, rules: rules);
        Assert.Empty(found.Road!.Violations);
        Assert.Equal(5.6, found.Road.CurveGradePercent, 9); // 70 % of 8 %
        Assert.InRange(found.Road.GradePercent, 5.7, 8);
        Assert.True(found.Road.Length < 50 / 0.056); // shorter than with 5.6 % all the way
        Assert.Equal((800.0, 700.0), (found.Road.Samples[^1].X, found.Road.Samples[^1].Y));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Grade_line_is_gentler_in_the_tight_curve_with_rounded_changes_and_exact_ends(bool downhill)
    {
        var line = Switchback();
        if (downhill) line.Reverse();
        var road = RoadCurve.Create(Slope(), line, new RoadRules
            { MinimumRadius = 30, SwitchbackRadius = 15, TransitionParameter = 21, MaximumGradePercent = 6, CurveGradeReductionPercent = 30, CrestRadius = 1000, SagRadius = 1500 });
        Assert.Empty(road.Violations);
        Assert.Equal(downhill ? -4.2 : 4.2, road.CurveGradePercent, 9);
        Assert.InRange(Math.Abs(road.GradePercent), 5, 6);
        var (p, z) = (road.Samples, road.GradeLine);
        Assert.Equal(p[0].Value!.Value, z[0].Value!.Value, 3);
        Assert.Equal(p[^1].Value!.Value, z[^1].Value!.Value, 3);

        double Slope10(int i) { int j = Enumerable.Range(i, z.Count - i).First(k => z[k].Distance >= z[i].Distance + 10); return (z[j].Value!.Value - z[i].Value!.Value) / (z[j].Distance - z[i].Distance) * 100; }
        int changes = 0;
        for (int i = 1; i < z.Count && z[i].Distance < road.Length - 25; i++)
        {
            Assert.InRange(Math.Abs(Slope10(i)), 4.2 - 0.01, Math.Abs(road.GradePercent) + 0.01);
            // The vertical radius seen in the finished grade line; convex where the grade falls.
            int j = Enumerable.Range(i, z.Count - i).First(k => z[k].Distance >= z[i].Distance + 10);
            double bend = (Slope10(j) - Slope10(i)) / 100 / (z[j].Distance - z[i].Distance);
            if (Math.Abs(bend) > 1e-4) changes++;
            Assert.InRange(bend, -1 / 1000.0 * 1.03, 1 / 1500.0 * 1.03);
            // Inside the tight curve only the reduced grade is allowed.
            double turn = Math.Atan2(p[i + 1].Y - p[i].Y, p[i + 1].X - p[i].X) - Math.Atan2(p[i].Y - p[i - 1].Y, p[i].X - p[i - 1].X);
            if (Math.Abs(Math.Atan2(Math.Sin(turn), Math.Cos(turn))) / (p[i + 1].Distance - p[i].Distance) > 1 / 90.0)
                Assert.Equal(4.2, Math.Abs(z[i + 1].Value!.Value - z[i].Value!.Value) / (z[i + 1].Distance - z[i].Distance) * 100, 1);
        }
        Assert.True(changes > 0);
    }

    [Fact]
    public void Road_with_a_gentler_curve_grade_is_moved_sideways_onto_the_ground()
    {
        // The straights climb more than the 5 % line, so unmoved legs would leave the ground by up to half a metre.
        var road = RoadCurve.Create(Slope(), Switchback(), new RoadRules { MinimumRadius = 30, SwitchbackRadius = 15, MaximumGradePercent = 6, CurveGradeReductionPercent = 30 });
        Assert.Empty(road.Violations);
        Assert.NotEqual(road.GradePercent, road.CurveGradePercent);
        Assert.Equal((500.0, 700.0), (road.Samples[0].X, road.Samples[0].Y));
        double OffGround(double from, double to) => road.Samples.Zip(road.GradeLine).Where(p => p.First.Distance >= from && p.First.Distance <= to).Average(p => Math.Abs(p.First.Value!.Value - p.Second.Value!.Value));
        Assert.InRange(OffGround(0, 200), 0, 0.1);
        Assert.InRange(OffGround(road.Length - 200, road.Length), 0, 0.1);
    }

    [Fact]
    public void Two_point_search_picks_the_road_with_less_earth_to_move()
    {
        var raster = new Raster(300, 300);
        for (int r = 0; r < 300; r++)
            for (int c = 0; c < 300; c++) raster[r, c] = (float)(100 + 0.5 * c + 3 * Math.Sin(c / 17.0) * Math.Sin(r / 13.0));
        var surface = new WorldSurfaceSampler(SurfaceSampler.BSpline(raster), new RasterGeoReference(300, 300, 0, 5, 0, 1500, 0, -5));
        RoadRules Rules(double platform) => new() { MinimumRadius = 30, SwitchbackRadius = 12, MaximumGradePercent = 8, MaximumEarthwork = 6, PlatformWidth = platform, CutSlope = 1.5, FillSlope = 1.5 };
        double Volume(double y, double platform)
        {
            var road = NeutralConnector.Connect(surface, 300, y, 800, y, 8, 20, 1200, rules: Rules(platform)).Road!;
            var volumes = RoadEarthwork.Measure(surface, road, Rules(8))!;
            return road.Violations.Count * 1e9 + volumes.Cut + volumes.Fill;
        }
        var pairs = Enumerable.Range(7, 2).Select(i => i * 100).Select(y => (Blind: Volume(y, 0), Least: Volume(y, 8))).ToList();
        Assert.All(pairs, p => Assert.True(p.Least <= p.Blind));
        Assert.Contains(pairs, p => p.Least < p.Blind * 0.95);
    }
}
