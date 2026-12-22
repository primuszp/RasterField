using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RasterField.Rasters;
using RasterField.Vectors;
using Xunit;

namespace RasterField.Tests;

[Collection("Avalonia")]
public sealed class NeutralDesignUiTests
{
    private readonly HeadlessUnitTestSession _session;
    public NeutralDesignUiTests(AvaloniaTestFixture fixture) => _session = fixture.Session;
    private static T Field<T>(MainWindow window, string name) =>
        (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    private static object? Invoke(MainWindow window, string name, params object[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    private static Task Call(MainWindow window, string name, params object[] args) => (Task)Invoke(window, name, args)!;

    private static async Task Idle(MainWindow window)
    {
        for (int i = 0; i < 200 && Field<bool>(window, "_designBusy"); i++) await Task.Delay(10);
        Assert.False(Field<bool>(window, "_designBusy"));
    }

    private static async Task WithTerrain(Func<MainWindow, RasterView, string, Task> action, bool flat = false)
    {
        string directory = Path.Combine(Path.GetTempPath(), "neutral-design-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string settings = AppSettings.SettingsPath();
        byte[]? prior = File.Exists(settings) ? File.ReadAllBytes(settings) : null;
        try
        {
            var raster = new Raster(120, 120);
            for (int y = 0; y < 120; y++)
                for (int x = 0; x < 120; x++) raster[y, x] = (float)(100 + (flat ? 0 : 0.125 * (x + 0.5)));
            string path = Path.Combine(directory, "terrain.ers");
            ErsDocument.Create(raster, 0, 120, 1, 1).Save(path);
            using var window = new MainWindow();
            var view = Field<RasterView>(window, "_view");
            view.AddLayerFromPath(path);
            Invoke(window, "SetPathTool", PathTool.NeutralLine);
            await action(window, view, directory);
        }
        finally
        {
            if (prior != null) File.WriteAllBytes(settings, prior);
            else if (File.Exists(settings)) File.Delete(settings);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public Task Interactive_click_history_profile_finish_and_project_round_trip() => _session.Dispatch(() =>
        WithTerrain(async (window, view, directory) =>
        {
            Assert.Equal(0, Field<TabControl>(window, "_neutralWorkspace").SelectedIndex);
            await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
            var session = Field<NeutralDesignSession>(window, "_designSession");
            var first = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
            await Call(window, "DispatchNeutralPointAsync", first.X, first.Y);
            Assert.Equal(2, session.Vertices.Count);
            Assert.Empty(view.DrawOrder.OfType<VectorLayer>());
            Assert.NotEmpty((System.Collections.Generic.List<string>)Invoke(window, "UnsavedLayerNames")!);
            Assert.False(Field<NumericUpDown>(window, "_designGrade").IsEnabled);

            await Call(window, "ChangeDesignHistoryAsync", false);
            Assert.Single(session.Vertices);
            // Undo history also contains work that would be lost on close.
            Assert.NotEmpty((System.Collections.Generic.List<string>)Invoke(window, "UnsavedLayerNames")!);
            await Call(window, "ChangeDesignHistoryAsync", true);
            Assert.Equal(2, session.Vertices.Count);
            Field<NumericUpDown>(window, "_designStep").Value = 7;
            await Idle(window);
            Assert.Equal(7, session.Step);
            var next = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
            await Call(window, "DispatchNeutralPointAsync", next.X, next.Y);
            Assert.Equal(3, session.Vertices.Count);
            Assert.Equal(27, session.End.Distance, 6);
            Assert.Equal(2, Field<ProfileSeries[]>(window, "_designSeries").Length);

            var vertices = session.Vertices.Select(p => (p.X, p.Y)).ToArray();
            Invoke(window, "FinishDesign");
            var layer = Assert.Single(view.DrawOrder.OfType<VectorLayer>());
            Assert.Equal("neutral-design", layer.Recipe!.Operation);
            var record = NeutralDesignRecord.FromJson(layer.Recipe.Parameters["design"]);
            Assert.Equal(3, record.Vertices.Length);
            Assert.Equal(vertices, Assert.IsType<VectorPolyline>(Assert.Single(layer.Document.Objects)).Points);

            string project = Path.Combine(directory, "design.rfproj");
            typeof(MainWindow).GetField("_projectPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            await Call(window, "SaveProjectAsync", false);
            Assert.Empty((System.Collections.Generic.List<string>)Invoke(window, "UnsavedLayerNames")!);
            using var restored = new MainWindow();
            await restored.LoadProjectAsync(project);
            var restoredLayer = Assert.Single(Field<RasterView>(restored, "_view").DrawOrder.OfType<VectorLayer>());
            Assert.Equal(vertices, Assert.IsType<VectorPolyline>(Assert.Single(restoredLayer.Document.Objects)).Points);
            Assert.Equal(record.ToJson(), NeutralDesignRecord.FromJson(restoredLayer.Recipe!.Parameters["design"]).ToJson());
        }), CancellationToken.None);

    [Fact]
    public Task Click_on_a_guide_leads_a_long_stretch_that_undo_takes_back_at_once() => _session.Dispatch(() =>
        WithTerrain(async (window, view, _) =>
        {
            Field<NumericUpDown>(window, "_designStep").Value = 5;
            await Call(window, "DispatchNeutralPointAsync", 40.0, 60.0);
            var session = Field<NeutralDesignSession>(window, "_designSession");
            var guide = Field<System.Collections.Generic.IReadOnlyList<NeutralCandidate>[]>(window, "_designGuides")[0];
            Assert.True(guide.Count > 8);
            await Call(window, "DispatchNeutralPointAsync", guide[7].X, guide[7].Y);
            Assert.Equal(8, session.Segments.Count);
            Assert.Equal((guide[7].X, guide[7].Y), (session.End.X, session.End.Y));
            await Call(window, "ChangeDesignHistoryAsync", false);
            Assert.Empty(session.Segments);
            await Call(window, "ChangeDesignHistoryAsync", true);
            Assert.Equal(8, session.Segments.Count);
        }), CancellationToken.None);

    [Fact]
    public Task Handles_continue_the_line_at_either_end_and_finished_ends_start_the_next_one() => _session.Dispatch(() =>
        WithTerrain(async (window, view, _) =>
        {
            Field<NumericUpDown>(window, "_designStep").Value = 5;
            async Task Lead(int segments)
            {
                var guide = Field<System.Collections.Generic.IReadOnlyList<NeutralCandidate>[]>(window, "_designGuides").First(g => g.Count >= segments);
                await Call(window, "DispatchNeutralPointAsync", guide[segments - 1].X, guide[segments - 1].Y);
            }
            NeutralDesignSession Session() => Field<NeutralDesignSession>(window, "_designSession");
            await Call(window, "DispatchNeutralPointAsync", 60.0, 60.0);
            await Lead(4);
            var end = Session().End;

            await Call(window, "SwitchDesignEndAsync");
            Assert.Equal((60.0, 60.0), (Session().End.X, Session().End.Y));
            Assert.Equal(-5, Session().GradePercent);
            await Lead(3);
            Assert.Equal(7, Session().Segments.Count);
            var start = Session().End;
            Assert.Equal(100 + 0.125 * 60 - 0.05 * 15, start.Elevation, 3);

            // Undo takes back the three segments, then returns to the first end, then goes on with its clicks.
            await Call(window, "ChangeDesignHistoryAsync", false);
            Assert.Equal(4, Session().Segments.Count);
            await Call(window, "ChangeDesignHistoryAsync", true);
            Assert.Equal((start.X, start.Y), (Session().End.X, Session().End.Y));
            await Call(window, "ChangeDesignHistoryAsync", false);
            await Call(window, "ChangeDesignHistoryAsync", false);
            Assert.Equal((end.X, end.Y), (Session().End.X, Session().End.Y));
            await Call(window, "ChangeDesignHistoryAsync", false);
            Assert.Empty(Session().Segments);
            await Call(window, "ChangeDesignHistoryAsync", true);

            // A line drawn at both ends is stored from its start, with the grade that was asked for.
            await Call(window, "SwitchDesignEndAsync");
            await Lead(3);
            Invoke(window, "CaptureActiveDesign");
            var draft = Field<NeutralDesignDraft>(window, "_activeDesignDraft");
            Assert.True(draft.Reversed);
            draft.Validate();
            var layer = (VectorLayer)Invoke(window, "FinishDesign")!;
            var record = NeutralDesignRecord.FromJson(layer.Recipe!.Parameters["design"]);
            Assert.Equal(5, record.GradePercent);
            Assert.Equal((start.X, start.Y, end.X, end.Y), (record.Vertices[0][0], record.Vertices[0][1], record.Vertices[^1][0], record.Vertices[^1][1]));
            Assert.Equal(35, record.Vertices[^1][3], 6);

            Invoke(window, "SetPathTool", PathTool.NeutralLine);
            var handles = (System.Collections.Generic.IReadOnlyList<(double X, double Y)>)typeof(RasterView).GetField("_neutralHandles", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
            Assert.Equal(new[] { (start.X, start.Y), (end.X, end.Y) }, handles);
        }), CancellationToken.None);

    [Fact]
    public Task Zones_around_lines_combine_and_come_back_with_the_project() => _session.Dispatch(() =>
        WithTerrain(async (window, view, directory) =>
        {
            var make = typeof(MainWindow).GetMethod("ZoneRecipe", BindingFlags.Static | BindingFlags.NonPublic)!;
            Task Buffer(string wkt) => Call(window, "CreateDerivedAsync", make.Invoke(null, new object[] { view.ActiveLayer!, "line", wkt, 5.0 })!, "");
            await Buffer("LINESTRING (20 60, 100 60)");
            await Buffer("LINESTRING (60 20, 60 100)");
            var zones = view.VectorLayers.ToArray();
            Assert.Equal(2, zones.Select(z => z.Name).Distinct().Count());
            var combine = typeof(MainWindow).GetMethod("CombineZonesAsync", BindingFlags.Instance | BindingFlags.NonPublic, new[] { typeof(VectorLayer), typeof(VectorLayer), typeof(int) })!;
            await (Task)combine.Invoke(window, new object[] { zones[0], zones[1], 1 })!;
            var common = view.VectorLayers.Single(l => !zones.Contains(l));
            Assert.Equal(100, ZoneGeometry.Zones(common.Document).Area, 6);
            string project = Path.Combine(directory, "zones.rfproj");
            typeof(MainWindow).GetField("_projectPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            await Call(window, "SaveProjectAsync", false);
            using var restored = new MainWindow();
            await restored.LoadProjectAsync(project);
            var again = Field<RasterView>(restored, "_view").VectorLayers.Single(l => l.Name == common.Name);
            Assert.Equal(100, ZoneGeometry.Zones(again.Document).Area, 6);
        }), CancellationToken.None);

    [Fact]
    public Task Forest_access_plans_trails_measures_the_opened_area_and_updates_in_place() => _session.Dispatch(() =>
        WithTerrain(async (window, view, directory) =>
        {
            Field<ListBox>(window, "_designMode").SelectedIndex = 1;
            Field<RoadRulesEditor>(window, "_designRules").Rules = new RoadRules { MinimumRadius = 4, MaximumGradePercent = 5 };
            Field<NumericUpDown>(window, "_designStep").Value = 5;
            await Call(window, "DispatchNeutralPointAsync", 30.0, 60.0);
            await Call(window, "DispatchNeutralPointAsync", 60.0, 60.0);
            Invoke(window, "FinishDesign");
            var road = view.VectorLayers.Single();

            // A second road may branch off anywhere along the first one.
            view.SetViewState(60, 60, 0.25);
            Invoke(window, "SetPathTool", PathTool.NeutralLine);
            var line = road.Document.Objects.OfType<VectorPolyline>().Single().Points;
            var middle = ((line[2].X + line[3].X) / 2, (line[2].Y + line[3].Y) / 2);
            var snapped = ((double X, double Y))Invoke(window, "SnapToFinishedLine", middle.Item1 + 0.5, middle.Item2 + 0.5)!;
            Assert.InRange(Math.Abs((line[3].X - line[2].X) * (snapped.Y - line[2].Y) - (line[3].Y - line[2].Y) * (snapped.X - line[2].X)), 0, 1e-6);
            Assert.Equal((100.0, 10.0), Invoke(window, "SnapToFinishedLine", 100.0, 10.0));

            Field<NumericUpDown>(window, "_accessReach").Value = 5;
            Field<NumericUpDown>(window, "_accessLength").Value = 40;
            await Call(window, "PlanSkidTrailsAsync");
            var layers = view.VectorLayers.ToArray();
            Assert.Equal(3, layers.Length);
            var zone = layers.Single(l => l.Recipe!.Operation == "zone");
            var trails = layers.Single(l => l.Recipe!.Operation == "skid-trails");
            Assert.True(view.DrawOrder.ToList().IndexOf(zone) < view.DrawOrder.ToList().IndexOf(road)); // the lines stay on top
            double small = ZoneGeometry.Zones(zone.Document).Area;
            Assert.InRange(small, 2000, 120 * 120);
            Assert.Contains(((int)(100 * small / 14400)).ToString(System.Globalization.CultureInfo.InvariantCulture), zone.Lineage); // the percentage shown is the buffer's share of the terrain
            Assert.DoesNotContain(trails, Field<System.Collections.Generic.Dictionary<VectorLayer, bool>>(window, "_accessRoadChoices").Keys);

            Field<NumericUpDown>(window, "_accessLength").Value = 80;
            await Call(window, "PlanSkidTrailsAsync");
            Assert.Equal(3, view.VectorLayers.Count);
            Assert.True(ZoneGeometry.Zones(zone.Document).Area > small);

            string project = Path.Combine(directory, "access.rfproj");
            typeof(MainWindow).GetField("_projectPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            await Call(window, "SaveProjectAsync", false);
            using var restored = new MainWindow();
            await restored.LoadProjectAsync(project);
            var again = Field<RasterView>(restored, "_view").VectorLayers.ToArray();
            Assert.Equal(trails.Lineage, again.Single(l => l.Recipe?.Operation == "skid-trails").Lineage);
            Assert.Equal(ZoneGeometry.Zones(zone.Document).Area, ZoneGeometry.Zones(again.Single(l => l.Recipe?.Operation == "zone").Document).Area, 3);
        }), CancellationToken.None);

    [Fact]
    public Task A_main_trail_keeps_its_own_grade_and_counts_apart_from_the_roads() => _session.Dispatch(() =>
        WithTerrain(async (window, view, directory) =>
        {
            async Task Make(string kind, double ax, double ay, double bx, double by)
            {
                Field<ListBox>(window, "_designMode").SelectedIndex = 1;
                Invoke(window, "SetPathTool", PathTool.NeutralLine);
                var picking = typeof(MainWindow).GetField("_accessPicking", BindingFlags.Instance | BindingFlags.NonPublic)!;
                picking.SetValue(window, Enum.Parse(picking.FieldType, kind));
                await Call(window, "DispatchNeutralPointAsync", ax, ay);
                await Call(window, "DispatchNeutralPointAsync", bx, by);
                Field<Button>(window, "_designFinish").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(50);
                window.OwnedWindows.Single().GetVisualDescendants().OfType<Button>().Last(b => b.IsDefault || b.Classes.Contains("accent")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 100 && picking.GetValue(window)!.ToString() != "None"; i++) await Task.Delay(20);
                Assert.Empty(window.OwnedWindows);
            }
            Field<RoadRulesEditor>(window, "_designRules").Rules = new RoadRules { MinimumRadius = 4, MaximumGradePercent = 5 };
            Field<NumericUpDown>(window, "_designStep").Value = 5;
            Field<NumericUpDown>(window, "_accessMainGrade").Value = 3;
            await Make("Road", 30, 60, 60, 60);
            await Make("MainTrail", 60, 60, 90, 60);
            var main = view.VectorLayers.Single(l => l.Recipe!.Parameters.ContainsKey("main-trail"));
            Assert.InRange(Math.Abs(main.DesignData!.Record.GradePercent), 0.1, 3 + 1e-9); // its own limit, not the road's 5 %
            Assert.True(main.IsVisible);
            Assert.Single(view.VectorLayers, l => l.Recipe!.Operation == "road-curve"); // the main trail gets no road axis
            Assert.Single(Field<StackPanel>(window, "_accessMainTrails").Children);

            Field<NumericUpDown>(window, "_accessReach").Value = 5;
            await Call(window, "PlanSkidTrailsAsync");
            string text = Field<TextBlock>(window, "_accessResult").Text!;
            Assert.Contains(L.F("Main trails: {0:N0} m · {1:0.#} m/ha", 1, 1).Split(':')[0], text);
            string loose = L.F("Does not reach a road: {0}", main.Name);
            Assert.DoesNotContain(loose, text);
            string roads = view.VectorLayers.Single(l => l.Recipe!.Operation == "skid-trails").Recipe!.Parameters["roads"];
            Assert.Equal(2, ZoneGeometry.LinePoints(roads).Count());

            string project = Path.Combine(directory, "main.rfproj");
            typeof(MainWindow).GetField("_projectPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            await Call(window, "SaveProjectAsync", false);
            using var restored = new MainWindow();
            await restored.LoadProjectAsync(project);
            Assert.Single(Field<RasterView>(restored, "_view").VectorLayers, l => l.Recipe!.Parameters.ContainsKey("main-trail"));

            await Make("MainTrail", 30, 90, 60, 90); // starts away from every road
            await Call(window, "ShowOpenedAreaAsync");
            Assert.EndsWith(L.F("Does not reach a road: {0}", L.F("Main trail {0}", 2)), Field<TextBlock>(window, "_accessResult").Text!);
        }), CancellationToken.None);

    [Fact]
    public Task Two_picked_points_give_a_reviewable_line_a_layer_and_its_section() => _session.Dispatch(() =>
        WithTerrain(async (window, view, _) =>
        {
            Field<ListBox>(window, "_designMode").SelectedIndex = 1;
            Field<RoadRulesEditor>(window, "_designRules").Rules = new RoadRules { MinimumRadius = 4, MaximumGradePercent = 5 };
            Field<NumericUpDown>(window, "_designStep").Value = 5;
            await Call(window, "DispatchNeutralPointAsync", 30.0, 60.0);
            Assert.Null(Field<NeutralDesignSession?>(window, "_designSession"));
            Assert.Single(view.CurrentPath);
            await Call(window, "DispatchNeutralPointAsync", 60.0, 60.0);
            var session = Field<NeutralDesignSession>(window, "_designSession");
            Assert.Equal((60.0, 60.0), (session.End.X, session.End.Y));
            Assert.InRange(session.GradePercent, 3.5, 5 + 1e-9);
            Assert.True(Field<bool>(window, "_designPaused"));
            Assert.True(Field<Button>(window, "_designFinish").IsEnabled);
            var expected = Field<ProfileSeries[]>(window, "_designSeries");
            Invoke(window, "FinishDesign");
            var layer = Assert.Single(view.DrawOrder.OfType<VectorLayer>());
            typeof(MainWindow).GetMethod("ShowLongitudinalSection", BindingFlags.Instance | BindingFlags.NonPublic, new[] { typeof(VectorLayer) })!.Invoke(window, new object[] { layer });
            var section = Assert.Single(window.OwnedWindows.OfType<ProfileWindow>());
            var series = (System.Collections.Generic.IReadOnlyList<ProfileSeries>)typeof(ProfileWindow).GetField("_series", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(section)!;
            Assert.Equal(expected[0].Samples.Count, series[0].Samples.Count);
            Assert.Equal(expected[1].Samples[^1].Value, series[1].Samples[^1].Value);
            section.Close();
        }), CancellationToken.None);

    [Fact]
    public Task Finished_line_gets_a_curved_road_axis_with_its_section() => _session.Dispatch(() =>
        WithTerrain(async (window, view, directory) =>
        {
            Field<ListBox>(window, "_designMode").SelectedIndex = 1;
            Field<RoadRulesEditor>(window, "_designRules").Rules = new RoadRules { MinimumRadius = 4, MaximumGradePercent = 5 };
            Field<NumericUpDown>(window, "_designStep").Value = 5;
            await Call(window, "DispatchNeutralPointAsync", 30.0, 60.0);
            await Call(window, "DispatchNeutralPointAsync", 60.0, 60.0);
            Invoke(window, "FinishDesign");
            var neutral = Assert.Single(view.DrawOrder.OfType<VectorLayer>());
            var make = typeof(MainWindow).GetMethod("RoadCurveRecipe", BindingFlags.Static | BindingFlags.NonPublic)!;
            await Call(window, "CreateRoadCurveAsync", make.Invoke(null, new object[] { neutral.Recipe!, new RoadRules { MinimumRadius = 4, PlatformWidth = 6, CutSlope = 1.5, FillSlope = 2 } })!);
            var road = view.DrawOrder.OfType<VectorLayer>().Single(l => l != neutral);
            Assert.Equal("road-curve", road.Recipe!.Operation);
            var points = ((VectorPolyline)road.Document.Objects.Single()).Points;
            Assert.Equal((30.0, 60.0), points[0]);
            Assert.Equal((60.0, 60.0), points[^1]);
            Assert.True(points.Count > ((VectorPolyline)neutral.Document.Objects.Single()).Points.Count);
            Assert.Single(window.OwnedWindows.OfType<ProfileWindow>()).Close();
            string project = Path.Combine(directory, "road.rfproj");
            typeof(MainWindow).GetField("_projectPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            await Call(window, "SaveProjectAsync", false);
            using var restored = new MainWindow();
            await restored.LoadProjectAsync(project);
            var again = Field<RasterView>(restored, "_view").DrawOrder.OfType<VectorLayer>().Single(l => l.Recipe!.Operation == "road-curve");
            Assert.Equal(points, ((VectorPolyline)again.Document.Objects.Single()).Points);
        }), CancellationToken.None);

    [Fact]
    public void Section_ticks_fall_on_round_distances() =>
        Assert.Equal(new[] { 0.0, 500, 1000, 1500, 2000 }, ProfileChartControl.Ticks(0, 2140, 5));

    [Fact]
    public Task Tool_switch_pause_and_resume_keep_the_working_line_and_refresh_stale_candidates() => _session.Dispatch(() =>
        WithTerrain(async (window, view, _) =>
        {
            await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
            var first = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
            await Call(window, "DispatchNeutralPointAsync", first.X, first.Y);
            var session = Field<NeutralDesignSession>(window, "_designSession");
            Invoke(window, "SetPathTool", PathTool.Measure);
            Assert.True(Field<bool>(window, "_designPaused"));
            Assert.False(view.NeutralDesignActive);
            Assert.Equal(2, session.Vertices.Count);
            Field<NumericUpDown>(window, "_designStep").Value = 6;
            Assert.Equal(6, session.Step);
            Invoke(window, "SetPathTool", PathTool.NeutralLine);
            await Call(window, "RefreshDesignCandidatesAsync");
            var next = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
            await Call(window, "DispatchNeutralPointAsync", next.X, next.Y);
            Assert.Equal(26, session.End.Distance, 6);
        }), CancellationToken.None);

    [Fact]
    public Task Flat_terrain_checks_the_clicked_direction_and_keeps_warning_acceptance_explicit() => _session.Dispatch(() =>
        WithTerrain(async (window, view, _) =>
        {
            Field<NumericUpDown>(window, "_designGrade").Value = 0;
            await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
            Assert.True(Field<NeutralCandidateSearch>(window, "_designSearch").SampledLevelCircle);
            await Call(window, "DispatchNeutralPointAsync", 80.0, 60.0);
            var session = Field<NeutralDesignSession>(window, "_designSession");
            Assert.Equal(70, session.End.X, 6);
            await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
            Assert.Single(session.Segments);
            Assert.True(Field<Button>(window, "_designAcceptWarning").IsVisible);
            await Call(window, "AcceptDesignWarningAsync");
            Assert.Equal(2, session.Segments.Count);
            Assert.True(session.Segments[^1].Warnings.HasFlag(NeutralDesignWarning.ReverseTurn));
            Assert.Empty(view.DrawOrder.OfType<VectorLayer>());
        }, flat: true), CancellationToken.None);

    [Fact]
    public Task Switching_sources_pauses_and_prevents_accepting_old_candidates() => _session.Dispatch(() =>
        WithTerrain(async (window, view, directory) =>
        {
            await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
            var session = Field<NeutralDesignSession>(window, "_designSession");
            var candidate = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
            view.AddLayerFromPath(Path.Combine(directory, "terrain.ers"));
            Assert.True(Field<bool>(window, "_designPaused"));
            await Call(window, "DispatchNeutralPointAsync", candidate.X, candidate.Y);
            Assert.Single(session.Vertices);
            Assert.False(Field<Button>(window, "_designFinish").IsEnabled);
        }), CancellationToken.None);

    [Fact]
    public Task Draft_project_preserves_redo_target_and_can_resume() => _session.Dispatch(() => WithTerrain(async (window, view, directory) =>
    {
        await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
        var first = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
        await Call(window, "DispatchNeutralPointAsync", first.X, first.Y);
        Invoke(window, "SetDesignTarget", first.X + 10, first.Y);
        await Call(window, "ChangeDesignHistoryAsync", false);
        string project = Path.Combine(directory, "draft.rfproj");
        typeof(MainWindow).GetField("_projectPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
        await Call(window, "SaveProjectAsync", false);
        Assert.False((bool)Invoke(window, "DesignsDirty")!);
        using var restored = new MainWindow(); await restored.LoadProjectAsync(project);
        var draft = Assert.Single(Field<System.Collections.Generic.List<NeutralDesignDraft>>(restored, "_designDrafts"));
        Assert.NotNull(draft.Target); Assert.Equal(0, draft.AcceptedSegments);
        await Call(restored, "RestoreDesignDraftAsync", draft);
        Assert.True(Field<bool>(restored, "_designPaused"));
        var session = Field<NeutralDesignSession>(restored, "_designSession");
        Assert.True(session.CanRedo);
        await Call(restored, "ChangeDesignHistoryAsync", true);
        Assert.Equal(first.X, session.End.X); Assert.Equal(first.Y, session.End.Y);
        Assert.True((bool)Invoke(restored, "DesignsDirty")!);
    }), CancellationToken.None);

    [Fact]
    public Task Continuous_drawing_stops_at_target_and_warning_without_auto_acceptance() => _session.Dispatch(() => WithTerrain(async (window, view, _) =>
    {
        await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
        var candidate = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
        Invoke(window, "SetDesignTarget", candidate.X, candidate.Y);
        typeof(MainWindow).GetField("_designPointer", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, (candidate.X + 10, candidate.Y + 25));
        typeof(MainWindow).GetField("_continuousRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
        await Call(window, "ContinuousDesignTickAsync");
        Assert.Single(Field<NeutralDesignSession>(window, "_designSession").Segments);
        Assert.False(Field<bool>(window, "_continuousRunning"));
        Assert.True((bool)Invoke(window, "DesignTargetReached")!);
        Invoke(window, "SetPathTool", PathTool.Measure);
        Assert.False(Field<bool>(window, "_continuousRunning"));
    }), CancellationToken.None);

    [Fact]
    public Task Stored_geometry_loads_without_terrain_and_drafts_remain_in_project() => _session.Dispatch(() => WithTerrain(async (window, view, directory) =>
    {
        await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
        var candidate = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
        await Call(window, "DispatchNeutralPointAsync", candidate.X, candidate.Y);
        Invoke(window, "CaptureActiveDesign");
        var draft = Field<NeutralDesignDraft>(window, "_activeDesignDraft");
        var project = new RasterField.Projects.ProjectDocument();
        project.NeutralDesigns.Add(draft);
        project.Layers.Add(new RasterField.Projects.ProjectLayer { Kind = "vector", Name = "stored", DesignData = draft });
        string path = Path.Combine(directory, "offline.rfproj"); project.Save(path);
        using var restored = new MainWindow(); await restored.LoadProjectAsync(path);
        var restoredView = Field<RasterView>(restored, "_view");
        Assert.False(restoredView.HasRasterLayers);
        Assert.Equal(2, restoredView.DrawOrder.OfType<VectorLayer>().Count());
        Assert.All(restoredView.DrawOrder.OfType<VectorLayer>(), v => Assert.Equal((candidate.X, candidate.Y), Assert.IsType<VectorPolyline>(Assert.Single(v.Document.Objects)).Points[^1]));
        Assert.Single(Field<System.Collections.Generic.List<NeutralDesignDraft>>(restored, "_designDrafts"));
        await Call(restored, "SaveProjectAsync", false);
        var saved = RasterField.Projects.ProjectDocument.Load(path);
        Assert.Single(saved.NeutralDesigns); Assert.Single(saved.Layers);
        restoredView.AddLayerFromPath(Path.Combine(directory, "terrain.ers"));
        await Call(restored, "RestoreDesignDraftAsync", Field<System.Collections.Generic.List<NeutralDesignDraft>>(restored, "_designDrafts")[0]);
        Assert.Equal(2, Field<NeutralDesignSession>(restored, "_designSession").Vertices.Count);
    }), CancellationToken.None);

    [Fact]
    public Task Variants_keep_independent_geometry_grade_and_target_and_detect_changed_terrain() => _session.Dispatch(() => WithTerrain(async (window, view, directory) =>
    {
        await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
        var first = Field<NeutralCandidate[]>(window, "_designCandidates")[0];
        await Call(window, "DispatchNeutralPointAsync", first.X, first.Y);
        Invoke(window, "SetDesignTarget", first.X + 20, first.Y);
        await Call(window, "CreateDesignVariantAsync", 3m);
        var drafts = Field<System.Collections.Generic.List<NeutralDesignDraft>>(window, "_designDrafts");
        Assert.Equal(2, drafts.Count); Assert.Equal(5, drafts[0].Record.GradePercent); Assert.Equal(3, drafts[1].Record.GradePercent);
        Assert.Equal(drafts[0].Record.Vertices[0], drafts[1].Record.Vertices[0]);
        Field<NumericUpDown>(window, "_designRadius").Value = 4;
        Invoke(window, "CaptureActiveDesign");
        Assert.Equal(10, drafts[0].Target!.Radius); Assert.Equal(4, drafts[1].Target!.Radius);
        await Call(window, "RestoreDesignDraftAsync", drafts[0]);
        Assert.Equal(2, Field<NeutralDesignSession>(window, "_designSession").Vertices.Count);
        Assert.Equal(5, Field<NeutralDesignSession>(window, "_designSession").GradePercent);
        view.ActiveLayer!.Document.Band![0, 0] += 1; // Even a distant terrain edit invalidates the source signature.
        await Call(window, "RestoreDesignDraftAsync", drafts[1]);
        Assert.Null(Field<NeutralDesignSession?>(window, "_designSession"));
        Assert.Equal(2, drafts.Count);
    }), CancellationToken.None);

    [Fact]
    public Task Continuous_mode_stops_before_a_reverse_turn_and_does_not_accept_the_warning() => _session.Dispatch(() => WithTerrain(async (window, view, _) =>
    {
        Field<NumericUpDown>(window, "_designGrade").Value = 0;
        await Call(window, "DispatchNeutralPointAsync", 50.0, 60.0);
        await Call(window, "DispatchNeutralPointAsync", 80.0, 60.0);
        typeof(MainWindow).GetField("_designPointer", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, (30.0, 60.0));
        typeof(MainWindow).GetField("_continuousRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
        await Call(window, "ContinuousDesignTickAsync");
        Assert.False(Field<bool>(window, "_continuousRunning"));
        Assert.Single(Field<NeutralDesignSession>(window, "_designSession").Segments);
        Assert.True(Field<Button>(window, "_designAcceptWarning").IsVisible);
    }, flat: true), CancellationToken.None);
}
