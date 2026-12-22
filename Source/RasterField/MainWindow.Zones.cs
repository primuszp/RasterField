using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using NetTopologySuite.Operation.Overlay;
using RasterField.Rasters;
using RasterField.Vectors;
using static RasterField.L;

namespace RasterField
{
    /// <summary>Buffer zones around lines and operations between two zone layers.</summary>
    public sealed partial class MainWindow
    {
        private readonly NumericUpDown _zoneWidth = new() { Value = 20, Minimum = 0.01m, Maximum = 100000, Increment = 5, FormatString = "0.##", Width = 120 };

        /// <summary>The recipe holds the geometry itself, so the zone outlives the layers it was made from.</summary>
        private static LayerRecipe ZoneRecipe(RasterLayer source, string name, string wkt, double distance, string? area = null)
        {
            var recipe = new LayerRecipe("zone", source, new Dictionary<string, string> { ["name"] = name, ["geometry"] = wkt, ["distance"] = LayerRecipe.Num(distance) });
            if (area != null) recipe.Parameters["area"] = area; // an opened-up area: cut to this one (empty: the terrain) and measured
            return recipe;
        }

        private static async Task<RecipeResult> ComputeZoneAsync(RasterLayer source, LayerRecipe recipe, CancellationToken token)
        {
            double distance = recipe.Get("distance", 0.0);
            var document = VectorDocumentLike(source);
            if (recipe.Parameters.TryGetValue("area", out var area)) return await ComputeOpenedAreaAsync(source, recipe, area, token);
            string unit = L.UnitName(document.Header.CoordinateSpace.EffectiveUnits);
            var polygons = await Task.Run(() => ZoneGeometry.ToPolygons(ZoneGeometry.Buffer(recipe.Parameters["geometry"], distance), unit).ToList(), token);
            if (polygons.Count == 0) throw new InvalidOperationException(T("The result is empty."));
            foreach (var polygon in polygons) { if (recipe.Get("outline", false)) polygon.Fill = 0; document.Objects.Add(polygon); }
            string name = recipe.Get("name", "");
            if (distance > 0) name = L.F("Buffer {0:0.##}", distance) + " · " + name;
            return new RecipeResult(null, document, null, null, name, name, SeriesColors[distance > 0 ? 3 : 1]);
        }

        private async Task<LayerRecipe?> AskZoneRecipeAsync(LayerRecipe recipe)
        {
            _zoneWidth.Value = (decimal)recipe.Get("distance", 20.0);
            _zoneWidth.Minimum = 0; // a combined zone may stay as it is
            var updated = await AskZoneAsync(T("Buffer zone"), T("Recompute"), (L.F("Distance ({0})", DistanceUnit()), _zoneWidth));
            return updated ? new LayerRecipe("zone", recipe.Source, new Dictionary<string, string>(recipe.Parameters) { ["distance"] = LayerRecipe.Num((double)(_zoneWidth.Value ?? 0)) }) : null;
        }

        private Task<bool> AskZoneAsync(string title, string action, params (string Label, Control Field)[] rows)
        {
            foreach (var (label, field) in rows)
            {
                (field.Parent as Panel)?.Children.Remove(field); // the width field is shown again in every dialog
                Avalonia.Automation.AutomationProperties.SetName(field, label);
            }
            return Dialogs.ShowAsync(this, title, Dialogs.Form(rows), Dialogs.Primary(action), () => true, false, width: 420);
        }

        private static ComboBox LayerChoice(List<VectorLayer> layers, int selected) => new()
        {
            ItemsSource = layers.Select(l => l.Name).ToArray(), SelectedIndex = selected,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };

        /// <summary>Asks for a line layer and a distance, and adds the zone around its lines as a new layer.</summary>
        private async Task BufferAsync(VectorLayer? layer = null)
        {
            var layers = _view.VectorLayers.Where(l => ZoneGeometry.Lines(l.Document) != null).ToList();
            if (layers.Count == 0 || _view.ActiveLayer is not { IsFrame: false } source) { await MessageAsync(T("Buffer zone"), T("Load a terrain and a line first.")); return; }
            var choice = LayerChoice(layers, Math.Max(0, layer == null ? layers.Count - 1 : layers.IndexOf(layer)));
            _zoneWidth.Minimum = 0.01m;
            if (!await AskZoneAsync(T("Buffer zone"), T("Create"), (T("Line"), choice), (L.F("Distance ({0})", DistanceUnit()), _zoneWidth))) return;
            var from = layers[choice.SelectedIndex];
            await CreateDerivedAsync(ZoneRecipe(source, from.Name, ZoneGeometry.Lines(from.Document)!, (double)(_zoneWidth.Value ?? 20)), T("Creating the zone…"));
        }

        /// <summary>Joins, intersects or subtracts two zone layers into a new one.</summary>
        private async Task CombineZonesAsync(VectorLayer? layer = null)
        {
            var layers = _view.VectorLayers.Where(l => ZoneGeometry.HasZones(l.Document)).ToList();
            if (layers.Count < 2 || _view.ActiveLayer is not { IsFrame: false }) { await MessageAsync(T("Combine zones"), T("Two zone layers are needed.")); return; }
            int first = Math.Max(0, layer == null ? 0 : layers.IndexOf(layer));
            var a = LayerChoice(layers, first);
            var b = LayerChoice(layers, first == 0 ? 1 : 0);
            var operation = SegmentedList();
            operation.ItemsSource = new[] { T("Union"), T("Intersection"), T("Difference") };
            operation.SelectedIndex = 0;
            if (!await AskZoneAsync(T("Combine zones"), T("Create"), ("A", a), (T("Operation"), operation), ("B", b))) return;
            await CombineZonesAsync(layers[a.SelectedIndex], layers[b.SelectedIndex], operation.SelectedIndex);
        }

        private async Task CombineZonesAsync(VectorLayer a, VectorLayer b, int operation)
        {
            if (_view.ActiveLayer is not { IsFrame: false } source) return;
            var (name, sign, function) = operation switch
            {
                1 => (T("Intersection"), "∩", SpatialFunction.Intersection),
                2 => (T("Difference"), "−", SpatialFunction.Difference),
                _ => (T("Union"), "∪", SpatialFunction.Union),
            };
            string? wkt = null;
            await RunBusyAsync(T("Creating the zone…"), T("Operation failed"), T("Operation cancelled."),
                _ => ZoneGeometry.Combine(ZoneGeometry.Zones(a.Document), ZoneGeometry.Zones(b.Document), function), r => wkt = r);
            if (wkt != null) await CreateDerivedAsync(ZoneRecipe(source, $"{name}: {a.Name} {sign} {b.Name}", wkt, 0), T("Creating the zone…"));
        }
    }
}
