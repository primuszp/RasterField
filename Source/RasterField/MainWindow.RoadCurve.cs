using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RasterField.Interpolation;
using RasterField.Rasters;
using RasterField.Vectors;
using static RasterField.L;

namespace RasterField
{
    /// <summary>Road axis with arcs and switchback bends, derived from a finished neutral line.</summary>
    public sealed partial class MainWindow
    {
        private static LayerRecipe RoadCurveRecipe(LayerRecipe design, RoadRules rules) =>
            new("road-curve", design.Source, new Dictionary<string, string>(design.Parameters)
            {
                ["radius"] = LayerRecipe.Num(rules.MinimumRadius), ["switchback"] = LayerRecipe.Num(rules.SwitchbackRadius),
                ["transition"] = LayerRecipe.Num(rules.TransitionParameter), ["straight"] = LayerRecipe.Num(rules.MinimumStraight),
                ["maxGrade"] = LayerRecipe.Num(rules.MaximumGradePercent), ["curveGrade"] = LayerRecipe.Num(rules.CurveGradeReductionPercent),
                ["minGrade"] = LayerRecipe.Num(rules.MinimumGradePercent), ["crest"] = LayerRecipe.Num(rules.CrestRadius), ["sag"] = LayerRecipe.Num(rules.SagRadius),
                ["earthwork"] = LayerRecipe.Num(rules.MaximumEarthwork), ["platform"] = LayerRecipe.Num(rules.PlatformWidth),
                ["cutSlope"] = LayerRecipe.Num(rules.CutSlope), ["fillSlope"] = LayerRecipe.Num(rules.FillSlope),
            });

        private static RoadRules RoadRulesOf(LayerRecipe recipe) => new()
        {
            MinimumRadius = recipe.Get("radius", 12.0), SwitchbackRadius = recipe.Get("switchback", 0.0),
            TransitionParameter = recipe.Get("transition", 0.0), MinimumStraight = recipe.Get("straight", 0.0),
            MaximumGradePercent = recipe.Get("maxGrade", 0.0), CurveGradeReductionPercent = recipe.Get("curveGrade", 0.0),
            MinimumGradePercent = recipe.Get("minGrade", 0.0), CrestRadius = recipe.Get("crest", 0.0), SagRadius = recipe.Get("sag", 0.0), MaximumEarthwork = recipe.Get("earthwork", 0.0),
            PlatformWidth = recipe.Get("platform", 0.0), CutSlope = recipe.Get("cutSlope", 0.0), FillSlope = recipe.Get("fillSlope", 0.0),
        };

        private async Task<LayerRecipe?> AskRoadCurveRecipeAsync(LayerRecipe design)
        {
            var editor = new RoadRulesEditor(1);
            if (design.Operation == "road-curve") editor.Rules = RoadRulesOf(design);
            else if (_designRules.Rules is { MinimumRadius: > 0 } current) editor.Rules = current;
            var rules = await Dialogs.ShowAsync<RoadRules?>(this, T("Road axis"),
                editor,
                Dialogs.Primary(T(design.Operation == "road-curve" ? "Recompute" : "Apply → new layer")), () => editor.Rules, null, width: 440);
            return rules == null ? null : RoadCurveRecipe(design, rules);
        }

        private async Task<bool> CreateRoadCurveAsync(LayerRecipe recipe, bool showSection = true)
        {
            bool made = false;
            await RunRecipeAsync(recipe, T("Fitting curves…"), result =>
            {
                var layer = (VectorLayer)AddRecipeResult(recipe, result);
                layer.LineWidth = 3;
                if (showSection) ShowRoadSection(layer.Name, result);
                made = true;
            });
            return made;
        }

        private void ShowRoadSection(string name, RecipeResult result)
        {
            var road = result.Road!;
            ShowLongitudinalSection(name, SectionSeries(road.Samples, road.GradeLine, L.F("Grade line · {0}", RoadGrades(road))), EarthworkText(result.Earthwork) + RoadCurveSummary(road));
        }

        private static string RoadGrades(RoadCurve road) => road.CurveGradePercent == road.GradePercent ? L.F("{0:0.###}%", road.GradePercent)
            : L.F("{0:0.##}%, in tight curves {1:0.##}%", road.GradePercent, road.CurveGradePercent);

        private static string EarthworkText(RoadEarthwork? volumes)
        {
            if (volumes == null) return "";
            double balance = volumes.Cut - volumes.Fill;
            string text = L.F("Cut {0:N0} m³ · fill {1:N0} m³", volumes.Cut, volumes.Fill) + " · " + (balance >= 0 ? L.F("surplus {0:N0} m³", balance) : L.F("shortage {0:N0} m³", -balance)) + "\n";
            return volumes.IncompleteLength > 0 ? text + L.F("⚠ The volumes are too small: along {0:N0} m a side slope does not reach the terrain.", volumes.IncompleteLength) + "\n" : text;
        }

        private static string RoadCurveSummary(RoadCurve road)
        {
            string text = double.IsInfinity(road.SmallestRadius) ? T("Straight line, no curves")
                : L.F("Smallest radius {0:0.#} m · {1} switchback(s)", road.SmallestRadius, road.Hairpins);
            text += "\n" + (road.Violations.Count == 0 ? T("✓ Every design rule is kept.") : L.F("⚠ {0} place(s) break a design rule:", road.Violations.Count));
            foreach (var violation in road.Violations.Take(6)) text += "\n• " + RoadViolationText(violation);
            return road.Violations.Count > 6 ? text + "\n• " + L.F("and {0} more, marked on the map", road.Violations.Count - 6) : text;
        }

        private static string RoadViolationText(RoadViolation v)
        {
            string at = string.Format(CultureInfo.InvariantCulture, "{0}+{1:000}", (int)v.Distance / 1000, (int)v.Distance % 1000);
            return v.Rule switch
            {
                RoadRule.Radius => L.F("{0}: radius {1:0.#} m, at least {2:0.#} m needed", at, v.Value, v.Limit),
                RoadRule.Transition => L.F("{0}: no room for transition curves", at),
                RoadRule.Straight => L.F("{0}: straight of {1:0.#} m between curves, at least {2:0.#} m needed", at, v.Value, v.Limit),
                RoadRule.MaximumGrade => L.F("grade {0:0.##}%, at most {1:0.##}% allowed", v.Value, v.Limit),
                RoadRule.CurveGrade => L.F("{0}: grade {1:0.##}% in a tight curve, at most {2:0.##}% allowed", at, v.Value, v.Limit),
                RoadRule.MinimumGrade => L.F("grade {0:0.##}%, at least {1:0.##}% needed for drainage", v.Value, v.Limit),
                RoadRule.Earthwork => L.F("{0}: cut or fill {1:0.0} m, at most {2:0.0} m allowed", at, v.Value, v.Limit),
                _ => L.F("{0}: the axis crosses itself", at),
            };
        }

        private static async Task<RecipeResult> ComputeRoadCurveAsync(RasterLayer source, LayerRecipe recipe, CancellationToken token)
        {
            var doc = source.Document;
            int band = recipe.Get("band", 0);
            if (band < 0 || band >= doc.Bands.Count) throw new InvalidOperationException("Invalid road-curve source band.");
            var line = NeutralDesignRecord.FromJson(recipe.Parameters["design"]).Vertices.Select(v => (v[0], v[1])).ToList();
            var (road, volumes) = await Task.Run(() =>
            {
                var surface = new WorldSurfaceSampler(SurfaceSampler.BSpline(doc.Bands[band]), doc.GeoReference);
                var rules = RoadRulesOf(recipe);
                var axis = RoadCurve.Create(surface, line, rules, token);
                return (axis, RoadEarthwork.Measure(surface, axis, rules, token));
            }, token);
            string summary = L.F("Length {0:N1} m · grade {1}", road.Length, RoadGrades(road)) + " · " + (EarthworkText(volumes) + RoadCurveSummary(road)).Replace("\n", " ");
            var vector = VectorDocumentLike(source);
            var axis = new VectorPolyline { Attribute = summary };
            foreach (var p in road.Samples) axis.Points.Add((p.X, p.Y));
            vector.Objects.Add(axis);
            var labels = new List<string?> { null };
            foreach (var violation in road.Violations)
            {
                var p = road.Samples.First(sample => sample.Distance >= violation.Distance);
                string text = RoadViolationText(violation);
                vector.Objects.Add(new VectorPoint { X = p.X, Y = p.Y, Attribute = text });
                labels.Add(text);
            }
            return new RecipeResult(null, vector, null, labels, L.F("{0} · road axis with curves", source.Name), summary, SeriesColors[1], road, volumes);
        }

        private static ErvDocument VectorDocumentLike(RasterLayer source)
        {
            var space = source.Document.Header.CoordinateSpace;
            var doc = ErvDocument.Create(space.Projection, space.Datum);
            doc.Header.CoordinateSpace.Units = space.Units;
            doc.Header.CoordinateSpace.CoordinateType = space.CoordinateType;
            return doc;
        }
    }
}
