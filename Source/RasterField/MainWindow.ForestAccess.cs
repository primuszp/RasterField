using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Overlay;
using RasterField.Rasters;
using RasterField.Vectors;
using static RasterField.L;
using Geometry = NetTopologySuite.Geometries.Geometry;

namespace RasterField
{
    /// <summary>Forest access: roads, main trails on neutral lines, the permanent skid trails between them and the area they open up.</summary>
    public sealed partial class MainWindow
    {
        private const int AccessTab = 4;
        private enum AccessPick { None, Road, MainTrail }
        private readonly StackPanel _accessRoads = new() { Spacing = 2 }, _accessMainTrails = new() { Spacing = 2 };
        private readonly Dictionary<VectorLayer, bool> _accessRoadChoices = new();
        private readonly ComboBox _accessArea = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        private List<VectorLayer> _accessAreas = new();
        private readonly NumericUpDown _accessReach = new() { Value = 20, Minimum = 1, Maximum = 1000, Increment = 5, FormatString = "0.##", Width = 92 };
        private readonly NumericUpDown _accessMainGrade = new() { Value = 20, Minimum = 1, Maximum = 100, Increment = 1, FormatString = "0.##", Width = 92 };
        private readonly NumericUpDown _accessGrade = new() { Value = 30, Minimum = 1, Maximum = 100, Increment = 5, FormatString = "0.##", Width = 92 };
        private readonly NumericUpDown _accessLength = new() { Value = 400, Minimum = 10, Maximum = 100000, Increment = 50, FormatString = "0", Width = 92 };
        private readonly TextBlock _accessResult = new() { TextWrapping = TextWrapping.Wrap };
        private AccessPick _accessPicking;
        private bool _accessPickingArea;

        private TabItem BuildAccessTab()
        {
            static Button Wide(string text, Func<Task> action)
            {
                var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                button.Click += async (_, _) => await action();
                return button;
            }
            static Control Tip(Control field, string text) { ToolTip.SetTip(field, text); return field; }
            Button NewLine(string text, AccessPick kind) => Wide(text, () =>
            {
                _designMode.SelectedIndex = 1;
                SetPathTool(PathTool.NeutralLine);
                _accessPicking = kind;
                return Task.CompletedTask;
            });
            var draw = Wide(T("Draw area"), () =>
            {
                SetPathTool(PathTool.Zone);
                _analysisTabs.SelectedIndex = AccessTab;
                _accessPickingArea = true;
                _accessResult.Text = T("Click the corners, then double-click.");
                return Task.CompletedTask;
            });
            _view.PathFinished += async (_, _) => await KeepDrawnAreaAsync();
            var plan = Wide(T("Plan skid trails"), PlanSkidTrailsAsync);
            plan.Classes.Add("accent");
            var mainForm = Dialogs.Form((T("Main trail grade (%)"), Tip(_accessMainGrade, T("The largest; the line keeps one even grade."))));
            var form = Dialogs.Form(
                (T("Reach (m)"), Tip(_accessReach, T("Winching distance on each side; trails are twice as far apart."))),
                (T("Grade (%)"), Tip(_accessGrade, T("The largest along a trail."))),
                (T("Longest way (m)"), Tip(_accessLength, T("Along the trails to a road or main trail."))));
            foreach (var (field, name) in new (Control, string)[] { (_accessArea, "Area"), (_accessMainGrade, "Main trail grade (%)"), (_accessReach, "Reach (m)"), (_accessGrade, "Grade (%)"), (_accessLength, "Longest way (m)") })
                Avalonia.Automation.AutomationProperties.SetName(field, T(name));
            var callout = new Border { Child = _accessResult };
            callout.Classes.Add("callout");
            _accessResult.Text = T("Pick the roads, then plan the trails.");
            // Posted: a new layer gets its recipe, which tells a road from a trail, only after this event.
            _view.LayersChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAccess);
            RefreshAccess();
            return new TabItem
            {
                Header = T("Forest access"),
                Content = new ScrollViewer
                {
                    Content = new StackPanel
                    {
                        Margin = new Avalonia.Thickness(10), Spacing = 8,
                        Children = { Dialogs.Captioned(T("Area"), _accessArea), draw, Dialogs.Captioned(T("Roads"), _accessRoads), NewLine(T("+ New road"), AccessPick.Road),
                            Dialogs.Captioned(T("Main trails"), _accessMainTrails), mainForm, NewLine(T("+ New main trail"), AccessPick.MainTrail), form, plan, callout, Wide(T("Opened-up area"), ShowOpenedAreaAsync) },
                    },
                },
            };
        }

        /// <summary>Opens the panel; from a trail layer, with the values it was made with.</summary>
        private LayerRecipe? ShowAccessPanel(LayerRecipe? recipe = null)
        {
            _accessPicking = AccessPick.None;
            SetPathTool(PathTool.None);
            if (!_leftDockVisible) { _leftDockVisible = true; ApplyDockVisibility(); }
            _analysisTabs.SelectedIndex = AccessTab;
            if (recipe != null)
            {
                _accessReach.Value = (decimal)recipe.Get("reach", 20.0);
                _accessGrade.Value = (decimal)recipe.Get("grade", 30.0);
                _accessLength.Value = (decimal)recipe.Get("length", 400.0);
                _accessArea.SelectedIndex = 1 + _accessAreas.FindIndex(l => AreaText(l) == recipe.Get("area", ""));
            }
            return null; // nothing to recompute yet: the panel's button does it
        }

        private void RefreshAccess()
        {
            // A road axis stands for the neutral line it was made from.
            var axes = _view.VectorLayers.Where(l => l.Recipe?.Operation == "road-curve").Select(l => l.Recipe!.Get("design", "")).ToHashSet();
            var roads = _view.VectorLayers.Where(l => l.Recipe?.Operation is not ("skid-trails" or "contours" or "streams" or "zone")
                && !(l.Recipe?.Operation == "neutral-design" && axes.Contains(l.Recipe.Get("design", ""))) && ZoneGeometry.Lines(l.Document) != null).ToList();
            foreach (var gone in _accessRoadChoices.Keys.Except(roads).ToList()) _accessRoadChoices.Remove(gone);
            _accessRoads.Children.Clear();
            _accessMainTrails.Children.Clear();
            foreach (var road in roads)
            {
                if (!_accessRoadChoices.ContainsKey(road)) _accessRoadChoices[road] = road.Recipe != null || road.DesignData != null; // a line from a file may be anything
                var box = new CheckBox { Content = new TextBlock { Text = road.Name, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = _accessRoadChoices[road] };
                box.IsCheckedChanged += (_, _) => _accessRoadChoices[road] = box.IsChecked == true;
                (IsMainTrail(road) ? _accessMainTrails : _accessRoads).Children.Add(box);
            }
            if (_accessRoads.Children.Count == 0) _accessRoads.Children.Add(Dialogs.Hint(T("No road yet.")));

            var chosen = _accessArea.SelectedIndex > 0 ? _accessAreas[_accessArea.SelectedIndex - 1] : null;
            _accessAreas = _view.VectorLayers.Where(l => l.Recipe?.Parameters.ContainsKey("area") != true && ZoneGeometry.HasZones(l.Document)).ToList();
            _accessArea.ItemsSource = _accessAreas.Select(l => l.Name).Prepend(T("Whole terrain")).ToList();
            _accessArea.SelectedIndex = chosen == null ? 0 : _accessAreas.IndexOf(chosen) + 1;
        }

        private static bool IsMainTrail(VectorLayer layer) => layer.Recipe is { Operation: "neutral-design" } r && r.Get("main-trail", false);

        private static string AreaText(VectorLayer? layer) => layer == null ? "" : ZoneGeometry.Zones(layer.Document).AsText();

        /// <summary>Keeps the area drawn from the panel as a layer of its own and selects it.</summary>
        private async Task KeepDrawnAreaAsync()
        {
            if (!_accessPickingArea || _view.CurrentPath.Count < 3 || _view.ActiveLayer is not { IsFrame: false } source) return;
            _accessPickingArea = false;
            var ring = new VectorPolygon();
            foreach (var p in _view.CurrentPath) ring.Points.Add(p);
            var drawn = ErvDocument.Create("RAW", "RAW");
            drawn.Objects.Add(ring);
            _view.ClearPath();
            ShowAccessPanel();
            _accessResult.Text = "";
            var recipe = ZoneRecipe(source, T("Area"), ZoneGeometry.Zones(drawn).AsText(), 0);
            recipe.Parameters["outline"] = "true"; // the terrain stays readable under it
            if (await CreateDerivedAsync(recipe, T("Creating the zone…")) is VectorLayer layer)
            {
                RefreshAccess();
                _accessArea.SelectedIndex = _accessAreas.IndexOf(layer) + 1;
            }
        }

        private async Task PlanSkidTrailsAsync()
        {
            if (await AccessInputAsync() is not { } input) return;
            var recipe = new LayerRecipe("skid-trails", input.Source, new Dictionary<string, string>
            {
                ["roads"] = ZoneGeometry.JoinLines(input.Roads, input.MainTrails), ["area"] = input.Area, ["reach"] = LayerRecipe.Num(input.Reach), ["band"] = LayerRecipe.Num(input.Source.ActiveBand),
                ["grade"] = LayerRecipe.Num((double)(_accessGrade.Value ?? 30)), ["length"] = LayerRecipe.Num((double)(_accessLength.Value ?? 400)),
            });
            if (await PlaceAccessLayerAsync(recipe, T("Planning skid trails…")) is not { } trails) return;
            trails.LineWidth = 1.5;
            await ShowOpenedAreaAsync();
        }

        private async Task ShowOpenedAreaAsync()
        {
            if (await AccessInputAsync() is not { } input) return;
            var trails = AccessLayer("skid-trails", input.Source, input.Area);
            string? trailLines = trails == null ? null : ZoneGeometry.Lines(trails.Document);
            string lines = ZoneGeometry.JoinLines(input.Roads, input.MainTrails);
            if (trailLines != null) lines = ZoneGeometry.JoinLines(lines, trailLines);
            var zone = await PlaceAccessLayerAsync(ZoneRecipe(input.Source, T("Opened-up area"), lines, input.Reach, input.Area), T("Creating the zone…"));
            if (zone == null) return;
            // Under the lines, right above the terrain.
            while (_view.DrawOrder.ToList() is var order && order.IndexOf(zone) is var at and > 0 && order[at - 1] is VectorLayer) _view.MoveLayerDown(zone);

            var area = AccessArea(input.Source, input.Area);
            double hectares = area.Area / 10000, roads = ZoneGeometry.Length(input.Roads, area), main = ZoneGeometry.Length(input.MainTrails, area), length = trailLines == null ? 0 : ZoneGeometry.Length(trailLines, area);
            _accessResult.Text = zone.Lineage + "\n" + L.F("Roads: {0:N0} m · {1:0.#} m/ha", roads, roads / hectares)
                + (main > 0 ? "\n" + L.F("Main trails: {0:N0} m · {1:0.#} m/ha", main, main / hectares) : "")
                + (length > 0 ? "\n" + L.F("Trails: {0:N0} m · {1:0.#} m/ha", length, length / hectares) : "")
                + (input.Loose.Length > 0 ? "\n" + L.F("Does not reach a road: {0}", input.Loose) : "");
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _accessResult.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
        }

        /// <summary>The panel's roads, main trails (and the names of those that reach no road), area and reach on the elevation layer, or null after telling what is missing.</summary>
        private async Task<(RasterLayer Source, string Roads, string MainTrails, string Loose, string Area, double Reach)?> AccessInputAsync()
        {
            RefreshAccess();
            var chosen = _accessRoadChoices.Where(c => c.Value).Select(c => (c.Key.Name, Main: IsMainTrail(c.Key), Lines: ZoneGeometry.Lines(c.Key.Document)!)).ToList();
            var roads = chosen.Where(c => !c.Main).Select(c => c.Lines).ToList();
            if (roads.Count == 0) { await MessageAsync(T("Forest access"), T("Pick a road first.")); return null; }
            var area = _accessArea.SelectedIndex > 0 ? _accessAreas[_accessArea.SelectedIndex - 1] : null;
            if (await NeutralSourceAsync(T("Forest access")) is not { } loaded) return null;
            string road = roads.Aggregate(ZoneGeometry.JoinLines), joined = road;
            var loose = chosen.Where(c => c.Main).ToList();
            string mainTrails = loose.Select(c => c.Lines).Aggregate(ZoneGeometry.NoLines, ZoneGeometry.JoinLines);
            // A main trail may reach the road through another one.
            while (loose.FindIndex(c => ZoneGeometry.Touch(c.Lines, joined)) is var next and >= 0)
            {
                joined = ZoneGeometry.JoinLines(joined, loose[next].Lines);
                loose.RemoveAt(next);
            }
            return (loaded.Source, road, mainTrails, string.Join(", ", loose.Select(c => c.Name)), AreaText(area), (double)(_accessReach.Value ?? 20));
        }

        private VectorLayer? AccessLayer(string operation, RasterLayer source, string area) => _view.VectorLayers.LastOrDefault(l =>
            l.Recipe is { } r && r.Operation == operation && ReferenceEquals(r.Source, source) && r.Parameters.TryGetValue("area", out var its) && its == area);

        /// <summary>Refreshes the area's own result layer in place, so trying other values does not pile up layers.</summary>
        private async Task<VectorLayer?> PlaceAccessLayerAsync(LayerRecipe recipe, string busyText)
        {
            var layer = AccessLayer(recipe.Operation, (RasterLayer)recipe.Source, recipe.Parameters["area"]);
            if (layer == null) return await CreateDerivedAsync(recipe, busyText) as VectorLayer;
            bool done = false;
            await RunRecipeAsync(recipe, busyText, r => { _view.ReplaceVectorDocument(layer, r.Vector!, r.Widths, r.Labels, r.Lineage, recipe, null); done = true; });
            return done ? layer : null;
        }

        private static async Task<RecipeResult> ComputeSkidTrailsAsync(RasterLayer source, LayerRecipe recipe, CancellationToken token)
        {
            var doc = source.Document;
            int band = recipe.Get("band", 0);
            if (band < 0 || band >= doc.Bands.Count) throw new InvalidOperationException(L.F("“{0}” is a streaming (large) dataset — clip a smaller region first.", source.Name));
            string area = recipe.Get("area", "");
            var options = new SkidTrailOptions { Reach = recipe.Get("reach", 20.0), MaximumGradePercent = recipe.Get("grade", 30.0), MaximumLength = recipe.Get("length", 400.0) };
            var trails = await Task.Run(() => SkidTrailPlanner.Plan(doc.Bands[band], doc.GeoReference, ZoneGeometry.LinePoints(recipe.Parameters["roads"]),
                area == "" ? null : ZoneGeometry.ToPolygons(ZoneGeometry.Buffer(area, 0), "m").Select(p => p.Points.ToList()), options, token), token);
            if (trails.Count == 0) throw new InvalidOperationException(T("No trail fits. Allow a steeper grade or a longer way."));
            var vector = VectorDocumentLike(source);
            foreach (var trail in trails)
            {
                var line = new VectorPolyline { Attribute = L.F("{0:N0} m · {1:N0} m to a road or main trail", trail.Length, trail.DistanceToRoad) };
                foreach (var p in trail.Points) line.Points.Add(p);
                vector.Objects.Add(line);
            }
            return new RecipeResult(null, vector, null, null, T("Skid trails"), L.F("{0} trails · {1:N0} m", trails.Count, trails.Sum(t => t.Length)), Color.FromRgb(0x20, 0x20, 0x20)); // dark: seen on every part of an elevation palette
        }

        /// <summary>The buffer of roads and trails inside an area, with the share it covers of the area's terrain cells.</summary>
        private static async Task<RecipeResult> ComputeOpenedAreaAsync(RasterLayer source, LayerRecipe recipe, string area, CancellationToken token)
        {
            var document = VectorDocumentLike(source);
            var raster = source.Raster ?? throw new InvalidOperationException(L.F("“{0}” is a streaming (large) dataset — clip a smaller region first.", source.Name));
            var geo = source.Document.GeoReference;
            var (opened, all) = await Task.Run(() =>
            {
                long Cells(IEnumerable<VectorPolygon> polygons) => polygons.Sum(p => ZonalStatistics.Compute(raster, geo, p.Points.ToList(), token).Count);
                var limits = AccessArea(source, area);
                var zone = ZoneGeometry.Combine(ZoneGeometry.Buffer(recipe.Parameters["geometry"], recipe.Get("distance", 0.0)), limits, SpatialFunction.Intersection);
                var polygons = ZoneGeometry.ToPolygons(ZoneGeometry.Buffer(zone, 0), "m").ToList();
                foreach (var polygon in polygons) document.Objects.Add(polygon);
                return (Cells(polygons), Cells(ZoneGeometry.ToPolygons(ZoneGeometry.Buffer(limits.AsText(), 0), "m")));
            }, token);
            if (opened == 0 || all == 0) throw new InvalidOperationException(T("The result is empty."));
            var (x, y) = source.Document.GroundCellSize;
            string text = L.F("Opened up: {0:0.#}% · {1:N1} of {2:N1} ha", 100.0 * opened / all, opened * x * y / 10000, all * x * y / 10000);
            return new RecipeResult(null, document, null, null, recipe.Get("name", ""), text, SeriesColors[3]);
        }

        /// <summary>The chosen area, or the outline of the whole terrain.</summary>
        private static Geometry AccessArea(RasterLayer source, string area)
        {
            if (area != "") return ZoneGeometry.Buffer(area, 0);
            var geo = source.Document.GeoReference;
            int w = source.Document.Header.RasterInfo.NrOfCellsPerLine, h = source.Document.Header.RasterInfo.NrOfLines;
            var ring = new[] { (0, 0), (w, 0), (w, h), (0, h), (0, 0) }.Select(c => geo.PixelToWorld(c.Item1, c.Item2)).Select(p => new Coordinate(p.X, p.Y));
            return new Polygon(new LinearRing(ring.ToArray()));
        }
    }
}
