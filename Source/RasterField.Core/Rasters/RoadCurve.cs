using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RasterField.Interpolation;

namespace RasterField.Rasters
{
    /// <summary>
    /// A road axis of straights, clothoids and circular arcs laid on a neutral line under <see cref="RoadRules"/>.
    /// First a polygon of long legs is fitted to the line so that its corners have room for proper curves.
    /// Corners without room (switchbacks) get a bend that climbs as much as the line it replaces, so the legs
    /// stay near the ground. The grade is uniform unless that is too steep for tight curves: then those get
    /// their own, gentler grade between vertical curves. Whatever still breaks a rule is listed.
    /// </summary>
    public sealed class RoadCurve
    {
        private RoadCurve(IReadOnlyList<ProfileSample> samples, IReadOnlyList<ProfileSample> gradeLine, double grade, double curveGrade, double radius, int hairpins, double cut, double fill, IReadOnlyList<RoadViolation> violations)
        {
            Samples = samples; GradeLine = gradeLine; GradePercent = grade; CurveGradePercent = curveGrade; SmallestRadius = radius;
            Hairpins = hairpins; MaximumCut = cut; MaximumFill = fill; Violations = violations;
        }

        /// <summary>Points of the axis with chainage along the curves and the terrain elevation.</summary>
        public IReadOnlyList<ProfileSample> Samples { get; }
        /// <summary>The same points with the elevation of the grade line, vertical curves included.</summary>
        public IReadOnlyList<ProfileSample> GradeLine { get; }
        /// <summary>Signed grade outside tight curves.</summary>
        public double GradePercent { get; }
        /// <summary>Signed grade in tight curves; equal to <see cref="GradePercent"/> when the grade is uniform.</summary>
        public double CurveGradePercent { get; }
        /// <summary>Length along the axis.</summary>
        public double Length => Samples[Samples.Count - 1].Distance;
        /// <summary>Smallest radius used; infinite for a straight line.</summary>
        public double SmallestRadius { get; }
        /// <summary>Number of bends turning by more than 120 degrees.</summary>
        public int Hairpins { get; }
        /// <summary>Largest height of the terrain above the grade line.</summary>
        public double MaximumCut { get; }
        /// <summary>Largest depth of the terrain below the grade line.</summary>
        public double MaximumFill { get; }
        /// <summary>Every place where a rule could not be kept; empty when all are.</summary>
        public IReadOnlyList<RoadViolation> Violations { get; }

        /// <summary>A stretch whose curvature (positive to the left) changes evenly: a straight, an arc or a clothoid.</summary>
        private readonly struct Part
        {
            public Part(double length, double from, double to) { Length = length; From = from; To = to; }
            public readonly double Length, From, To;
            public bool IsArc => From == To && From != 0;
        }

        private readonly struct Pose
        {
            public Pose(double x, double y, double heading) { X = x; Y = y; Heading = heading; }
            public readonly double X, Y, Heading;

            public Pose Move(Part part, double length)
            {
                double k = part.From, change = part.Length > 0 ? (part.To - k) / part.Length : 0, start = Heading;
                double end = start + length * (k + change * length / 2);
                if (change == 0)
                    return k == 0 ? new Pose(X + length * Math.Cos(start), Y + length * Math.Sin(start), start)
                        : new Pose(X + (Math.Sin(end) - Math.Sin(start)) / k, Y - (Math.Cos(end) - Math.Cos(start)) / k, end);
                // Clothoid: Simpson's rule on the heading.
                const int Count = 12;
                double x = 0, y = 0;
                for (int i = 0; i <= Count; i++)
                {
                    double s = length * i / Count, h = start + s * (k + change * s / 2);
                    int weight = i == 0 || i == Count ? 1 : i % 2 == 1 ? 4 : 2;
                    x += weight * Math.Cos(h); y += weight * Math.Sin(h);
                }
                return new Pose(X + x * length / Count / 3, Y + y * length / Count / 3, end);
            }
        }

        /// <summary>A curve of one radius with equal clothoids at both ends; its centre lies Ahead and Aside of the tangent point.</summary>
        private sealed class Curve
        {
            private readonly double _radius, _transition, _spiral;
            public readonly double Ahead, Aside;
            public Curve(double radius, double parameter)
            {
                _radius = radius; _transition = parameter * parameter / radius; _spiral = _transition / (2 * radius);
                var end = new Pose(0, 0, 0).Move(new Part(_transition, 0, 1 / radius), _transition);
                Ahead = end.X - radius * Math.Sin(_spiral); Aside = end.Y + radius * Math.Cos(_spiral);
            }

            /// <summary>Adds a turn to one side (1 left, -1 right); false when it is too small to hold both clothoids.</summary>
            public bool Add(List<Part> parts, int side, double turn)
            {
                if (turn < 1e-9) return _transition == 0;
                if (turn < 2 * _spiral - 1e-9) return false;
                double k = side / _radius;
                if (_transition > 0) parts.Add(new Part(_transition, 0, k));
                if (turn - 2 * _spiral > 1e-9) parts.Add(new Part((turn - 2 * _spiral) * _radius, k, k));
                if (_transition > 0) parts.Add(new Part(_transition, k, 0));
                return true;
            }
        }

        private sealed class Bend
        {
            public double From, To, Cost;
            public Pose Start;
            public List<Part> Parts = new List<Part>();
            public double Length => Parts.Sum(p => p.Length);
            public double Turn => Math.Abs(Parts.Sum(p => p.Length * (p.From + p.To) / 2));
        }

        /// <summary>
        /// Lays the axis on the vertices of a neutral line (world X, Y). The road's own grade line differs a little from
        /// the uniform line, so the line is then moved sideways to where the terrain has the height of the grade line,
        /// as long as that brings the road closer to the ground without breaking more rules or other ones.
        /// </summary>
        public static RoadCurve Create(WorldSurfaceSampler surface, IReadOnlyList<(double X, double Y)> line, RoadRules rules, CancellationToken token = default)
        {
            var best = Lay(surface, line, rules, token);
            double share = 1;
            for (int pass = 0; pass < 4; pass++)
            {
                var moved = Shifted(surface, line, best, share);
                var road = Lay(surface, moved, rules, token);
                // The curves may land elsewhere on the moved line; a smaller move often keeps them in place.
                if (road.Violations.Count > best.Violations.Count || road.Violations.Any(v => best.Violations.All(old => old.Rule != v.Rule)) || road.OffGround() > best.OffGround() * 0.98) { share /= 2; continue; }
                best = road; line = moved;
            }
            return best;
        }

        // Area between the terrain and the grade line in the longitudinal section.
        private double OffGround()
        {
            double area = 0;
            for (int i = 1; i < Samples.Count; i++)
                if (Samples[i].Value is { } z) area += Math.Abs(z - GradeLine[i].Value!.Value) * (Samples[i].Distance - Samples[i - 1].Distance);
            return area;
        }

        private static List<(double X, double Y)> Shifted(WorldSurfaceSampler surface, IReadOnlyList<(double X, double Y)> line, RoadCurve road, double share)
        {
            var along = Chainage(line);
            double scale = road.Length / along[along.Length - 1], window = 50 + road.Length * 0.05;
            var moved = line.ToList();
            for (int i = 1; i < line.Count - 1; i++)
            {
                var (x, y) = line[i];
                // The nearest point of the road, but not on another leg.
                int nearest = -1;
                double closest = double.MaxValue;
                for (int j = 0; j < road.Samples.Count; j++)
                {
                    var p = road.Samples[j];
                    double d = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                    if (d < closest && Math.Abs(p.Distance - along[i] * scale) <= window) { closest = d; nearest = j; }
                }
                double reach = Math.Min(along[i] - along[i - 1], along[i + 1] - along[i]), h = reach / 4;
                if (nearest < 0 || !(Height(x, y) is { } z && Height(x + h, y) is { } e && Height(x - h, y) is { } w && Height(x, y + h) is { } n && Height(x, y - h) is { } s)) continue;
                double gx = (e - w) / (2 * h), gy = (n - s) / (2 * h), steep = Math.Sqrt(gx * gx + gy * gy);
                if (steep < 1e-6) continue;
                double shift = share * (road.GradeLine[nearest].Value!.Value - z) / steep;
                shift = Math.Max(-reach, Math.Min(reach, shift));
                moved[i] = (x + shift * gx / steep, y + shift * gy / steep);
            }
            return moved;

            double? Height(double x, double y) { var sample = surface.Sample(x, y); return sample.IsValid && sample.Flags == SurfaceSampleFlags.None ? sample.Value : null; }
        }

        private static RoadCurve Lay(WorldSurfaceSampler surface, IReadOnlyList<(double X, double Y)> line, RoadRules rules, CancellationToken token)
        {
            if (surface == null) throw new ArgumentNullException(nameof(surface));
            if (line == null || line.Count < 2) throw new ArgumentException("A line needs at least two points.", nameof(line));
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            rules.Validate();
            double gap = rules.MinimumStraight;
            var measured = Chainage(line);
            double z0 = Ground(line[0].X, line[0].Y) ?? throw new ArgumentException("The start has no terrain elevation.", nameof(line));
            double z1 = Ground(line[line.Count - 1].X, line[line.Count - 1].Y) ?? throw new ArgumentException("The end has no terrain elevation.", nameof(line));
            line = Fit(line, measured, (z1 - z0) / measured[measured.Length - 1]);

            int n = line.Count - 1;
            double[] s = Chainage(line), heading = Enumerable.Range(0, n).Select(i => Math.Atan2(line[i + 1].Y - line[i].Y, line[i + 1].X - line[i].X)).ToArray();
            double slope = (z1 - z0) / s[n];

            // Tight corners first: each gets a bend, which also swallows the corners it covers.
            var bends = new List<Bend>();
            for (int v = 1; v < n; v++)
            {
                double done = bends.Count > 0 ? bends[bends.Count - 1].To : 0;
                if (s[v] <= done || HasRoom(v, Before(v, done), After(v))) continue;
                bool reversal = Math.Abs(Turn(heading[v - 1], heading[v])) > Math.PI / 2;
                var bend = reversal ? FindBend(v, done, rules.Switchback) : null;
                bend ??= FindBend(v, done, rules.MinimumRadius);
                if (bend != null) bends.Add(bend);
            }

            // Chain straights, corner curves and bends; each part starts where the previous one ended.
            var parts = new List<(Pose Start, Part Part, bool Bend)>();
            var kinks = new List<RoadViolation>();
            double at = 0;
            int next = 0;
            for (int v = 1; v <= n;)
            {
                if (next < bends.Count && bends[next].From < s[v])
                {
                    var bend = bends[next++];
                    Straight(bend.From);
                    Chain(bend.Start, bend.Parts, bend.Turn > 2 * Math.PI / 3);
                    at = bend.To;
                    while (v <= n && s[v] <= at) v++;
                    continue;
                }
                if (v == n) { Straight(s[n]); break; }
                double turn = Turn(heading[v - 1], heading[v]);
                double room = Math.Min(s[v] - Before(v, next > 0 ? bends[next - 1].To : 0), (next < bends.Count ? Math.Min(bends[next].From - gap, After(v)) : After(v)) - s[v]);
                // Without room for the prescribed straight the curve still gets its leg; the short straight is reported.
                if (Shortest(turn, rules) > room + 1e-9)
                    room = Math.Min(s[v] - Math.Max(at, v == 1 ? 0 : Middle(v - 1)), Math.Min(next < bends.Count ? bends[next].From : s[n], v == n - 1 ? s[n] : Middle(v)) - s[v]);
                if (room <= 1e-9 || Math.Abs(turn) < 1e-9)
                {
                    Straight(s[v]);
                    if (Math.Abs(turn) > 1e-3) kinks.Add(new RoadViolation(RoadRule.Radius, parts.Sum(p => p.Part.Length), 0, rules.MinimumRadius));
                    v++;
                    continue;
                }
                var (tangent, curve) = Corner(v, turn, room);
                Straight(s[v] - tangent);
                Chain(At(s[v] - tangent), curve, false);
                at = s[v] + tangent;
                v++;
            }
            return Measure();

            RoadCurve Measure()
            {
                double total = parts.Sum(p => p.Part.Length), chainage = 0, cut = 0, fill = 0, smallest = double.PositiveInfinity;
                var (grade, curveGrade, level) = GradeProfile(total);
                var samples = new List<ProfileSample> { new ProfileSample(0, line[0].X, line[0].Y, (float)z0) };
                var design = new List<ProfileSample>(samples);
                var violations = kinks;
                (double Distance, double Value) deepest = default;
                bool tightReported = false;
                double percent = Math.Abs(grade) * 100, inCurves = Math.Abs(curveGrade) * 100, reduced = rules.CurveGrade * 100;
                if (rules.MaximumGradePercent > 0 && percent > rules.MaximumGradePercent * (1 + 1e-6)) violations.Add(new RoadViolation(RoadRule.MaximumGrade, 0, percent, rules.MaximumGradePercent));
                if (inCurves < rules.MinimumGradePercent * (1 - 1e-6)) violations.Add(new RoadViolation(RoadRule.MinimumGrade, 0, inCurves, rules.MinimumGradePercent));
                for (int k = 0; k < parts.Count; k++)
                {
                    var (start, part, switchback) = parts[k];
                    if (part.IsArc)
                    {
                        double radius = 1 / Math.Abs(part.From), limit = switchback ? rules.Switchback : rules.MinimumRadius;
                        smallest = Math.Min(smallest, radius);
                        if (radius < limit * (1 - 1e-6)) violations.Add(new RoadViolation(RoadRule.Radius, chainage, radius, limit));
                        if (rules.TransitionParameter > 0 && (k == 0 || parts[k - 1].Part.To != part.From)) violations.Add(new RoadViolation(RoadRule.Transition, chainage, 0, rules.TransitionParameter));
                        if (!tightReported && radius < RoadRules.TightCurveRadius && inCurves > reduced * (1 + 1e-6) && inCurves <= rules.MaximumGradePercent * (1 + 1e-6))
                        { violations.Add(new RoadViolation(RoadRule.CurveGrade, chainage, inCurves, reduced)); tightReported = true; }
                    }
                    if (gap > 0 && k > 0 && !(switchback && parts[k - 1].Bend))
                    {
                        // A straight between curves, or two curves that touch without one.
                        bool straight = part.From == 0 && part.To == 0, touching = !straight && parts[k - 1].Part.To == 0 && part.From == 0 && parts[k - 1].Part.From != 0;
                        if (touching || (straight && k < parts.Count - 1 && part.Length < gap - 1e-6)) violations.Add(new RoadViolation(RoadRule.Straight, chainage, touching ? 0 : part.Length, gap));
                    }
                    // Chords stay within a centimetre of the curve and within 5 m, so the ground is followed as well.
                    double sharpest = Math.Max(Math.Abs(part.From), Math.Abs(part.To)), chord = sharpest == 0 ? 5 : Math.Min(5, Math.Sqrt(0.08 / sharpest));
                    int count = Math.Max(1, (int)Math.Ceiling(part.Length / chord));
                    for (int i = 1; i <= count; i++)
                    {
                        var p = start.Move(part, part.Length * i / count);
                        double d = chainage + part.Length * i / count;
                        double? z = Ground(p.X, p.Y);
                        if (z.HasValue)
                        {
                            double difference = z.Value - level(d);
                            cut = Math.Max(cut, difference); fill = Math.Max(fill, -difference);
                            // One report for each stretch beyond the limit, at its worst point.
                            if (Math.Abs(difference) > Math.Abs(deepest.Value)) deepest = (d, difference);
                            if (rules.MaximumEarthwork > 0 && Math.Abs(difference) <= rules.MaximumEarthwork) CloseStretch();
                        }
                        samples.Add(new ProfileSample(d, p.X, p.Y, (float?)z));
                        design.Add(new ProfileSample(d, p.X, p.Y, (float)level(d)));
                    }
                    chainage += part.Length;
                }
                CloseStretch();
                AddCrossings(samples, violations);
                return new RoadCurve(samples, design, grade * 100, curveGrade * 100, smallest, bends.Count(b => b.Turn > 2 * Math.PI / 3), cut, fill, violations.OrderBy(v => v.Distance).ToList());

                void CloseStretch()
                {
                    if (rules.MaximumEarthwork > 0 && Math.Abs(deepest.Value) > rules.MaximumEarthwork)
                        violations.Add(new RoadViolation(RoadRule.Earthwork, deepest.Distance, Math.Abs(deepest.Value), rules.MaximumEarthwork));
                    deepest = default;
                }
            }

            // One uniform grade when tight curves allow it. Otherwise they get the reduced grade and the rest climbs more
            // steeply. Vertical curves lie outside the tight curves; stretches too close for two of them are joined.
            (double Grade, double InCurves, Func<double, double> Level) GradeProfile(double total)
            {
                double rise = z1 - z0, uniform = rise / total, sign = Math.Sign(rise), reduced = rules.CurveGrade;
                (double, double, Func<double, double>) even = (uniform, uniform, d => z0 + uniform * d);
                var tight = new List<(double From, double To)>();
                double chainage = 0;
                for (int k = 0; k < parts.Count; chainage += parts[k++].Part.Length)
                    if (parts[k].Part.IsArc && 1 / Math.Abs(parts[k].Part.From) < RoadRules.TightCurveRadius)
                    {
                        double before = k > 0 && parts[k - 1].Part.From != parts[k - 1].Part.To ? parts[k - 1].Part.Length : 0;
                        double after = k < parts.Count - 1 && parts[k + 1].Part.From != parts[k + 1].Part.To ? parts[k + 1].Part.Length : 0;
                        tight.Add((chainage - before, chainage + parts[k].Part.Length + after));
                    }
                if (tight.Count == 0 || Math.Abs(uniform) <= reduced) return even;

                var gentle = tight;
                double grade = 0, into = 0, outOf = 0, covered = -1;
                for (int iteration = 0; iteration < 100; iteration++)
                {
                    double sum = gentle.Sum(t => t.To - t.From);
                    grade = (Math.Abs(rise) - reduced * sum) / (total - sum);
                    // A much steeper line between the curves would only break the other grade rule.
                    if (total - sum < 1e-6 || grade * 100 > rules.MaximumGradePercent * (1 + 1e-6)) return even;
                    if (Math.Abs(sum - covered) < 1e-6) break;
                    covered = sum;
                    // Tangent lengths R * change / 2; uphill the grade line bends down into the curve and up after it.
                    into = (sign > 0 ? rules.CrestRadius : rules.SagRadius) * (grade - reduced) / 2;
                    outOf = (sign > 0 ? rules.SagRadius : rules.CrestRadius) * (grade - reduced) / 2;
                    gentle = new List<(double From, double To)>();
                    foreach (var (a, b) in tight)
                    {
                        double from = a - 2 * into < 0 ? 0 : a - into, to = b + 2 * outOf > total ? total : b + outOf;
                        if (gentle.Count > 0 && from - gentle[gentle.Count - 1].To < into + outOf) gentle[gentle.Count - 1] = (gentle[gentle.Count - 1].From, Math.Max(to, gentle[gentle.Count - 1].To));
                        else gentle.Add((from, to));
                    }
                }
                double saved = grade - reduced;
                return (sign * grade, sign * reduced, d =>
                {
                    double height = grade * d;
                    foreach (var (from, to) in gentle)
                    {
                        if (from > d + into) break;
                        height -= saved * Math.Max(0, Math.Min(d, to) - from);
                        if (from > 0) height -= Rounding(d - from, into);
                        if (to < total) height += Rounding(d - to, outOf);
                    }
                    return z0 + sign * height;
                });

                // The parabola of a vertical curve above the broken grade line.
                double Rounding(double x, double tangent) => Math.Abs(x) < tangent ? saved * (tangent - Math.Abs(x)) * (tangent - Math.Abs(x)) / (4 * tangent) : 0;
            }

            // The grade a curve of this radius gets if the straights keep the grade of the line.
            double GradeIn(double radius) => radius < RoadRules.TightCurveRadius ? Math.Sign(slope) * Math.Min(Math.Abs(slope), rules.CurveGrade) : slope;
            double Middle(int segment) => (s[segment] + s[segment + 1]) / 2;
            // Neighbouring corners share a leg equally, less the straight between them.
            double Before(int v, double done) => Math.Max(v == 1 ? 0 : Middle(v - 1) + gap / 2, done > 0 ? done + gap : 0);
            double After(int v) => v == n - 1 ? s[n] : Middle(v) - gap / 2;
            bool HasRoom(int v, double from, double to) => Shortest(Turn(heading[v - 1], heading[v]), rules) <= Math.Min(s[v] - from, to - s[v]) + 1e-9;
            void Straight(double to) { if (to - at > 1e-9) { parts.Add((At(at), new Part(to - at, 0, 0), false)); at = to; } }
            void Chain(Pose pose, List<Part> added, bool bend)
            {
                foreach (var part in added) { if (part.Length <= 1e-9) continue; parts.Add((pose, part, bend)); pose = pose.Move(part, part.Length); }
            }
            double? Ground(double x, double y)
            {
                var sample = surface.Sample(x, y);
                return sample.IsValid && sample.Flags == SurfaceSampleFlags.None ? sample.Value : null;
            }
            int Segment(double d)
            {
                int i = Array.BinarySearch(s, d);
                return Math.Max(0, Math.Min(n - 1, i >= 0 ? i : ~i - 1));
            }
            Pose At(double d)
            {
                int i = Segment(d);
                return new Pose(line[i].X + (d - s[i]) * Math.Cos(heading[i]), line[i].Y + (d - s[i]) * Math.Sin(heading[i]), heading[i]);
            }
            double Deviation(Pose start, List<Part> added, double from, double grade, double step, double stopAt = double.PositiveInfinity)
            {
                double worst = 0;
                foreach (var (d, p) in Trace(start, added, step))
                {
                    worst = Ground(p.X, p.Y) is double z ? Math.Max(worst, Math.Abs(z - z0 - slope * from - grade * d)) : double.PositiveInfinity;
                    if (worst >= stopAt) break;
                }
                return worst;
            }

            // The largest radius whose curve does not leave the ground noticeably more than the best one.
            (double Tangent, List<Part> Parts) Corner(int v, double turn, double room)
            {
                double half = Math.Tan(Math.Abs(turn) / 2), low = Math.Max(rules.MinimumRadius, rules.TransitionParameter / Math.Sqrt(Math.Abs(turn)));
                var options = new List<(double Tangent, List<Part> Parts, double Deviation)>();
                if (Shortest(turn, rules) <= room + 1e-9)
                    for (double radius = low; options.Count < 30; radius *= 1.25)
                    {
                        var curve = new Curve(radius, rules.TransitionParameter);
                        double tangent = curve.Ahead + curve.Aside * half;
                        if (tangent > room + 1e-6 && options.Count > 0) break;
                        var added = new List<Part>();
                        if (curve.Add(added, Math.Sign(turn), Math.Abs(turn))) options.Add((tangent, added, Deviation(At(s[v] - tangent), added, s[v] - tangent, GradeIn(radius), 5) + Lost(slope * 2 * tangent - GradeIn(radius) * added.Sum(p => p.Length))));
                        else if (tangent > room) break;
                    }
                if (options.Count == 0)
                {
                    // No room for a proper curve: a plain arc as wide as possible, reported as a broken rule.
                    double radius = room / half;
                    return (room, new List<Part> { new Part(radius * Math.Abs(turn), Math.Sign(turn) / radius, Math.Sign(turn) / radius) });
                }
                double best = options.Min(o => o.Deviation);
                var chosen = options.Last(o => o.Deviation <= best + 0.25);
                return (chosen.Tangent, chosen.Parts);
            }

            Bend? FindBend(int v, double done, double radius)
            {
                var curve = new Curve(radius, rules.TransitionParameter * radius / rules.MinimumRadius);
                double reach = 14 * radius, spacing = Math.Max(radius / 6, 0.5), first = done > 0 ? done + gap : 0;
                var found = new List<Bend>();
                for (double from = s[v] - spacing / 2; from > Math.Max(first, s[v] - reach); from -= spacing)
                {
                    token.ThrowIfCancellationRequested();
                    int previous = Segment(from);
                    if (previous > 0 && s[previous] > done && Spoils(previous, Before(previous, done), Math.Min(from - gap, After(previous)))) continue;
                    var start = At(from);
                    for (double to = s[v] + spacing / 2; to < Math.Min(s[n], s[v] + reach); to += spacing)
                    {
                        int following = Segment(to) + 1;
                        if (following < n && Spoils(following, Math.Max(to + gap, Before(following, 0)), After(following))) continue;
                        foreach (var added in Paths(start, At(to), curve))
                        {
                            var bend = new Bend { From = from, To = to, Start = start, Parts = added };
                            double length = bend.Length;
                            bend.Cost = Lost(slope * (to - from) - GradeIn(radius) * length) + 0.02 * length; // the length term keeps a small spike in the line from becoming a long loop
                            if (radius >= rules.MinimumRadius || bend.Turn > 2 * Math.PI / 3) found.Add(bend);
                        }
                    }
                }
                // Reading the ground is slow; costs only grow by it, so the search ends when no bend can beat the best.
                Bend? best = null;
                double bestCost = double.PositiveInfinity;
                foreach (var bend in found.OrderBy(b => b.Cost))
                {
                    if (bend.Cost >= bestCost) break;
                    double cost = bend.Cost + Deviation(bend.Start, bend.Parts, bend.From, GradeIn(radius), radius / 3, bestCost - bend.Cost);
                    if (cost < bestCost && !Crosses(bend, reach, radius / 3)) { best = bend; bestCost = cost; }
                }
                return best;
            }

            // Whether a corner that can be rounded properly would lose that by the shorter tangent.
            bool Spoils(int corner, double from, double to) => !HasRoom(corner, from, to) && HasRoom(corner, Before(corner, 0), After(corner));

            // Whether the bend meets itself or the legs next to it.
            bool Crosses(Bend bend, double reach, double leg)
            {
                var path = new List<(double X, double Y)>();
                for (double d = Math.Max(0, bend.From - reach); d < bend.From; d += leg) path.Add((At(d).X, At(d).Y));
                path.AddRange(Trace(bend.Start, bend.Parts, leg).Select(p => (p.Pose.X, p.Pose.Y)));
                for (double d = bend.To + leg; d < Math.Min(s[n], bend.To + reach); d += leg) path.Add((At(d).X, At(d).Y));
                for (int i = 1; i < path.Count; i++)
                    for (int j = i + 2; j < path.Count; j++)
                        if (Cross(path[i - 1], path[i], path[j - 1], path[j])) return true;
                return false;
            }

            // Fewer, longer legs through the line's own vertices: cheapest sum of earthwork, corners, and corners without room.
            IReadOnlyList<(double X, double Y)> Fit(IReadOnlyList<(double X, double Y)> raw, double[] along, double rawSlope)
            {
                const int Window = 40;
                int last = raw.Count - 1;
                var legs = new (double Cost, double Heading, double Length)[last + 1, Window + 1];
                var cost = new double[last + 1, Window + 1]; // cheapest way to vertex j whose last leg started k vertices earlier
                var from = new int[last + 1, Window + 1];
                for (int j = 1; j <= last; j++)
                {
                    token.ThrowIfCancellationRequested();
                    for (int k = 1; k <= Math.Min(j, Window); k++)
                    {
                        int i = j - k;
                        double dx = raw[j].X - raw[i].X, dy = raw[j].Y - raw[i].Y, length = Math.Sqrt(dx * dx + dy * dy), work = 0;
                        cost[j, k] = double.PositiveInfinity;
                        // A chord much shorter than its stretch of line would change the grade.
                        if (length < 0.98 * (along[j] - along[i])) { legs[j, k] = (double.PositiveInfinity, 0, length); continue; }
                        int count = k == 1 ? 1 : Math.Max(2, (int)Math.Ceiling(length / 10));
                        for (int q = 1; q < count && work < double.PositiveInfinity; q++)
                        {
                            double t = (double)q / count, off = Ground(raw[i].X + t * dx, raw[i].Y + t * dy) is double z ? Math.Abs(z - z0 - rawSlope * (along[i] + t * (along[j] - along[i]))) : double.PositiveInfinity;
                            work += (off + (rules.MaximumEarthwork > 0 && off > rules.MaximumEarthwork ? 100 : 0)) * length / count / 20;
                        }
                        work += Lost(rawSlope * (along[j] - along[i] - length));
                        legs[j, k] = (work, Math.Atan2(dy, dx), length);
                        if (double.IsInfinity(work)) continue;
                        if (i == 0) { cost[j, k] = work; continue; }
                        for (int p = 1; p <= Math.Min(i, Window); p++)
                        {
                            if (double.IsInfinity(cost[i, p])) continue;
                            var before = legs[i, p];
                            double turn = Turn(before.Heading, legs[j, k].Heading);
                            double room = Math.Min(i - p == 0 ? before.Length : (before.Length - gap) / 2, j == last ? length : (length - gap) / 2);
                            double corner = Shortest(turn, rules) <= room + 1e-9 ? 1 + turn * turn : 200;
                            double sum = cost[i, p] + work + corner;
                            if (sum < cost[j, k]) { cost[j, k] = sum; from[j, k] = p; }
                        }
                    }
                }
                int step = Enumerable.Range(1, Math.Min(last, Window)).OrderBy(k => cost[last, k]).First();
                if (double.IsInfinity(cost[last, step])) return raw;
                var kept = new List<(double X, double Y)> { raw[last] };
                for (int j = last; j > 0;)
                {
                    int earlier = from[j, step];
                    j -= step; step = earlier;
                    kept.Add(raw[j]);
                }
                kept.Reverse();
                return kept;
            }
        }

        /// <summary>The shortest tangent that holds a permitted curve for this turn (clothoid series, exact to a millimetre here).</summary>
        private static double Shortest(double turn, RoadRules rules)
        {
            turn = Math.Abs(turn);
            if (turn < 1e-9) return 0;
            if (turn > Math.PI / 2) return double.PositiveInfinity; // rounding would cut the point off: this is a switchback
            double radius = Math.Max(rules.MinimumRadius, rules.TransitionParameter / Math.Sqrt(turn)), length = rules.TransitionParameter * rules.TransitionParameter / radius;
            return length / 2 - length * length * length / (240 * radius * radius) + (radius + length * length / (24 * radius)) * Math.Tan(turn / 2);
        }

        // A curve that climbs as much as the line it replaces keeps the legs on the ground; height lost there lasts
        // for the whole line, so it weighs five times as much as a peak inside a curve.
        private static double Lost(double height) => 5 * Math.Abs(height);

        private static double[] Chainage(IReadOnlyList<(double X, double Y)> line)
        {
            var s = new double[line.Count];
            for (int i = 1; i < s.Length; i++)
            {
                double dx = line[i].X - line[i - 1].X, dy = line[i].Y - line[i - 1].Y, d = Math.Sqrt(dx * dx + dy * dy);
                if (!(d > 0) || !NeutralCandidateSolver.Finite(d)) throw new ArgumentException("The line has repeated or invalid points.", nameof(line));
                s[i] = s[i - 1] + d;
            }
            return s;
        }

        private static void AddCrossings(List<ProfileSample> p, List<RoadViolation> violations)
        {
            for (int i = 1; i < p.Count; i++)
                for (int j = i + 2; j < p.Count;)
                {
                    if (Cross((p[i - 1].X, p[i - 1].Y), (p[i].X, p[i].Y), (p[j - 1].X, p[j - 1].Y), (p[j].X, p[j].Y))) violations.Add(new RoadViolation(RoadRule.Crossing, p[i].Distance, p[j].Distance, 0));
                    // Chords are at most 5 m, so nothing nearer in the list than this can reach back.
                    double dx = p[j].X - p[i].X, dy = p[j].Y - p[i].Y;
                    j += Math.Max(1, (int)(Math.Sqrt(dx * dx + dy * dy) / 5) - 2);
                }
        }

        private static double Side((double X, double Y) a, (double X, double Y) b, (double X, double Y) p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        private static bool Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d) =>
            Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;

        private static IEnumerable<(double Distance, Pose Pose)> Trace(Pose pose, List<Part> parts, double step)
        {
            double done = 0;
            yield return (0, pose);
            foreach (var part in parts)
            {
                int count = (int)Math.Ceiling(part.Length / step);
                for (int i = 1; i <= count; i++) yield return (done + part.Length * i / count, pose.Move(part, part.Length * i / count));
                pose = pose.Move(part, part.Length); done += part.Length;
            }
        }

        private static double Turn(double from, double to) => Math.Atan2(Math.Sin(to - from), Math.Cos(to - from));

        /// <summary>
        /// Paths of one curve shape between two poses, without near-full circles: curve–straight–curve and curve–curve–curve
        /// (Dubins paths; the clothoids only move the centres ahead of and further aside from the tangent points).
        /// </summary>
        private static IEnumerable<List<Part>> Paths(Pose a, Pose b, Curve c)
        {
            double lean = Math.Atan2(c.Aside, c.Ahead), span = 2 * Math.Sqrt(c.Ahead * c.Ahead + c.Aside * c.Aside);
            foreach (int first in new[] { 1, -1 })
                foreach (int last in new[] { 1, -1 })
                {
                    double ax = a.X + c.Ahead * Math.Cos(a.Heading) - first * c.Aside * Math.Sin(a.Heading), ay = a.Y + c.Ahead * Math.Sin(a.Heading) + first * c.Aside * Math.Cos(a.Heading);
                    double bx = b.X - c.Ahead * Math.Cos(b.Heading) - last * c.Aside * Math.Sin(b.Heading), by = b.Y - c.Ahead * Math.Sin(b.Heading) + last * c.Aside * Math.Cos(b.Heading);
                    double d = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)), angle = Math.Atan2(by - ay, bx - ax);
                    if (first == last || d >= 2 * c.Aside)
                    {
                        double heading = first == last ? angle : angle + first * Math.Asin(2 * c.Aside / d);
                        double straight = (first == last ? d : Math.Sqrt(d * d - 4 * c.Aside * c.Aside)) - 2 * c.Ahead;
                        if (straight >= 0 && Build((first, Arc(first, a.Heading, heading)), straight, (last, Arc(last, heading, b.Heading))) is { } path) yield return path;
                    }
                    if (first != last || d >= 2 * span || d < 1e-9) continue;
                    foreach (int side in new[] { 1, -1 })
                    {
                        double toMiddle = angle + side * Math.Acos(d / (2 * span));
                        double mx = ax + span * Math.Cos(toMiddle), my = ay + span * Math.Sin(toMiddle);
                        double enter = toMiddle + first * lean, leave = Math.Atan2(by - my, bx - mx) - first * lean;
                        if (Build((first, Arc(first, a.Heading, enter)), 0, (-first, Arc(-first, enter, leave)), (first, Arc(first, leave, b.Heading))) is { } path) yield return path;
                    }
                }

            List<Part>? Build((int Side, double Turn) one, double straight, params (int Side, double Turn)[] rest)
            {
                var parts = new List<Part>();
                if (one.Turn >= 1.5 * Math.PI || !c.Add(parts, one.Side, one.Turn)) return null;
                if (straight > 0) parts.Add(new Part(straight, 0, 0));
                foreach (var (side, turn) in rest) if (turn >= 1.5 * Math.PI || !c.Add(parts, side, turn)) return null;
                return parts;
            }

            static double Arc(int side, double from, double to)
            {
                double turn = side * (to - from) % (2 * Math.PI);
                if (turn < 0) turn += 2 * Math.PI;
                return turn > 2 * Math.PI - 1e-9 ? 0 : turn;
            }
        }
    }
}
