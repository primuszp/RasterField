using System;
using System.Linq;
using System.Threading;
using RasterField.Interpolation;
using RasterField.Rasters;
using Xunit;

namespace RasterField.Tests;

public class NeutralConnectorTests
{
    private static WorldSurfaceSampler Terrain(Func<double, double, double> z, int size = 300, double cell = 5)
    {
        var raster = new Raster(size, size);
        for (int r = 0; r < size; r++)
            for (int c = 0; c < size; c++) raster[r, c] = (float)z((c + 0.5) * cell, (size - r - 0.5) * cell);
        return new WorldSurfaceSampler(SurfaceSampler.BSpline(raster), new RasterGeoReference(size, size, 0, cell, 0, size * cell, 0, -cell));
    }

    private static double Hills(double x, double y) => 260 + 90 * Math.Sin(x / 520) * Math.Cos(y / 430) + 45 * Math.Sin(x / 210 + 1) * Math.Sin(y / 260);

    [Theory]
    [InlineData(20)]
    [InlineData(50)]
    public void Long_connection_has_one_uniform_grade_within_the_limit_and_exact_ends(double step)
    {
        var surface = Terrain(Hills);
        var result = NeutralConnector.Connect(surface, 200, 300, 900, 700, 8, step, 8000);
        Assert.Equal(NeutralConnectionStatus.Success, result.Status);
        var session = result.Session!;
        Assert.InRange(Math.Abs(session.GradePercent), 0.01, 8 * (1 + 1e-9));
        Assert.Equal((200.0, 300.0), (session.Vertices[0].X, session.Vertices[0].Y));
        Assert.Equal((900.0, 700.0), (session.End.X, session.End.Y));
        Assert.True(session.End.Distance > 806); // longer than the straight line
        // Independent check: every vertex is on the terrain and on the one grade line.
        foreach (var v in session.Vertices)
        {
            Assert.Equal(surface.Sample(v.X, v.Y).Value!.Value, v.Elevation, 5);
            Assert.Equal(session.Vertices[0].Elevation + v.Distance * session.GradePercent / 100, v.Elevation, 5);
        }
        Assert.All(session.Segments.Take(session.Segments.Count - 1).Zip(session.Vertices.Skip(1), (_, v) => v.Distance / step), n => Assert.Equal(Math.Round(n), n, 6));
    }

    [Fact]
    public void Steep_slope_needs_switchbacks_and_the_reverse_direction_only_flips_the_sign()
    {
        var surface = Terrain((x, _) => 100 + 0.125 * x);
        // 12.5 % straight up; at most 5 % allowed, so at least 2.5 times the direct distance.
        var up = NeutralConnector.Connect(surface, 400, 700, 700, 700, 5, 20, 5000).Session!;
        Assert.InRange(up.GradePercent, 4, 5 + 1e-9);
        Assert.InRange(up.End.Distance, 750 - 1e-6, 940);
        var down = NeutralConnector.Connect(surface, 700, 700, 400, 700, 5, 20, 5000).Session!;
        Assert.InRange(down.GradePercent, -5 - 1e-9, -4);
    }

    [Fact]
    public void Failures_are_explicit_and_cancellation_is_honoured()
    {
        var surface = Terrain((x, _) => 100 + 0.125 * x);
        Assert.Equal(NeutralConnectionStatus.LengthLimit, NeutralConnector.Connect(surface, 400, 700, 700, 700, 5, 20, 700).Status);
        Assert.Equal(NeutralConnectionStatus.EndpointNoData, NeutralConnector.Connect(surface, 400, 700, 9000, 700, 5, 20, 7000).Status);
        Assert.Equal(NeutralConnectionStatus.CoincidentEndpoints, NeutralConnector.Connect(surface, 400, 700, 401, 700, 5, 20, 700).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => NeutralConnector.Connect(surface, 400, 700, 700, 700, 0, 20, 700));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => NeutralConnector.Connect(surface, 400, 700, 700, 700, 5, 20, 5000, cts.Token));
    }

    [Fact]
    public void Points_on_one_level_are_joined_by_a_level_line_on_flat_and_sloping_ground()
    {
        var slope = NeutralConnector.Connect(Terrain((x, _) => 100 + 0.125 * x), 700, 300, 700, 710, 5, 20, 2000).Session!;
        Assert.Equal(0, slope.GradePercent); Assert.Equal(410, slope.End.Distance, 4);
        var flat = NeutralConnector.Connect(Terrain((_, _) => 100), 300, 300, 700, 600, 5, 20, 2000).Session!;
        Assert.Equal(500, flat.End.Distance, 4);
    }

    [Fact]
    public void Guide_runs_far_ahead_without_changing_the_trial_and_every_point_can_be_accepted()
    {
        var session = new NeutralDesignSession(Terrain((x, _) => 100 + 0.125 * x), 500, 700, 5, 20);
        long revision = session.Revision;
        var guides = session.FindCandidates().Candidates.Select(c => session.Guide(c, 600)).ToArray();
        Assert.Equal(2, guides.Length);
        Assert.All(guides, g => Assert.Equal(30, g.Count));
        Assert.Equal(revision, session.Revision);
        Assert.Single(session.Vertices);
        foreach (var point in guides[0]) Assert.True(session.Accept(session.Assess(point)));
        Assert.Equal(600, session.End.Distance, 6);
        Assert.Equal(session.Vertices[0].Elevation + 30, session.End.Elevation, 5);
    }
}
