using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RasterField.Interpolation;

namespace RasterField.Rasters
{
    /// <summary>Outcome of a two-point connection. A failed finite search does not prove that no line exists.</summary>
    public enum NeutralConnectionStatus
    {
        /// <summary>A line of one uniform grade joins both exact points.</summary>
        Success,
        /// <summary>The points are closer than half a step.</summary>
        CoincidentEndpoints,
        /// <summary>A point lacks a complete, valid terrain neighborhood.</summary>
        EndpointNoData,
        /// <summary>Even the steepest permitted line is longer than the length limit.</summary>
        LengthLimit,
        /// <summary>No sampled line was found within the grade and length limits.</summary>
        NoRouteFound
    }

    /// <summary>A two-point connection as an ordinary, editable design session.</summary>
    public sealed class NeutralConnection
    {
        internal NeutralConnection(NeutralConnectionStatus status, double directGrade, NeutralDesignSession? session = null, RoadCurve? road = null)
        { Status = status; DirectGradePercent = directGrade; Session = session; Road = road; }
        /// <summary>Explicit outcome.</summary>
        public NeutralConnectionStatus Status { get; }
        /// <summary>Signed grade of the straight line between the points; no longer line can be steeper.</summary>
        public double DirectGradePercent { get; }
        /// <summary>The found line, ending exactly at the second point; null after a failure.</summary>
        public NeutralDesignSession? Session { get; }
        /// <summary>The road axis on the line, with the rules it breaks; null when no road rules were given.</summary>
        public RoadCurve? Road { get; }
    }

    /// <summary>
    /// Joins two points by a line of uniform grade, not steeper than a permitted maximum, with long
    /// steps (the draughtsman's compass method). For one trial grade every point reachable after k steps
    /// lies on a single contour, so the search advances layer by layer and merges nearby points. The
    /// grade is then solved so that the closing leg reaches the exact endpoint at that same grade.
    /// </summary>
    public static class NeutralConnector
    {
        // shortcut: at most this many points are kept per step; raise it if long routes in rough terrain are missed.
        private const int LayerWidth = 600;
        private static readonly double[] GradeFactors = { 1, 0.95, 0.9, 0.85, 0.8, 0.74, 0.68, 0.62, 0.56, 0.5, 0.43, 0.36, 0.3, 0.24, 0.18, 0.12 };

        private sealed class Node
        {
            public Node(double x, double y, double heading, Node? parent, int depth, double cost)
            { X = x; Y = y; Heading = heading; Parent = parent; Depth = depth; Cost = cost; }
            public readonly double X, Y, Heading, Cost;
            public readonly Node? Parent;
            public readonly int Depth;
        }

        /// <summary>
        /// Searches from the steepest permitted grade towards gentler (longer) lines. With road rules it goes on until
        /// the road axis on the line keeps every rule; if none does, the line whose axis breaks the fewest is returned.
        /// </summary>
        public static NeutralConnection Connect(WorldSurfaceSampler surface, double startX, double startY, double endX, double endY,
            double maximumGradePercent, double step, double maximumLength, CancellationToken token = default, double terrainDeviationThreshold = 0.5, RoadRules? rules = null)
        {
            if (surface == null) throw new ArgumentNullException(nameof(surface));
            foreach (double v in new[] { startX, startY, endX, endY })
                if (!NeutralCandidateSolver.Finite(v)) throw new ArgumentOutOfRangeException(nameof(startX));
            foreach (double v in new[] { maximumGradePercent, step, maximumLength })
                if (!NeutralCandidateSolver.Finite(v) || v <= 0) throw new ArgumentOutOfRangeException(nameof(maximumGradePercent));
            double? a = Elevation(surface, startX, startY), b = Elevation(surface, endX, endY);
            if (!a.HasValue || !b.HasValue) return new NeutralConnection(NeutralConnectionStatus.EndpointNoData, 0);
            double z0 = a.Value, rise = b.Value - z0, distance = Distance(startX, startY, endX, endY);
            if (distance < step * 0.5) return new NeutralConnection(NeutralConnectionStatus.CoincidentEndpoints, 0);
            double direct = rise / distance, limit = maximumGradePercent / 100;
            bool level = Math.Abs(rise) <= NeutralCandidateSolver.ElevationTolerance;
            if (distance > maximumLength || (!level && Math.Abs(rise) / limit > maximumLength))
                return new NeutralConnection(NeutralConnectionStatus.LengthLimit, direct * 100);

            double steepest = level ? 0 : Math.Sign(rise) * Math.Min(limit, Math.Abs(direct));
            NeutralConnection? bestRoad = null;
            double bestRoadScore = double.MaxValue;
            foreach (double factor in GradeFactors)
            {
                double grade = steepest * factor;
                double nominal = level ? maximumLength : rise / grade;
                if (nominal > maximumLength) break;
                NeutralDesignSession? best = null;
                double bestScore = double.MaxValue;
                foreach (var ending in Search(grade, nominal))
                {
                    var session = Solve(ending, grade);
                    if (session == null) continue;
                    if (rules != null)
                    {
                        var road = RoadCurve.Create(surface, session.Vertices.Select(v => (v.X, v.Y)).ToList(), rules, token);
                        // Fewest broken rules first, then the least earth to move.
                        double effort = RoadEarthwork.Measure(surface, road, rules, token) is { } volumes ? volumes.Cut + volumes.Fill : Math.Max(road.MaximumCut, road.MaximumFill) + road.Length / 1000;
                        double roadScore = road.Violations.Count * 1e9 + effort;
                        if (roadScore < bestRoadScore) { bestRoadScore = roadScore; bestRoad = new NeutralConnection(NeutralConnectionStatus.Success, direct * 100, session, road); }
                        continue;
                    }
                    double score = session.Segments.Sum(s => (s.Warnings & NeutralDesignWarning.SelfIntersection) != 0 ? 100 : s.Warnings != NeutralDesignWarning.None ? 1 : 0);
                    if (score < bestScore) { best = session; bestScore = score; }
                    if (score == 0) break;
                }
                // Nothing left to improve: a gentler line only makes too small a grade smaller.
                if (bestRoad?.Road?.Violations.All(v => v.Rule == RoadRule.MinimumGrade) == true) return bestRoad;
                if (best != null) return new NeutralConnection(NeutralConnectionStatus.Success, direct * 100, best);
                if (level) break;
            }
            return bestRoad ?? new NeutralConnection(NeutralConnectionStatus.NoRouteFound, direct * 100);

            // Endings within reach of the goal, best first.
            IEnumerable<Node> Search(double grade, double nominal)
            {
                var layer = new List<Node> { new Node(startX, startY, double.NaN, null, 0, 0) };
                var endings = new List<(Node Node, double Score)>();
                double slack = level ? 0 : nominal * 0.03 + step;
                for (int depth = 0; layer.Count > 0; depth++)
                {
                    double s = depth * step;
                    var next = new Dictionary<(long, long, int), Node>();
                    foreach (var node in layer)
                    {
                        token.ThrowIfCancellationRequested();
                        double toGoal = Distance(node.X, node.Y, endX, endY);
                        double total = s + toGoal;
                        if (total > Math.Min(nominal + slack, maximumLength)) continue;
                        if (toGoal <= step * 1.3 && toGoal >= step * 0.3)
                        {
                            double mismatch = level ? 0 : Math.Abs(rise / total / grade - 1);
                            double closing = Leg(node, endX, endY, toGoal, level ? 0 : rise / total);
                            if (mismatch <= 0.05 && !double.IsNaN(closing))
                                endings.Add((node, node.Cost + closing + mismatch * 20 + (level ? total / step : 0)));
                        }
                        double target = z0 + grade * (s + step);
                        var found = NeutralCandidateSolver.Find(surface, node.X, node.Y, step, target, token, coarse: true);
                        IEnumerable<NeutralCandidate> candidates = found.Candidates;
                        if (found.SampledLevelCircle && NeutralCandidateSolver.AtHeading(surface, node.X, node.Y, step, target,
                                Math.Atan2(endY - node.Y, endX - node.X)) is { } ahead) candidates = new[] { ahead };
                        foreach (var c in candidates)
                        {
                            double cost = Leg(node, c.X, c.Y, step, grade);
                            if (double.IsNaN(cost)) continue;
                            cost += node.Cost;
                            // Heading is part of the state because the next turn's cost depends on it.
                            var key = ((long)Math.Round(c.X * 4 / step), (long)Math.Round(c.Y * 4 / step), (int)(c.Heading * 4 / Math.PI));
                            if (!next.TryGetValue(key, out var prior) || cost < prior.Cost)
                                next[key] = new Node(c.X, c.Y, c.Heading, node, depth + 1, cost);
                        }
                    }
                    // A level line has no prescribed length: the first layer that arrives is the shortest.
                    if (level && endings.Count > 0) break;
                    layer = next.Values.ToList();
                    if (layer.Count > LayerWidth) layer = layer.OrderBy(n => n.Cost + Distance(n.X, n.Y, endX, endY) / step * 0.2).Take(LayerWidth).ToList();

                    // Turning and leaving the ground cost; NaN marks a leg over missing terrain.
                    double Leg(Node from, double x, double y, double length, double legGrade)
                    {
                        double turn = double.IsNaN(from.Heading) ? 0 : NeutralCandidateSolver.AngleDistance(from.Heading, Math.Atan2(y - from.Y, x - from.X));
                        double deviation = 0;
                        for (int i = 1; i < 4; i++)
                        {
                            double t = i / 4.0;
                            var z = Elevation(surface, from.X + t * (x - from.X), from.Y + t * (y - from.Y));
                            if (!z.HasValue) return double.NaN;
                            deviation = Math.Max(deviation, Math.Abs(z.Value - (z0 + legGrade * (s + t * length))));
                        }
                        return turn * turn + (turn > Math.PI / 2 ? 4 : turn > Math.PI / 4 ? 1 : 0) + BendWork(from, turn, length) + Math.Min(10, deviation * 2);
                    }
                }
                return endings.OrderBy(e => e.Score).Take(12).Select(e => e.Node);
            }

            // A turn tighter than the smallest radius becomes a switchback, which needs cut and fill in proportion to
            // its width and the slope of the ground, so it belongs where the slope is gentle.
            double BendWork(Node at, double turn, double length)
            {
                if (rules == null || turn * rules.MinimumRadius <= length) return 0;
                double h = step / 2;
                if (!(Elevation(surface, at.X + h, at.Y) is double e && Elevation(surface, at.X - h, at.Y) is double w &&
                      Elevation(surface, at.X, at.Y + h) is double n && Elevation(surface, at.X, at.Y - h) is double o)) return 100;
                double work = Math.Sqrt((e - w) * (e - w) + (n - o) * (n - o)) / step * rules.Switchback;
                return 2 * work + (rules.MaximumEarthwork > 0 && work > rules.MaximumEarthwork ? 50 : 0);
            }

            // Keeps the ending's sequence of turns and solves rise = grade * total length.
            NeutralDesignSession? Solve(Node ending, double searched)
            {
                var headings = new double[ending.Depth];
                for (var n = ending; n.Parent != null; n = n.Parent) headings[n.Depth - 1] = n.Heading;
                double grade = level ? 0 : rise / (ending.Depth * step + Distance(ending.X, ending.Y, endX, endY));
                double previous = level ? 0 : searched, previousError = double.NaN;
                for (int iteration = 0; iteration < 40; iteration++)
                {
                    var points = Walk(headings, grade);
                    if (points == null) return null;
                    var last = points.Count == 0 ? (X: startX, Y: startY) : (points[points.Count - 1].X, points[points.Count - 1].Y);
                    double closing = Distance(last.X, last.Y, endX, endY), total = points.Count * step + closing;
                    double error = rise - grade * total;
                    if (level || Math.Abs(error) <= NeutralCandidateSolver.ElevationTolerance * 0.2)
                        return Math.Abs(grade) > limit * (1 + 1e-9) || total > maximumLength || closing < step * 0.1 || closing > step * 1.6 ? null : Build(points, grade, closing);
                    double candidate = double.IsNaN(previousError) || error == previousError ? rise / total : grade - error * (grade - previous) / (error - previousError);
                    if (!(candidate / grade > 0.8 && candidate / grade < 1.25)) candidate = rise / total;
                    previous = grade; previousError = error; grade = candidate;
                }
                return null;
            }

            List<NeutralCandidate>? Walk(double[] headings, double grade)
            {
                var points = new List<NeutralCandidate>();
                double x = startX, y = startY;
                for (int i = 0; i < headings.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    double target = z0 + grade * ((i + 1) * step);
                    var found = NeutralCandidateSolver.Find(surface, x, y, step, target, token, coarse: true);
                    NeutralCandidate? chosen = found.SampledLevelCircle ? NeutralCandidateSolver.AtHeading(surface, x, y, step, target, headings[i]) : null;
                    foreach (var c in found.Candidates)
                        if (!chosen.HasValue || NeutralCandidateSolver.AngleDistance(c.Heading, headings[i]) < NeutralCandidateSolver.AngleDistance(chosen.Value.Heading, headings[i])) chosen = c;
                    if (!chosen.HasValue || NeutralCandidateSolver.AngleDistance(chosen.Value.Heading, headings[i]) > 0.6) return null;
                    points.Add(chosen.Value);
                    x = chosen.Value.X; y = chosen.Value.Y;
                }
                return points;
            }

            NeutralDesignSession? Build(List<NeutralCandidate> points, double grade, double closing)
            {
                var session = new NeutralDesignSession(surface, startX, startY, grade * 100, step, terrainDeviationThreshold);
                foreach (var point in points)
                    if (!session.Accept(session.Assess(point, token), acceptWarnings: true)) return null;
                session.SetStep(closing);
                var goal = new NeutralCandidate(endX, endY, b.Value, Math.Atan2(endY - session.End.Y, endX - session.End.X));
                if (!session.Accept(session.Assess(goal, token), acceptWarnings: true)) return null;
                session.SetStep(step);
                return session;
            }
        }

        private static double? Elevation(WorldSurfaceSampler surface, double x, double y)
        {
            var sample = surface.Sample(x, y);
            return sample.IsValid && sample.Flags == SurfaceSampleFlags.None ? sample.Value : null;
        }

        private static double Distance(double ax, double ay, double bx, double by) => Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
    }
}
