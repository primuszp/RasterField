using System;
using System.Collections.Generic;

namespace RasterField.Rasters
{
    /// <summary>Limits a road axis has to keep. Zero switches a rule off, except for the smallest radius.</summary>
    public sealed class RoadRules
    {
        /// <summary>Curves below this radius (m) need a gentler grade.</summary>
        public const double TightCurveRadius = 100;

        /// <summary>Smallest curve radius in metres.</summary>
        public double MinimumRadius { get; set; } = 30;
        /// <summary>Smallest radius in switchbacks, in metres; zero uses <see cref="MinimumRadius"/>.</summary>
        public double SwitchbackRadius { get; set; }
        /// <summary>Clothoid parameter A = sqrt(L * R) in metres. Switchbacks scale it with their radius.</summary>
        public double TransitionParameter { get; set; }
        /// <summary>Shortest straight between two curves, in metres.</summary>
        public double MinimumStraight { get; set; }
        /// <summary>Largest grade in percent.</summary>
        public double MaximumGradePercent { get; set; }
        /// <summary>How much smaller the largest grade is where the radius is below 100 m, in percent of it.</summary>
        public double CurveGradeReductionPercent { get; set; }
        /// <summary>Smallest grade in percent, for drainage.</summary>
        public double MinimumGradePercent { get; set; }
        /// <summary>Smallest radius of convex vertical curves, in metres; zero leaves the grade line broken there.</summary>
        public double CrestRadius { get; set; }
        /// <summary>Smallest radius of concave vertical curves, in metres; zero leaves the grade line broken there.</summary>
        public double SagRadius { get; set; }
        /// <summary>Largest height difference between the terrain and the grade line, in metres.</summary>
        public double MaximumEarthwork { get; set; }
        /// <summary>Width of the level platform for the cut and fill volumes, in metres; zero leaves them out.</summary>
        public double PlatformWidth { get; set; }
        /// <summary>Horizontal run of the cut slopes for one metre of height; zero is a vertical wall.</summary>
        public double CutSlope { get; set; }
        /// <summary>Horizontal run of the fill slopes for one metre of height; zero is a vertical wall.</summary>
        public double FillSlope { get; set; }

        /// <summary>
        /// Rural limits by design speed (km/h) as listed in the University of Pécs lecture notes on road alignment (2018):
        /// smallest radius, clothoid parameter, largest grade, convex (stopping sight) and concave vertical radius. 90 km/h has no radius there and is left out.
        /// </summary>
        public static IReadOnlyList<(int Speed, double Radius, double Transition, double Grade, double Crest, double Sag)> DesignSpeeds { get; } = new[]
        {
            (30, 30.0, 21.0, 11.0, 160.0, 250.0), (40, 60, 32, 10, 350, 500), (50, 100, 48, 9, 700, 800), (60, 150, 64, 8, 1200, 1100),
            (70, 200, 85, 7, 2100, 1600), (80, 300, 130, 6, 3500, 2300), (100, 500, 180, 5.5, 8500, 3900),
        };

        /// <summary>The largest grade in tight curves as a fraction; infinite when there is no such rule.</summary>
        internal double CurveGrade => MaximumGradePercent > 0 && CurveGradeReductionPercent > 0 ? MaximumGradePercent * (1 - CurveGradeReductionPercent / 100) / 100 : double.PositiveInfinity;

        internal double Switchback => SwitchbackRadius > 0 ? Math.Min(SwitchbackRadius, MinimumRadius) : MinimumRadius;

        internal void Validate()
        {
            foreach (double v in new[] { SwitchbackRadius, TransitionParameter, MinimumStraight, MaximumGradePercent, CurveGradeReductionPercent, MinimumGradePercent, CrestRadius, SagRadius, MaximumEarthwork, PlatformWidth, CutSlope, FillSlope })
                if (!NeutralCandidateSolver.Finite(v) || v < 0) throw new ArgumentOutOfRangeException(nameof(RoadRules), "Road rules must be finite and not negative.");
            if (!NeutralCandidateSolver.Finite(MinimumRadius) || MinimumRadius <= 0) throw new ArgumentOutOfRangeException(nameof(RoadRules), "The smallest radius must be positive.");
        }
    }

    /// <summary>The rule a road axis breaks.</summary>
    public enum RoadRule
    {
        /// <summary>Radius below the smallest one.</summary>
        Radius,
        /// <summary>A curve without its transition curves.</summary>
        Transition,
        /// <summary>Too short a straight between two curves.</summary>
        Straight,
        /// <summary>Grade above the largest one.</summary>
        MaximumGrade,
        /// <summary>Grade above the reduced limit of tight curves.</summary>
        CurveGrade,
        /// <summary>Grade below the smallest one.</summary>
        MinimumGrade,
        /// <summary>Cut or fill above the largest one.</summary>
        Earthwork,
        /// <summary>The axis crosses itself.</summary>
        Crossing
    }

    /// <summary>One place where a rule is broken, with the value found there and its limit.</summary>
    public sealed class RoadViolation
    {
        internal RoadViolation(RoadRule rule, double distance, double value, double limit) { Rule = rule; Distance = distance; Value = value; Limit = limit; }
        /// <summary>The broken rule.</summary>
        public RoadRule Rule { get; }
        /// <summary>Chainage in metres.</summary>
        public double Distance { get; }
        /// <summary>The value found.</summary>
        public double Value { get; }
        /// <summary>The limit it breaks.</summary>
        public double Limit { get; }
    }
}
