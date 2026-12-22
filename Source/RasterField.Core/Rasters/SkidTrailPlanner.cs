using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RasterField.Rasters
{
    /// <summary>Limits of a permanent skid trail network.</summary>
    public sealed class SkidTrailOptions
    {
        /// <summary>Distance opened up on each side of a road or trail, in metres; neighbouring trails end up about twice as far apart.</summary>
        public double Reach { get; set; } = 20;
        /// <summary>Largest grade along a trail, in percent.</summary>
        public double MaximumGradePercent { get; set; } = 30;
        /// <summary>Largest distance along the trails to the road, in metres.</summary>
        public double MaximumLength { get; set; } = 400;
    }

    /// <summary>A planned trail; it starts on a road or on an earlier trail.</summary>
    public sealed class SkidTrail
    {
        internal SkidTrail(IReadOnlyList<(double X, double Y)> points, double length, double distanceToRoad)
        { Points = points; Length = length; DistanceToRoad = distanceToRoad; }
        /// <summary>World coordinates from the junction to the far end.</summary>
        public IReadOnlyList<(double X, double Y)> Points { get; }
        /// <summary>Horizontal length in metres.</summary>
        public double Length { get; }
        /// <summary>Distance from the far end to the road along the trails, in metres.</summary>
        public double DistanceToRoad { get; }
    }

    /// <summary>
    /// Plans a trail network that opens up an area from existing roads. Trails follow the line of the slope where they
    /// can, since driving across a slope damages the stand and may tip the machine, and none is steeper than allowed.
    /// The trail that opens the most new ground with the least overlap is always added next.
    /// </summary>
    public static class SkidTrailPlanner
    {
        // Driving across the slope costs nothing extra up to 5 % cross slope, three times the length at 15 %.
        private const double FreeCrossSlope = 0.05, CrossSlopeCost = 20;
        // A trail that would open less than this part of its own strip is left out.
        private const double LeastShare = 0.6;
        // Shorter stubs, in units of the reach, are not worth a trail.
        private const double LeastLength = 3;

        private static readonly (int Column, int Row)[] Moves =
        {
            (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
            (2, 1), (2, -1), (-2, 1), (-2, -1), (1, 2), (1, -2), (-1, 2), (-1, -2),
        };

        /// <summary>Plans the trails for the terrain inside <paramref name="area"/> (rings; the whole terrain when null).</summary>
        /// <remarks>Coordinates and elevations must be in metres. Trails may cross ground outside the area.</remarks>
        public static IReadOnlyList<SkidTrail> Plan(Raster terrain, RasterGeoReference geo, IEnumerable<IReadOnlyList<(double X, double Y)>> roads,
            IEnumerable<IReadOnlyList<(double X, double Y)>>? area, SkidTrailOptions options, CancellationToken cancellationToken = default)
        {
            if (terrain == null) throw new ArgumentNullException(nameof(terrain));
            if (geo == null) throw new ArgumentNullException(nameof(geo));
            if (roads == null) throw new ArgumentNullException(nameof(roads));
            if (options == null) throw new ArgumentNullException(nameof(options));
            foreach (double v in new[] { options.Reach, options.MaximumGradePercent, options.MaximumLength })
                if (!(v > 0) || double.IsInfinity(v)) throw new ArgumentOutOfRangeException(nameof(options), "The trail limits must be positive.");
            var network = new Network(terrain, geo, options, cancellationToken);
            if (network.Cell > options.Reach) throw new ArgumentException("The terrain cells are larger than the reach.", nameof(options));
            network.AddRoads(roads);
            return network.Plan(area);
        }

        private sealed class Network
        {
            private readonly RasterGeoReference _geo;
            private readonly SkidTrailOptions _options;
            private readonly CancellationToken _token;
            private readonly int _stride, _columns, _rows, _rasterWidth, _rasterHeight;
            private readonly double _dx, _dy;
            private readonly float[] _z;
            private readonly float[] _cost, _haul;
            private readonly int[] _parent;
            private readonly bool[] _network, _open;
            private readonly int[] _seen;
            private int _stamp;
            private readonly Dictionary<int, (double X, double Y)> _roadPoints = new Dictionary<int, (double X, double Y)>();
            private readonly StableHeap<(int Cell, float Cost)> _queue = new StableHeap<(int, float)>();
            private readonly (int Column, int Row)[] _disc;

            public double Cell => Math.Max(_dx, _dy);

            public Network(Raster terrain, RasterGeoReference geo, SkidTrailOptions options, CancellationToken token)
            {
                _geo = geo; _options = options; _token = token;
                var (_, b, c, _, e, f) = geo.GeoTransform;
                double width = Math.Sqrt(b * b + e * e), height = Math.Sqrt(c * c + f * f);
                // A quarter of the reach is fine enough to place a trail; finer terrain is thinned out to it.
                _stride = Math.Max(1, (int)(options.Reach / 4 / Math.Max(width, height)));
                _dx = width * _stride; _dy = height * _stride;
                _rasterWidth = terrain.Width; _rasterHeight = terrain.Height;
                _columns = (terrain.Width - 1) / _stride + 1; _rows = (terrain.Height - 1) / _stride + 1;
                int count = checked(_columns * _rows);
                _z = new float[count]; _cost = new float[count]; _haul = new float[count]; _parent = new int[count];
                _network = new bool[count]; _open = new bool[count]; _seen = new int[count];
                for (int i = 0; i < count; i++)
                {
                    float z = terrain[i / _columns * _stride, i % _columns * _stride];
                    _z[i] = terrain.IsNoData(z) ? float.NaN : z;
                    _cost[i] = float.PositiveInfinity; _parent[i] = -1;
                }
                int rx = (int)(options.Reach / _dx), ry = (int)(options.Reach / _dy);
                _disc = (from row in Enumerable.Range(-ry, 2 * ry + 1) from column in Enumerable.Range(-rx, 2 * rx + 1)
                         where column * _dx * column * _dx + row * _dy * row * _dy <= options.Reach * options.Reach select (column, row)).ToArray();
            }

            private (double X, double Y) World(int cell) => _geo.PixelToWorld(cell % _columns * _stride + 0.5, cell / _columns * _stride + 0.5);

            public void AddRoads(IEnumerable<IReadOnlyList<(double X, double Y)>> roads)
            {
                foreach (var road in roads)
                    for (int i = 1; i < road.Count; i++)
                    {
                        _token.ThrowIfCancellationRequested();
                        var (a, b) = (road[i - 1], road[i]);
                        double length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                        int steps = Math.Max(1, (int)Math.Ceiling(length / (Math.Min(_dx, _dy) / 2)));
                        for (int k = 0; k <= steps; k++)
                        {
                            var p = (X: a.X + (b.X - a.X) * k / steps, Y: a.Y + (b.Y - a.Y) * k / steps);
                            var (px, py) = _geo.WorldToPixel(p.X, p.Y);
                            if (!(px >= 0 && py >= 0 && px < _rasterWidth && py < _rasterHeight)) continue;
                            int column = Math.Min(_columns - 1, (int)Math.Round((px - 0.5) / _stride)), row = Math.Min(_rows - 1, (int)Math.Round((py - 0.5) / _stride));
                            int cell = row * _columns + column;
                            if (float.IsNaN(_z[cell]) || _network[cell]) continue;
                            _roadPoints[cell] = p;
                            Join(cell, 0, -1);
                        }
                    }
            }

            /// <summary>Makes a cell part of the network, so that later trails may start there.</summary>
            private void Join(int cell, float haul, int parent)
            {
                _network[cell] = true;
                _haul[cell] = haul; _parent[cell] = parent;
                _cost[cell] = haul; // no cross slope counted: joining a trail beats a second one beside it
                _queue.Push((cell, _cost[cell]), _cost[cell]);
                foreach (int near in Around(cell)) _open[near] = true;
            }

            private IEnumerable<int> Around(int cell)
            {
                int column = cell % _columns, row = cell / _columns;
                foreach (var (dc, dr) in _disc)
                    if (column + dc >= 0 && column + dc < _columns && row + dr >= 0 && row + dr < _rows) yield return (row + dr) * _columns + column + dc;
            }

            /// <summary>Updates the cheapest way from every cell to the network after cells joined it.</summary>
            private void Spread()
            {
                int visited = 0;
                while (_queue.Count > 0)
                {
                    if ((++visited & 4095) == 0) _token.ThrowIfCancellationRequested();
                    var (cell, cost) = _queue.Pop();
                    if (cost > _cost[cell]) continue;
                    int column = cell % _columns, row = cell / _columns;
                    foreach (var (dc, dr) in Moves)
                    {
                        int c = column + dc, r = row + dr;
                        if (c < 0 || r < 0 || c >= _columns || r >= _rows) continue;
                        int next = r * _columns + c;
                        if (_network[next] || float.IsNaN(_z[next])) continue;
                        double x = dc * _dx, y = dr * _dy, length = Math.Sqrt(x * x + y * y);
                        if (_haul[cell] + length > _options.MaximumLength || Math.Abs(_z[next] - _z[cell]) > length * _options.MaximumGradePercent / 100) continue;
                        var (gx, gy) = Gradient(next);
                        if (double.IsNaN(gx + gy)) continue;
                        double across = Math.Abs(gx * y - gy * x) / length;
                        float total = cost + (float)(length * (1 + CrossSlopeCost * Math.Max(0, across - FreeCrossSlope)));
                        if (total >= _cost[next]) continue;
                        _cost[next] = total; _haul[next] = _haul[cell] + (float)length; _parent[next] = cell;
                        _queue.Push((next, total), total);
                    }
                }
            }

            /// <summary>Slope per metre along the columns and rows; NaN beside missing terrain.</summary>
            private (double X, double Y) Gradient(int cell)
            {
                int column = cell % _columns, row = cell / _columns;
                int left = Math.Max(0, column - 1), right = Math.Min(_columns - 1, column + 1), up = Math.Max(0, row - 1), down = Math.Min(_rows - 1, row + 1);
                return (right == left ? 0 : (_z[row * _columns + right] - _z[row * _columns + left]) / ((right - left) * _dx),
                    down == up ? 0 : (_z[down * _columns + column] - _z[up * _columns + column]) / ((down - up) * _dy));
            }

            private double Distance(int a, int b)
            {
                double x = (a % _columns - b % _columns) * _dx, y = (a / _columns - b / _columns) * _dy;
                return Math.Sqrt(x * x + y * y);
            }

            /// <summary>The cells of a new trail, far end first and the junction last, and the value of building it.</summary>
            private (List<int> Cells, double Value) Trail(int end, bool[] wanted)
            {
                var cells = new List<int>();
                int opened = 0, at = end;
                _stamp++;
                for (; !_network[at]; at = _parent[at])
                {
                    cells.Add(at);
                    foreach (int near in Around(at))
                        if (_seen[near] != _stamp) { _seen[near] = _stamp; if (wanted[near] && !_open[near]) opened++; }
                }
                cells.Add(at);
                // A later shortcut may have changed the way to the road: measure it again.
                for (int i = cells.Count - 2; i >= 0; i--) _haul[cells[i]] = _haul[cells[i + 1]] + (float)Distance(cells[i], cells[i + 1]);
                double length = _haul[end] - _haul[at];
                if (_haul[end] > _options.MaximumLength || length < LeastLength * _options.Reach) return (cells, 0);
                double ground = opened * _dx * _dy, share = ground / (2 * _options.Reach * length);
                return (cells, share < LeastShare ? 0 : ground * Math.Min(1, share * share));
            }

            public IReadOnlyList<SkidTrail> Plan(IEnumerable<IReadOnlyList<(double X, double Y)>>? area)
            {
                var wanted = new bool[_z.Length];
                if (area == null) for (int i = 0; i < wanted.Length; i++) wanted[i] = !float.IsNaN(_z[i]);
                else
                    foreach (var ring in area)
                    {
                        var region = new PolygonCellRegion(_geo, ring, _rasterWidth, _rasterHeight);
                        for (int row = 0; row < _rows; row++)
                            foreach (var span in region.RowSpans(row * _stride))
                                for (int column = (span.From + _stride - 1) / _stride; column * _stride <= span.To; column++)
                                    wanted[row * _columns + column] = !float.IsNaN(_z[row * _columns + column]);
                    }
                Spread();

                // Values only shrink as ground is opened, bar a little from new shortcuts: the best is re-checked when its turn comes.
                var ends = new StableHeap<(int Cell, double Value)>();
                for (int row = 0; row < _rows; row += 2)
                    for (int column = 0; column < _columns; column += 2)
                    {
                        int cell = row * _columns + column;
                        if (wanted[cell] && !_open[cell] && !float.IsPositiveInfinity(_cost[cell])) ends.Push((cell, double.MaxValue), 0);
                    }
                var trails = new List<List<int>>();
                while (ends.Count > 0)
                {
                    _token.ThrowIfCancellationRequested();
                    var (end, known) = ends.Pop();
                    if (_open[end]) continue;
                    var (cells, value) = Trail(end, wanted);
                    if (value <= 0) continue;
                    if (value < known * 0.98) { ends.Push((end, value), -value); continue; }
                    for (int i = cells.Count - 2; i >= 0; i--)
                        Join(cells[i], _haul[cells[i]], cells[i + 1]);
                    Spread();
                    cells.Reverse();
                    trails.Add(cells);
                }

                var junctions = new HashSet<int>(trails.Select(t => t[0]));
                return trails.Select(t => Straighten(t, junctions)).ToList();
            }

            /// <summary>Drops the grid's zigzag; junctions stay, and no part becomes steeper than allowed.</summary>
            private SkidTrail Straighten(List<int> cells, HashSet<int> junctions)
            {
                var points = new List<(double X, double Y)> { _roadPoints.TryGetValue(cells[0], out var start) ? start : World(cells[0]) };
                for (int from = 0; from < cells.Count - 1;)
                {
                    int to = from + 1;
                    while (to + 1 < cells.Count && !junctions.Contains(cells[to]) && Near(cells, from, to + 1)) to++;
                    points.Add(World(cells[to]));
                    from = to;
                }
                double length = 0;
                for (int i = 1; i < points.Count; i++)
                    length += Math.Sqrt(Math.Pow(points[i].X - points[i - 1].X, 2) + Math.Pow(points[i].Y - points[i - 1].Y, 2));
                return new SkidTrail(points, length, _haul[cells[cells.Count - 1]]);
            }

            private bool Near(List<int> cells, int from, int to)
            {
                double ax = cells[from] % _columns * _dx, ay = cells[from] / _columns * _dy;
                double x = cells[to] % _columns * _dx - ax, y = cells[to] / _columns * _dy - ay, length = Math.Sqrt(x * x + y * y);
                double before = 0, height = _z[cells[from]];
                for (int i = from + 1; i <= to; i++)
                {
                    double px = cells[i] % _columns * _dx - ax, py = cells[i] / _columns * _dy - ay;
                    double along = (px * x + py * y) / length;
                    if (Math.Abs(px * y - py * x) / length > Cell * 0.75 || along <= before ||
                        Math.Abs(_z[cells[i]] - height) > (along - before) * _options.MaximumGradePercent / 100) return false;
                    before = along; height = _z[cells[i]];
                }
                return true;
            }
        }
    }
}
