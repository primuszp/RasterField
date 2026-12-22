using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Operation.Overlay;
using RasterField.Rasters;
using RasterField.Vectors;
using Xunit;

namespace RasterField.Tests;

public sealed class ZoneGeometryTests
{
    private static ErvDocument Document(params VectorObject[] objects)
    {
        var document = ErvDocument.Create("RAW", "RAW");
        foreach (var o in objects) document.Objects.Add(o);
        return document;
    }

    private static T Shape<T>(params (double X, double Y)[] points) where T : VectorPolyObject, new()
    {
        var shape = new T();
        foreach (var p in points) shape.Points.Add(p);
        return shape;
    }

    private static VectorPolygon Square(double x, double y, double size) =>
        Shape<VectorPolygon>((x, y), (x + size, y), (x + size, y + size), (x, y + size));

    private static List<VectorPolygon> Polygons(string wkt, double distance = 0) => ZoneGeometry.ToPolygons(ZoneGeometry.Buffer(wkt, distance), "m").ToList();

    private static double Area(VectorPolygon p) => Math.Abs(p.Points.Zip(p.Points.Skip(1).Append(p.Points[0]), (a, b) => a.X * b.Y - b.X * a.Y).Sum() / 2);

    private static bool Inside(VectorPolygon ring, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = ring.Points.Count - 1; i < ring.Points.Count; j = i++)
        {
            var (a, b) = (ring.Points[i], ring.Points[j]);
            if (a.Y > y != b.Y > y && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    [Fact]
    public void Buffer_covers_exactly_the_points_within_the_distance()
    {
        // A closed loop with a tail that crosses it, at national-grid coordinates: overlaps, a crossing and two holes.
        var line = Shape<VectorPolyline>((650000, 240000), (650200, 240000), (650200, 240150), (650000, 240150), (650000, 240000), (650260, 240110));
        var zone = Assert.Single(Polygons(ZoneGeometry.Lines(Document(line))!, 15));
        var random = new Random(1);
        int within = 0;
        for (int i = 0; i < 4000; i++)
        {
            double x = 649970 + random.NextDouble() * 320, y = 239970 + random.NextDouble() * 210;
            double distance = line.Points.Zip(line.Points.Skip(1), (a, b) =>
            {
                double dx = b.X - a.X, dy = b.Y - a.Y, t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
                return Math.Sqrt(Math.Pow(x - a.X - t * dx, 2) + Math.Pow(y - a.Y - t * dy, 2));
            }).Min();
            if (Math.Abs(distance - 15) < 0.05) continue; // arcs are drawn with short chords
            Assert.Equal(distance < 15, Inside(zone, x, y));
            if (distance < 15) within++;
        }
        Assert.InRange(within, 1000, 3000);
    }

    [Theory]
    [InlineData((int)SpatialFunction.Union, 175)]
    [InlineData((int)SpatialFunction.Intersection, 25)]
    [InlineData((int)SpatialFunction.Difference, 75)]
    public void Zones_are_joined_intersected_and_subtracted(int operation, double area)
    {
        var a = ZoneGeometry.Zones(Document(Square(0, 0, 10)));
        var b = ZoneGeometry.Zones(Document(Square(5, 5, 10)));
        Assert.Equal(area, Polygons(ZoneGeometry.Combine(a, b, (SpatialFunction)operation)).Sum(Area), 6);
    }

    [Fact]
    public void Hole_survives_layers_statistics_and_further_operations()
    {
        var outer = ZoneGeometry.Zones(Document(Square(0, 0, 20)));
        var inner = ZoneGeometry.Zones(Document(Square(5, 5, 4), Square(12, 6, 4)));
        var ring = Assert.Single(Polygons(ZoneGeometry.Combine(outer, inner, SpatialFunction.Difference)));
        Assert.Equal(368, Area(ring), 6);
        var raster = new Raster(20, 20);
        for (int y = 0; y < 20; y++) for (int x = 0; x < 20; x++) raster[y, x] = 1;
        Assert.Equal(368, ZonalStatistics.Compute(raster, ErsDocument.Create(raster, 0, 20, 1, 1).GeoReference, ring.Points.ToList()).Count);
        // The ring read back is the same area: filling the holes again gives the full square.
        Assert.Equal(400, Polygons(ZoneGeometry.Combine(ZoneGeometry.Zones(Document(ring)), inner, SpatialFunction.Union)).Sum(Area), 6);
        // Holes imported from GeoJSON are separate polygons marked by their attribute.
        var hole = Square(5, 5, 4);
        hole.Attribute = "parcel (hole)";
        Assert.Equal(384, ZoneGeometry.Zones(Document(Square(0, 0, 20), hole)).Area, 6);
    }

    [Fact]
    public void Nothing_in_common_gives_no_polygon() =>
        Assert.Empty(Polygons(ZoneGeometry.Combine(ZoneGeometry.Zones(Document(Square(0, 0, 1))), ZoneGeometry.Zones(Document(Square(1, 0, 1))), SpatialFunction.Intersection)));
}
