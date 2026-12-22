using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.IO;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using RasterField.Vectors;

namespace RasterField
{
    /// <summary>Buffer zones around lines and set operations between zones, in world coordinates.</summary>
    internal static class ZoneGeometry
    {
        /// <summary>The lines of a layer as WKT, or null when it has none.</summary>
        public static string? Lines(ErvDocument document)
        {
            var lines = document.Objects.OfType<VectorPolyline>().Where(l => !l.Page && l.Points.Count >= 2)
                .Select(l => new LineString(l.Points.Select(p => new Coordinate(p.X, p.Y)).ToArray())).ToArray();
            return lines.Length == 0 ? null : new MultiLineString(lines).AsText();
        }

        /// <summary>A <see cref="Lines"/> text without any line.</summary>
        public const string NoLines = "MULTILINESTRING EMPTY";

        /// <summary>Whether two <see cref="Lines"/> texts meet, within a metre.</summary>
        public static bool Touch(string a, string b) => new WKTReader().Read(a).IsWithinDistance(new WKTReader().Read(b), 1);

        /// <summary>The lines of two <see cref="Lines"/> texts together.</summary>
        public static string JoinLines(string a, string b) => new MultiLineString(LineStrings(a).Concat(LineStrings(b)).ToArray()).AsText();

        /// <summary>The vertices of each line of a <see cref="Lines"/> text.</summary>
        public static IEnumerable<IReadOnlyList<(double X, double Y)>> LinePoints(string wkt) => LineStrings(wkt).Select(l => l.Coordinates.Select(c => (c.X, c.Y)).ToList());

        /// <summary>Total length of the lines inside an area.</summary>
        public static double Length(string wkt, Geometry area) => LineStrings(wkt).Sum(l => OverlayNGRobust.Overlay(l, area, SpatialFunction.Intersection).Length);

        private static IEnumerable<LineString> LineStrings(string wkt) => LinearComponentExtracter.GetLines(new WKTReader().Read(wkt)).Cast<LineString>();

        /// <summary>Whether a layer has polygons to work with.</summary>
        public static bool HasZones(ErvDocument document) => document.Objects.Any(o => o is VectorPolygon or VectorMapPolygon or VectorBox);

        /// <summary>The area covered by a layer's polygons and boxes; GeoJSON holes are taken out.</summary>
        public static Geometry Zones(ErvDocument document)
        {
            var solid = new List<Geometry>();
            var holes = new List<Geometry>();
            void Add(IEnumerable<(double X, double Y)> points, bool hole)
            {
                var ring = points.Select(p => new Coordinate(p.X, p.Y)).ToList();
                if (ring.Count < 3) return;
                if (!ring[0].Equals2D(ring[^1])) ring.Add(ring[0].Copy());
                if (ring.Count < 4) return;
                (hole ? holes : solid).Add(GeometryFixer.Fix(new Polygon(new LinearRing(ring.ToArray()))));
            }
            foreach (var o in document.Objects)
            {
                if (o is VectorPolygon or VectorMapPolygon && o is VectorPolyObject { Page: false } p)
                    Add(p.Points, p.Attribute?.EndsWith(" (hole)", StringComparison.Ordinal) == true); // GeoJsonFormat marks holes this way
                else if (o is VectorBox { Page: false } b)
                    Add(new[] { (b.Ltx, b.Lty), (b.Rbx, b.Lty), (b.Rbx, b.Rby), (b.Ltx, b.Rby) }, false);
            }
            return OverlayNGRobust.Overlay(Union(solid), Union(holes), SpatialFunction.Difference);
        }

        private static Geometry Union(List<Geometry> parts) =>
            parts.Count == 0 ? Polygon.Empty : OverlayNGRobust.Union((IEnumerable<Geometry>)parts);

        /// <summary>Joins, intersects or subtracts two areas; only areas remain, touching edges and points are dropped.</summary>
        public static string Combine(Geometry a, Geometry b, SpatialFunction operation) =>
            Areas(OverlayNGRobust.Overlay(a, b, operation)).AsText();

        /// <summary>Everything within <paramref name="distance"/> of the geometry, with round ends and corners.</summary>
        public static MultiPolygon Buffer(string wkt, double distance) => Areas(new WKTReader().Read(wkt).Buffer(distance, 16));

        private static MultiPolygon Areas(Geometry geometry) => new(PolygonExtracter.GetPolygons(geometry).Cast<Polygon>().Where(p => !p.IsEmpty).ToArray());

        /// <summary>One drawable polygon per separate area.</summary>
        public static IEnumerable<VectorPolygon> ToPolygons(MultiPolygon areas, string unit)
        {
            foreach (Polygon area in areas.Geometries.Cast<Polygon>())
            {
                var polygon = new VectorPolygon { Fill = 1, Attribute = area.Area.ToString("N0", CultureInfo.CurrentCulture) + " " + unit + "²" };
                foreach (var c in Keyhole(area)) polygon.Points.Add((c.X, c.Y));
                yield return polygon;
            }
        }

        /// <summary>
        /// The outline as one ring: the .erv format, the zonal statistics and the drawing know no holes, so each
        /// hole is joined to the outline by a cut walked in both directions, which encloses no area.
        /// </summary>
        // shortcut: the cut is drawn as a thin line; give VectorPolygon real holes if that disturbs.
        private static List<Coordinate> Keyhole(Polygon area)
        {
            var ring = area.ExteriorRing.Coordinates.ToList();
            // From the rightmost hole on, a cut to the right can only meet the outline or a hole already joined.
            foreach (var hole in area.InteriorRings.Select(r => r.Coordinates[..^1]).OrderByDescending(h => h.Max(c => c.X)))
            {
                int start = Array.FindIndex(hole, c => c.X == hole.Max(h => h.X));
                var from = hole[start];
                int edge = -1;
                double x = double.PositiveInfinity;
                for (int i = 1; i < ring.Count; i++)
                {
                    Coordinate a = ring[i - 1], b = ring[i];
                    if (a.Y > from.Y == b.Y > from.Y) continue;
                    double at = a.X + (from.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                    if (at >= from.X && at < x) { x = at; edge = i; }
                }
                if (edge < 0) continue; // cannot happen in a valid polygon
                var hit = new Coordinate(x, from.Y);
                var detour = new List<Coordinate> { hit };
                for (int i = 0; i <= hole.Length; i++) detour.Add(hole[(start + i) % hole.Length]);
                detour.Add(hit.Copy());
                ring.InsertRange(edge, detour);
            }
            return ring;
        }
    }
}
