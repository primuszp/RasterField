using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using RasterField.Interpolation;
using RasterField.Rasters;
using RasterField.Vectors;
using static RasterField.L;

namespace RasterField
{
    public sealed partial class MainWindow
    {
        private readonly TabControl _neutralWorkspace = new();
        private readonly NumericUpDown _designGrade = new() { Value = 5, Minimum = -100, Maximum = 100, Increment = 0.1m, FormatString = "0.##", Width = 100 };
        private readonly NumericUpDown _designStep = new() { Value = 20, Minimum = 0.1m, Maximum = 10000, Increment = 1, FormatString = "0.##", Width = 100 };
        private readonly ListBox _designMode = SegmentedList();
        private readonly NumericUpDown _designMaxLength = new() { Value = 10000, Minimum = 1, Maximum = 1000000, Increment = 500, FormatString = "0.##", Width = 100 };
        private readonly NumericUpDown _designDeviation = new() { Value = 1, Minimum = 0.01m, Maximum = 100, Increment = 0.1m, FormatString = "0.##", Width = 100 };
        private readonly RoadRulesEditor _designRules = new(0);
        private readonly Button _designOtherEnd = new();
        private readonly Button _designSection = new();
        private (double X, double Y)? _designPointA;
        private IReadOnlyList<NeutralCandidate>[] _designGuides = Array.Empty<IReadOnlyList<NeutralCandidate>>();
        private int _designAhead = 1;
        // Segment counts where a click ended: undo and redo move by whole clicks, not by single segments.
        private readonly SortedSet<int> _designClicks = new();
        // The line as it was each time the user moved to its other end; undo returns there.
        private readonly Stack<(NeutralDesignSession Session, int[] Clicks)> _designEndSwitches = new();
        private readonly TextBlock _designSourceText = new() { TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.TextSecondary };
        private readonly TextBlock _designStatus = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _designPreviewText = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _designStats = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button _designStart = new();
        private readonly Button _designPause = new();
        private readonly Button _designUndo = new();
        private readonly Button _designRedo = new();
        private readonly Button _designFinish = new();
        private readonly Button _designAcceptWarning = new();
        private readonly Button _designSmallerStep = new();
        private readonly Button _designDiscard = new();
        private readonly ProgressBar _designProgress = new() { Height = 3, IsIndeterminate = true, IsVisible = false };
        private readonly ProfileChartControl _designChart = new() { Height = 180 };
        private readonly StackPanel _designSetup = new() { Spacing = 6 };
        private readonly StackPanel _designFooter = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
        private readonly StackPanel _designActions = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        private readonly Button _designCsv = new() { Content = "CSV…" };
        private NeutralDesignSession? _designSession;
        private RasterLayer? _designSource;
        private ErsDocument? _designDocument;
        private int _designBand;
        private CancellationTokenSource? _designCts;
        private long _designGeneration;
        private bool _designBusy, _designPaused, _designPickingStart;
        private NeutralCandidateSearch? _designSearch;
        private NeutralSegmentAssessment[] _designAssessments = Array.Empty<NeutralSegmentAssessment>();
        private NeutralCandidate[] _designCandidates = Array.Empty<NeutralCandidate>();
        private int _designSelected = -1;
        private NeutralSegmentAssessment? _designPendingWarning;
        private ProfileSeries[] _designSeries = Array.Empty<ProfileSeries>();
        private bool ConnectingTwoPoints => _designMode.SelectedIndex == 1;
        private bool InteractiveNeutral => _neutralWorkspace.SelectedIndex == 0;
        private bool HasUnfinishedDesign => DesignsDirty();

        private TabItem BuildNeutralLineTab()
        {
            // Initialize legacy recipe controls for compatibility, without exposing the old workflow.
            BuildAutomaticNeutralLineTab();
            var body = new StackPanel { Spacing = 10, Margin = new Thickness(10) };
            static Grid Row(string label, Control control, string tip)
            {
                Grid.SetColumn(control, 1);
                Avalonia.Automation.AutomationProperties.SetName(control, T(label));
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Background = Brushes.Transparent, // the tip also shows between the label and the field
                    Children = { new TextBlock { Text = T(label), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, control }
                };
                ToolTip.SetTip(row, T(tip));
                return row;
            }
            _designMode.ItemsSource = new[] { T("From a point"), T("Between two points") };
            _designMode.SelectedIndex = 0;
            _designSetup.Children.Add(_designMode);
            var signedGrade = Row("Grade (%)", _designGrade, "Positive rises, negative falls.");
            var maximumLength = Row("Longest line (m)", _designMaxLength, "The search gives up above this length.");
            maximumLength.IsVisible = false;
            _designSetup.Children.Add(signedGrade);
            _designSetup.Children.Add(maximumLength);
            _designSetup.Children.Add(Row("Deviation (m)", _designDeviation, "Warns where the terrain is farther from the line than this."));
            _designMode.SelectionChanged += (_, _) =>
            {
                signedGrade.IsVisible = !ConnectingTwoPoints; // two points: the rules hold the largest grade
                maximumLength.IsVisible = ConnectingTwoPoints;
                ForgetPointA();
                _designStatus.Text = DesignIntro();
                UpdateDesignControls();
            };
            body.Children.Add(_designSourceText);
            body.Children.Add(_designSetup);
            body.Children.Add(Row("Step (m)", _designStep, "Length of one straight segment."));
            ToolTip.SetTip(_designRules.Radius, T("0: no road axis is made."));
            body.Children.Add(new Expander { Header = T("Road design rules"), Content = _designRules, HorizontalAlignment = HorizontalAlignment.Stretch });
            _designStart.Classes.Add("accent");
            _designStart.Click += (_, _) =>
            {
                _designPickingStart = true;
                SetPathTool(PathTool.NeutralLine);
                ForgetPointA();
                _designStatus.Text = T("Click the map or a finished line.");
                UpdateDesignControls();
                ShowDesignStatus();
            };
            body.Children.Add(_designStart);
            body.Children.Add(_designProgress);
            var callout = new Border { Child = _designStatus, Padding = new Thickness(10) };
            callout.Classes.Add("callout");
            body.Children.Add(callout);

            DesignButton(_designUndo, AppTheme.Icons.Undo, "Undo");
            DesignButton(_designRedo, AppTheme.Icons.Redo, "Redo");
            DesignButton(_designPause, AppTheme.Icons.Pause, "Pause");
            DesignButton(_designOtherEnd, AppTheme.Icons.OtherEnd, "Continue at the other end");
            DesignButton(_designContinuous, AppTheme.Icons.Follow, "Follow the pointer");
            DesignButton(_designSmallerStep, AppTheme.Icons.HalfStep, "Halve the step");
            DesignButton(_designSection, AppTheme.Icons.Profile, "Longitudinal section…");
            DesignButton(_designDiscard, AppTheme.Icons.Close, "Discard trial");
            _designFooter.Children.AddRange(new Control[] { _designUndo, _designRedo, _designPause, _designOtherEnd, _designContinuous, _designSmallerStep, _designSection });
            body.Children.Add(_designFooter);
            body.Children.Add(_designStats);
            body.Children.Add(_designPreviewText);
            foreach (var text in new[] { _designStats, _designPreviewText })
            {
                text.IsVisible = false; // an empty line would still take up the panel's spacing
                text.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) text.IsVisible = !string.IsNullOrEmpty(text.Text); };
            }
            _designAcceptWarning.Content = T("Accept anyway");
            _designAcceptWarning.Click += async (_, _) => await AcceptDesignWarningAsync();
            body.Children.Add(_designAcceptWarning);
            body.Children.Add(_designChart);
            _designFinish.Content = T("Finish");
            _designFinish.Classes.Add("accent");
            ToolTip.SetTip(_designFinish, T("Finish → new vector layer"));
            _designActions.Children.AddRange(new Control[] { _designFinish, _designCsv, _designDiscard });
            body.Children.Add(_designActions);
            body.Children.Add(BuildDesignExtras());

            _designSmallerStep.Click += (_, _) => _designStep.Value = Math.Max(0.1m, (_designStep.Value ?? 20) / 2);
            _designChart.HoverChanged += (_, e) => _view.SetProfileHover(e.Sample);
            _designCsv.Click += async (_, _) => { if (_designSeries.Length > 0) await ProfileWindow.ExportCsvAsync(this, _designSeries, "m"); };
            _designSection.Click += (_, _) => ShowLongitudinalSection(T("Neutral line"), _designSeries);
            _designPause.Click += async (_, _) =>
            {
                if (_designPaused) await ResumeDesignAsync();
                else { PauseDesign(); SetPathTool(PathTool.None); }
            };
            _designOtherEnd.Click += async (_, _) => await SwitchDesignEndAsync();
            _view.NeutralHandlePressed += async (_, e) =>
            {
                if (_designSession == null || _designPickingTarget) await DispatchNeutralPointAsync(e.WorldX, e.WorldY);
                else if (e.WorldX == _designSession.End.X && e.WorldY == _designSession.End.Y) await ResumeDesignAsync();
                else await SwitchDesignEndAsync();
            };
            _designUndo.Click += async (_, _) => await ChangeDesignHistoryAsync(false);
            _designRedo.Click += async (_, _) => await ChangeDesignHistoryAsync(true);
            _designFinish.Click += async (_, _) =>
            {
                if (_designSession == null || _designBusy) return;
                PauseDesign();
                string summary = DesignSummary(_designSession) + "\n" + _designTargetText.Text;
                if (await ConfirmAsync(T("Finish the line"), summary, T("Finish")))
                {
                    var layer = FinishDesign();
                    if (layer == null) return;
                    var kind = _accessPicking;
                    bool network = kind != AccessPick.None; // one line of many: its section stays in the layer menu
                    if (kind == AccessPick.MainTrail) layer.Recipe!.Parameters["main-trail"] = "true";
                    else if (_designRules.Rules is { MinimumRadius: > 0 } limits)
                    {
                        if (await CreateRoadCurveAsync(RoadCurveRecipe(layer.Recipe!, limits), !network)) _view.SetVectorLayerVisible(layer, false); // the axis replaces it
                    }
                    else if (!network) ShowLongitudinalSection(layer);
                    if (network)
                    {
                        var road = _view.VectorLayers.LastOrDefault(l => l.Recipe?.Operation == "road-curve" && l.Recipe.Get("design", "") == layer.Recipe!.Get("design", "")) ?? layer;
                        road.Name = Enumerable.Range(1, int.MaxValue).Select(n => kind == AccessPick.MainTrail ? L.F("Main trail {0}", n) : L.F("Road {0}", n)).First(name => _view.VectorLayers.All(l => l.Name != name));
                        ShowAccessPanel();
                        RefreshAccess();
                        QueueRebuildLayersPanel();
                    }
                }
            };
            _designDiscard.Click += async (_, _) =>
            {
                if (_designSession != null && _designSession.Segments.Count > 0 &&
                    !await ConfirmAsync(T("Neutral line"), T("Discard the current working line?"), T("Discard trial"))) return;
                _accessPicking = AccessPick.None;
                ClearDesign();
                SetPathTool(PathTool.None);
            };
            ToolTip.SetTip(callout, T("Click: accept · ←/→: direction · Ctrl+Z/Y: undo/redo · Esc: pause"));
            _neutralWorkspace.ItemsSource = new[] { new TabItem { IsVisible = false, Content = new ScrollViewer { Content = body } } };
            _neutralWorkspace.SelectedIndex = 0;
            _neutralWorkspace.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, _neutralWorkspace)) return;
                if (!InteractiveNeutral) { PauseDesign(); _designPickingStart = false; }
                SetPathTool(PathTool.None);
                UpdateDesignControls();
            };
            _designStep.ValueChanged += async (_, _) =>
            {
                if (_designSession == null || _designBusy || _designStep.Value == null) return;
                StopContinuousDesign();
                lock (_designSession) _designSession.SetStep((double)_designStep.Value.Value);
                _designPendingWarning = null;
                await RefreshDesignCandidatesAsync();
            };
            _view.NeutralDesignPointerMoved += (_, e) => { _designPointer = (e.WorldX, e.WorldY); SelectDesignDirection(e.WorldX, e.WorldY); };
            _view.NeutralDesignKey += async (_, e) =>
            {
                if (!InteractiveNeutral) return;
                bool command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
                if (command && e.Key is Key.Z or Key.Y)
                { e.Handled = true; await ChangeDesignHistoryAsync(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift)); }
                else if (e.Key == Key.Escape) { e.Handled = true; PauseDesign(); SetPathTool(PathTool.None); }
                else if (e.Key is Key.Left or Key.Right && !_designBusy && _designCandidates.Length > 0)
                {
                    e.Handled = true;
                    _designSelected = (_designSelected + (e.Key == Key.Right ? 1 : -1) + _designCandidates.Length) % _designCandidates.Length;
                    _designPendingWarning = null;
                    _designAhead = 1;
                    ShowDesignPreview();
                }
                else if (e.Key == Key.Enter) { e.Handled = true; await AcceptSelectedDesignAsync(); }
                else if (e.Key == Key.Back) { e.Handled = true; await ChangeDesignHistoryAsync(false); }
            };
            _view.LayersChanged += (_, _) =>
            {
                if (_designSession != null && !DesignSourceValid())
                { PauseDesign(); _designStatus.Text = T("Select the original terrain layer to go on."); }
                UpdateDesignControls();
            };
            _designStatus.Text = DesignIntro();
            UpdateDesignControls();
            return new TabItem { Header = T("Neutral line"), Content = _neutralWorkspace };
        }

        private static void DesignButton(Button button, Geometry icon, string tip)
        {
            button.Classes.Add("icon");
            button.Classes.Add("tool");
            SetDesignButton(button, icon, tip);
        }

        private static void SetDesignButton(Button button, Geometry icon, string tip)
        {
            button.Content = AppTheme.Icon(icon);
            ToolTip.SetTip(button, T(tip));
            Avalonia.Automation.AutomationProperties.SetName(button, T(tip));
        }

        private static string DesignSummary(NeutralDesignSession session) => L.F("{0} segments · {1:0.##} m · {2} warnings", session.Segments.Count, session.End.Distance,
            session.Segments.Count(s => s.Warnings != NeutralDesignWarning.None));

        private bool DesignSourceValid() => _designSource != null && _view.Layers.Contains(_designSource) &&
            ReferenceEquals(_view.ActiveLayer, _designSource) && ReferenceEquals(_designSource.Document, _designDocument) &&
            _designSource.ActiveBand == _designBand;

        private void OnDesignToolChanging(PathTool tool)
        {
            if (!InteractiveNeutral || tool != PathTool.NeutralLine)
            {
                if (!_designPaused && (_designSession != null || _designPickingStart || _designBusy)) PauseDesign();
                _view.NeutralDesignActive = false; _designPickingStart = false;
                UpdateDesignControls();
            }
            else
            {
                if (_designSession != null && !DesignSourceValid()) { PauseDesign(); return; }
                bool resume = _designPaused && _designSession != null;
                if (_designSession == null) { _designPickingStart = true; _designStatus.Text = T("Click the map or a finished line."); }
                _designPaused = false;
                _view.NeutralDesignActive = true;
                _view.NeutralGuideActive = false;
                UpdateDesignControls();
                if (resume)
                    Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        if (InteractiveNeutral && !_designPaused && !_designBusy && _view.PathToolMode == PathTool.NeutralLine)
                            await RefreshDesignCandidatesAsync();
                    });
            }
        }

        private async Task DispatchNeutralPointAsync(double x, double y)
        {
            if (!InteractiveNeutral) { await HandleNeutralPointAsync(x, y); return; }
            if (_designBusy || _designPaused) return;
            if (_designPickingTarget) { SetDesignTarget(x, y); return; }
            if (_designSession == null && _designPickingStart)
            {
                if (!ConnectingTwoPoints) { await StartDesignAsync(x, y); return; }
                if (_designPointA is not { } a)
                {
                    _designPointA = (x, y);
                    _view.SetPath(new[] { (x, y) });
                    _view.NeutralRouteMarkers = _view.NeutralGuideActive = true;
                    _designStatus.Text = T("Click endpoint B.");
                    return;
                }
                _view.NeutralGuideActive = false;
                _view.SetPath(new[] { a, (x, y) });
                await StartDesignAsync(a.X, a.Y, (x, y));
                return;
            }
            if (_designSession == null || !DesignSourceValid()) return;
            if (_designSearch?.SampledLevelCircle == true)
            {
                var session = _designSession;
                double heading = Math.Atan2(y - session.End.Y, x - session.End.X);
                var candidate = NeutralCandidateSolver.AtHeading(session.Surface, session.End.X, session.End.Y, session.Step, session.NextElevation, heading);
                if (!candidate.HasValue) return;
                // A sampled level circle is not assumed valid between discovery directions.
                var assessment = session.Assess(candidate.Value);
                _designCandidates = new[] { candidate.Value };
                _designAssessments = new[] { assessment };
                _designSelected = 0;
            }
            else SelectDesignDirection(x, y);
            await AcceptSelectedDesignAsync();
        }

        private string DesignIntro() => ConnectingTwoPoints ? T("Pick points A and B.") : T("Pick a start point.");

        /// <summary>Scrolls the message into view: in a small window the settings push it below the edge.</summary>
        private void ShowDesignStatus() =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _designStatus.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);

        private void ForgetPointA()
        {
            if (_designPointA == null) return;
            _designPointA = null;
            _view.NeutralRouteMarkers = _view.NeutralGuideActive = false;
            _view.ClearPath();
        }

        /// <summary>Starts a trial at a point, or with <paramref name="goal"/> searches the whole line to it.</summary>
        private async Task StartDesignAsync(double x, double y, (double X, double Y)? goal = null)
        {
            if (_designSession != null || _designBusy) return;
            long generation = ++_designGeneration;
            _designBusy = true;
            UpdateDesignControls();
            try
            {
                var loaded = await NeutralSourceAsync();
                if (loaded == null || generation != _designGeneration || !InteractiveNeutral) return;
                var source = loaded.Value.Source;
                var document = source.Document;
                int band = source.ActiveBand;
                string signature = await Task.Run(() => DesignSourceSignature(loaded.Value.Raster, source));
                if (generation != _designGeneration || !ReferenceEquals(_view.ActiveLayer, source) || !ReferenceEquals(source.Document, document) || source.ActiveBand != band) return;
                var surface = new WorldSurfaceSampler(SurfaceSampler.BSpline(loaded.Value.Raster), source.Document.GeoReference);
                double grade = (double)(_designGrade.Value ?? 5), step = (double)(_designStep.Value ?? 20), deviation = (double)(_designDeviation.Value ?? 1);
                NeutralDesignSession session;
                RoadCurve? road = null;
                if (goal is { } b)
                {
                    _designStatus.Text = T("Searching…");
                    ShowDesignStatus();
                    _designCts?.Cancel();
                    _designCts?.Dispose();
                    var token = (_designCts = new CancellationTokenSource()).Token;
                    double maximumLength = (double)(_designMaxLength.Value ?? 10000);
                    // A main trail has a grade of its own and no road curves.
                    var limits = _accessPicking == AccessPick.MainTrail ? new RoadRules { MinimumRadius = 0, MaximumGradePercent = (double)(_accessMainGrade.Value ?? 20) } : _designRules.Rules;
                    grade = limits.MaximumGradePercent;
                    var connection = grade == 0 ? null : await Task.Run(() => NeutralConnector.Connect(surface, x, y, b.X, b.Y, grade, step, maximumLength, token, deviation, limits.MinimumRadius > 0 ? limits : null), token);
                    if (generation != _designGeneration || !ReferenceEquals(_view.ActiveLayer, source) || !ReferenceEquals(source.Document, document) || source.ActiveBand != band) return;
                    if (connection?.Session == null)
                    {
                        ForgetPointA(); // the next click picks a new A
                        _designStatus.Text = connection == null ? T("The largest grade cannot be 0.") : ConnectionFailure(connection, grade, maximumLength);
                        ShowDesignStatus();
                        return;
                    }
                    session = connection.Session;
                    road = connection.Road;
                }
                else session = new NeutralDesignSession(surface, x, y, grade, step, deviation);
                _designSession = session;
                _designSource = source; _designDocument = source.Document; _designBand = source.ActiveBand;
                RegisterDesignDraft(signature);
                if (_designTarget != null) _designTarget.Elevation = surface.Sample(_designTarget.X, _designTarget.Y).Value;
                _designPickingStart = false; _designPaused = false;
                _view.NeutralDesignActive = true;
                ForgetPointA();
                _view.ClearPath();
                _designBusy = false;
                if (goal == null) { await RefreshDesignCandidatesAsync(); return; }
                SetPathTool(PathTool.None); // pauses the trial: the line is complete, but can still be edited
                CaptureActiveDesign(); RebuildDesignVariants();
                _designStatus.Text = L.F("Found: {0:0.###}%, {1:N0} m.", session.GradePercent, session.End.Distance);
                if (road != null) _designStatus.Text += "\n" + L.F("Road axis: {0:N0} m, {1}.", road.Length, RoadGrades(road)) + " " + RoadCurveSummary(road);
                if (_neutralUnitNote != null) _designStatus.Text += "\n" + _neutralUnitNote;
                ShowDesignStatus();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (generation == _designGeneration) _designStatus.Text = T("Cannot start the trial: ") + ex.Message; }
            finally { if (generation == _designGeneration) { _designBusy = false; UpdateDesignControls(); } }
        }

        private static string ConnectionFailure(NeutralConnection connection, double grade, double maximumLength) => connection.Status switch
        {
            NeutralConnectionStatus.CoincidentEndpoints => T("A and B are too close."),
            NeutralConnectionStatus.EndpointNoData => T("No terrain at an endpoint."),
            NeutralConnectionStatus.LengthLimit => L.F("Longer than {0:N0} m. The direct grade is {1:0.##}%.", maximumLength, Math.Abs(connection.DirectGradePercent)),
            _ => L.F("No line found up to {0:0.##}% and {1:N0} m. Try other limits.", grade, maximumLength),
        };

        private async Task RefreshDesignCandidatesAsync()
        {
            var session = _designSession;
            if (session == null || _designPaused || !DesignSourceValid()) { UpdateDesignControls(); return; }
            _designCts?.Cancel();
            _designCts?.Dispose();
            var cts = _designCts = new CancellationTokenSource();
            var token = cts.Token;
            long generation = ++_designGeneration;
            _designBusy = true;
            _designPendingWarning = null;
            _designSearch = null;
            _designCandidates = Array.Empty<NeutralCandidate>(); _designAssessments = Array.Empty<NeutralSegmentAssessment>();
            _designGuides = Array.Empty<IReadOnlyList<NeutralCandidate>>(); _designAhead = 1;
            _designSelected = -1;
            _designStatus.Text = T("Searching…");
            UpdateDesignControls();
            ShowDesignOverlay();
            try
            {
                var computed = await Task.Run(() =>
                {
                    lock (session)
                    {
                        token.ThrowIfCancellationRequested();
                        var search = session.FindCandidates(token);
                        var checks = search.Candidates.Select(c => session.Assess(c, token)).ToArray();
                        var guides = search.Candidates.Select(c => session.Guide(c, session.Step * 200, token)).ToArray();
                        return (Search: search, Checks: checks, Guides: guides);
                    }
                }, token);
                if (generation != _designGeneration || token.IsCancellationRequested || !ReferenceEquals(session, _designSession) || !DesignSourceValid()) return;
                _designSearch = computed.Search;
                _designCandidates = computed.Search.Candidates.ToArray();
                _designAssessments = computed.Checks;
                _designGuides = computed.Guides;
                _designSelected = _designCandidates.Length > 0 ? 0 : -1;
                _designStatus.Text = computed.Search.SampledLevelCircle
                    ? T("Level ground. Click any direction.")
                    : _designCandidates.Length == 0
                        ? T("No way on. Change the step or undo.")
                        : L.F("{0} directions. Click a dashed line.", _designCandidates.Length);
                if (_neutralUnitNote != null) _designStatus.Text += "\n" + _neutralUnitNote;
                ShowDesignPreview();
                CaptureActiveDesign(); RebuildDesignVariants(); ShowDesignTarget();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (generation == _designGeneration) _designStatus.Text = ex.Message; }
            finally { if (generation == _designGeneration) { _designBusy = false; UpdateDesignControls(); } }
        }

        private void SelectDesignDirection(double x, double y)
        {
            if (_designBusy || _designPaused || _designSession == null || _designCandidates.Length == 0 || _designSearch?.SampledLevelCircle == true) return;
            var end = _designSession.End;
            if (Math.Abs(x - end.X) + Math.Abs(y - end.Y) < _designSession.Step * 0.05) return;
            // Pointing at a line ahead selects everything up to there; elsewhere the direction selects one step.
            var (guide, ahead) = _continuousTick ? (-1, 1) : NearestGuidePoint(x, y);
            if (guide >= 0)
            {
                if (_designSelected == guide && _designAhead == ahead) return;
                _designSelected = guide; _designAhead = ahead;
                _designPendingWarning = null;
                ShowDesignPreview();
                return;
            }
            bool wasAhead = _designAhead > 1;
            _designAhead = 1;
            double heading = Math.Atan2(y - end.Y, x - end.X);
            int best = 0;
            for (int i = 1; i < _designCandidates.Length; i++)
                if (NeutralCandidateSolver.AngleDistance(heading, _designCandidates[i].Heading) < NeutralCandidateSolver.AngleDistance(heading, _designCandidates[best].Heading)) best = i;
            if (_designSelected >= 0 && best != _designSelected &&
                NeutralCandidateSolver.AngleDistance(heading, _designCandidates[_designSelected].Heading) <
                NeutralCandidateSolver.AngleDistance(heading, _designCandidates[best].Heading) + 3 * Math.PI / 180) best = _designSelected;
            if (_designSelected == best && !wasAhead) return;
            _designSelected = best;
            _designPendingWarning = null;
            ShowDesignPreview();
        }

        /// <summary>The guide point nearest to a position (guide index, segments up to it), or -1 when no guide passes near.</summary>
        private (int Guide, int Ahead) NearestGuidePoint(double x, double y)
        {
            var end = _designSession!.End;
            double nearest = Math.Max(1.5 * _designSession.Step, 0.2 * Math.Sqrt((x - end.X) * (x - end.X) + (y - end.Y) * (y - end.Y)));
            var result = (Guide: -1, Ahead: 1);
            for (int g = 0; g < _designGuides.Length; g++)
                for (int i = 1; i < _designGuides[g].Count; i++) // the first step stays a choice of direction
                {
                    var p = _designGuides[g][i];
                    double distance = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
                    if (distance < nearest) { nearest = distance; result = (g, i + 1); }
                }
            if (result.Guide < 0) return result;
            // The first step may still be the closest one.
            foreach (var c in _designCandidates)
                if (Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)) <= nearest) return (-1, 1);
            return result;
        }

        private async Task AcceptSelectedDesignAsync()
        {
            if (_designBusy || _designPaused || !DesignSourceValid() || _designSession == null || _designSelected < 0 || _designSelected >= _designAssessments.Length) return;
            var assessment = _designAssessments[_designSelected];
            if (!assessment.IsValid) { ShowDesignPreview(); return; }
            if (assessment.Warnings != NeutralDesignWarning.None)
            {
                StopContinuousDesign();
                _designPendingWarning = assessment;
                ShowDesignPreview();
                UpdateDesignControls();
                return;
            }
            bool accepted;
            int before = _designSession.Segments.Count;
            lock (_designSession)
            {
                accepted = _designSession.Accept(assessment);
                var guide = _designSelected < _designGuides.Length ? _designGuides[_designSelected] : Array.Empty<NeutralCandidate>();
                for (int i = 1; accepted && i < Math.Min(_designAhead, guide.Count) && !DesignTargetReached(); i++)
                    if (!_designSession.Accept(_designSession.Assess(guide[i]))) break;
            }
            if (accepted) RememberDesignClick(before);
            if (accepted) await RefreshDesignCandidatesAsync();
        }

        private void RememberDesignClick(int before)
        {
            _designClicks.RemoveWhere(c => c > before);
            _designClicks.Add(before);
            _designClicks.Add(_designSession!.Segments.Count);
        }

        private async Task AcceptDesignWarningAsync()
        {
            if (_designBusy || _designPaused || !DesignSourceValid() || _designSession == null || _designPendingWarning == null) return;
            bool accepted;
            int before = _designSession.Segments.Count;
            lock (_designSession) accepted = _designSession.Accept(_designPendingWarning, acceptWarnings: true);
            if (accepted) RememberDesignClick(before);
            _designPendingWarning = null;
            if (accepted) await RefreshDesignCandidatesAsync();
        }

        private async Task ChangeDesignHistoryAsync(bool redo)
        {
            StopContinuousDesign();
            if (_designBusy || _designSession == null || !DesignSourceValid()) return;
            if (!redo && ReturnToDesignEnd()) { await ShowSwitchedDesignAsync(); return; }
            lock (_designSession)
            {
                int count = _designSession.Segments.Count;
                var stops = _designClicks.Where(c => redo ? c > count : c < count).ToArray();
                int stop = stops.Length == 0 ? count + (redo ? 1 : -1) : redo ? stops[0] : stops[^1];
                while (_designSession.Segments.Count != stop && (redo ? _designSession.Redo() : _designSession.Undo())) { }
            }
            _designPendingWarning = null;
            ShowDesignPreview();
            await RefreshDesignCandidatesAsync();
        }

        private async Task ResumeDesignAsync()
        {
            if (!_designPaused || !DesignSourceValid()) return;
            SetPathTool(PathTool.NeutralLine);
            await RefreshDesignCandidatesAsync();
        }

        /// <summary>Lets the line grow at its other end; undo comes back to this one.</summary>
        private async Task SwitchDesignEndAsync()
        {
            if (_designBusy || _designSession is not { Segments.Count: > 0 } session || !DesignSourceValid()) return;
            StopContinuousDesign();
            if (!ReturnToDesignEnd())
            {
                _designEndSwitches.Push((session, _designClicks.ToArray()));
                _designClicks.Clear();
                lock (session) _designSession = session.Reversed();
                _activeDesignDraft!.Reversed ^= true;
            }
            await ShowSwitchedDesignAsync();
        }

        /// <summary>Takes back the last change of ends, when nothing has been added since.</summary>
        private bool ReturnToDesignEnd()
        {
            if (_designEndSwitches.Count == 0 || _designEndSwitches.Peek().Session.Segments.Count != _designSession!.Segments.Count) return false;
            double step = _designSession.Step;
            (_designSession, var clicks) = _designEndSwitches.Pop();
            lock (_designSession) _designSession.SetStep(step);
            _designClicks.Clear();
            _designClicks.UnionWith(clicks);
            _activeDesignDraft!.Reversed ^= true;
            return true;
        }

        private async Task ShowSwitchedDesignAsync()
        {
            _designSelected = -1; _designPendingWarning = null;
            _designCandidates = Array.Empty<NeutralCandidate>(); _designAssessments = Array.Empty<NeutralSegmentAssessment>();
            CaptureActiveDesign();
            ShowDesignPreview();
            if (_designPaused) await ResumeDesignAsync();
            else await RefreshDesignCandidatesAsync();
        }

        private void PauseDesign()
        {
            StopContinuousDesign(); _designPickingTarget = false;
            _designCts?.Cancel(); _designGeneration++;
            if (_designSession == null) _accessPicking = AccessPick.None;
            _designBusy = false; _designPaused = true;
            _view.NeutralDesignActive = false;
            _designPickingStart = false;
            ForgetPointA();
            _designPendingWarning = null;
            _designStatus.Text = _designSession != null ? T("Paused. Click a line end to go on.") : DesignIntro();
            UpdateDesignControls();
            if (_designSession != null) ShowDesignPreview();
            else ShowDesignOverlay();
        }

        private void ClearDesign(bool keepDraft = false)
        {
            PauseDesign();
            if (!keepDraft && _activeDesignDraft != null) { _designDrafts.Remove(_activeDesignDraft); _designDraftSources.Remove(_activeDesignDraft); }
            _activeDesignDraft = null; _designTarget = null; ShowDesignTarget();
            _designSession = null; _designSource = null; _designDocument = null;
            _designSearch = null; _designCandidates = Array.Empty<NeutralCandidate>(); _designAssessments = Array.Empty<NeutralSegmentAssessment>();
            _designGuides = Array.Empty<IReadOnlyList<NeutralCandidate>>(); _designAhead = 1; _designClicks.Clear(); _designEndSwitches.Clear();
            _designSelected = -1; _designPaused = false;
            _designSeries = Array.Empty<ProfileSeries>();
            _designChart.SetSeries(_designSeries, "m", "m");
            _designStats.Text = ""; _designPreviewText.Text = "";
            _designStatus.Text = DesignIntro();
            _view.SetProfileHover(null);
            ShowDesignOverlay(); UpdateDesignControls();
            RebuildDesignVariants();
        }

        private VectorLayer? FinishDesign()
        {
            if (_designBusy || _designSession == null || _designSession.Segments.Count == 0 || !DesignSourceValid()) return null;
            // The finished line runs from its start, whichever end was drawn last.
            if (_activeDesignDraft is { Reversed: true } draft) { _designSession = _designSession.Reversed(); draft.Reversed = false; }
            NeutralDesignRecord record;
            lock (_designSession) record = NeutralDesignRecord.Capture(_designSession);
            var source = _designSource!;
            var recipe = new LayerRecipe("neutral-design", source, new Dictionary<string, string>
            { ["design"] = record.ToJson(), ["band"] = LayerRecipe.Num(_designBand) });
            var result = NeutralDesignRecipeResult(source, recipe);
            CaptureActiveDesign();
            var stored = _activeDesignDraft;
            ClearDesign();
            SetPathTool(PathTool.None);
            var layer = (VectorLayer)AddRecipeResult(recipe, result);
            layer.LineWidth = 2.5;
            layer.DesignData = stored;
            _designStatus.Text = T("The layer is ready. Save the project to keep it.");
            return layer;
        }

        private static RecipeResult NeutralDesignRecipeResult(RasterLayer source, LayerRecipe recipe)
        {
            var record = NeutralDesignRecord.FromJson(recipe.Parameters["design"]);
            var doc = VectorDocumentLike(source);
            var line = new VectorPolyline { Attribute = L.F("Interactive neutral line · {0:0.###}%", record.GradePercent) };
            foreach (var p in record.Vertices) line.Points.Add((p[0], p[1]));
            doc.Objects.Add(line);
            return new RecipeResult(null, doc, null, null, L.F("{0} · designed neutral line", source.Name),
                L.F("{0} segments · {1:0.##} m · {2} warnings", record.Warnings.Length, record.Vertices[^1][3], record.Warnings.Count(w => w != NeutralDesignWarning.None)), SeriesColors[0]);
        }

        private void ShowDesignOverlay()
        {
            _view.SetNeutralDesignGuides(_designPaused ? Array.Empty<IReadOnlyList<NeutralCandidate>>() : _designGuides, _designAhead);
            _view.SetNeutralDesignOverlay(_activeDesignDraft?.Visible == false ? Array.Empty<NeutralDesignVertex>() : _designSession?.Vertices.ToArray() ?? Array.Empty<NeutralDesignVertex>(),
            _designCandidates, _designSelected, _designSession?.Step ?? 0);
        }

        private void ShowDesignPreview()
        {
            var session = _designSession;
            if (session == null) return;
            var preview = !_designPaused && _designSelected >= 0 && _designSelected < _designAssessments.Length ? _designAssessments[_designSelected] : null;
            _designStats.Text = DesignSummary(session);
            if (_designTarget != null) _designStats.Text += "\n" + L.F("Distance to target: {0:0.##} m", _designTarget.Distance(session.End.X, session.End.Y));
            _designPreviewText.Text = preview == null ? "" : !preview.IsValid
                ? T("Terrain data is missing here.")
                : L.F("Next: {0:0.##} m · turn {1:0.#}° · deviation {2:0.##} m", session.Step, preview.TurnDegrees, preview.MaximumDeviation);
            if (preview is { IsValid: true } && _designAhead > 1)
                _designPreviewText.Text = L.F("Next: {0:N0} m", _designAhead * session.Step);
            if (preview?.Warnings != NeutralDesignWarning.None && preview != null)
                _designPreviewText.Text += "\n" + DesignWarningText(preview.Warnings);
            if (Math.Abs(session.GradePercent) < 0.5 || Math.Abs(session.GradePercent) > 8)
                _designPreviewText.Text += "\n" + T("The grade is outside 0.5–8%.");
            if (session.Step > 20.01) _designPreviewText.Text += "\n" + T("Long step: 20 m or less is better.");
            var samples = session.Profile().ToList();
            if (preview != null) samples.AddRange(preview.Profile.Skip(1));
            _designSeries = SectionSeries(samples, session.Vertices[0].Elevation, session.GradePercent);
            _designChart.SetSeries(_designSeries, "m", "m");
            ShowDesignOverlay(); UpdateDesignControls();
        }

        /// <summary>The two curves of a longitudinal section: the terrain and the uniform grade line.</summary>
        private static ProfileSeries[] SectionSeries(IReadOnlyList<ProfileSample> samples, double z0, double grade) =>
            SectionSeries(samples, samples.Select(p => new ProfileSample(p.Distance, p.X, p.Y, (float)(z0 + p.Distance * grade / 100))).ToArray(), L.F("Grade line · {0:0.###}%", grade));

        private static ProfileSeries[] SectionSeries(IReadOnlyList<ProfileSample> samples, IReadOnlyList<ProfileSample> gradeLine, string gradeName) => new[]
            {
                new ProfileSeries(T("Terrain profile"), samples, SeriesColors[0]),
                new ProfileSeries(gradeName, gradeLine, Colors.OrangeRed, dashed: true)
            };

        /// <summary>Opens the section in its own window, with its length, end levels, grade and largest cut and fill.</summary>
        private void ShowLongitudinalSection(string name, ProfileSeries[] series, string? remark = null)
        {
            if (series.Length < 2 || series[0].Samples.Count < 2) return;
            var line = series[1].Samples;
            var differences = series[0].Samples.Zip(line, (terrain, design) => (terrain.Value - design.Value) ?? 0).ToArray();
            double length = line[^1].Distance, first = line[0].Value ?? 0, last = line[^1].Value ?? 0;
            string note = L.F("Length {0:N1} m · elevation {1:0.00} → {2:0.00} m · average grade {3:0.###}% · terrain above the grade line at most {4:0.00} m, below it {5:0.00} m",
                length, first, last, (last - first) / length * 100, Math.Max(0, differences.Max()), Math.Max(0, -differences.Min()));
            if (remark != null) note += "\n" + remark;
            new ProfileWindow(series, "m", "m", _view.SetProfileHover, T("Longitudinal section") + " — " + name, note).Show(this);
        }

        /// <summary>The section stored with a finished neutral-line layer; works without its terrain too.</summary>
        private void ShowLongitudinalSection(VectorLayer layer)
        {
            var draft = layer.DesignData!;
            var samples = draft.Profiles.Take(draft.AcceptedSegments).SelectMany((p, i) => i == 0 ? p : p.Skip(1))
                .Select(p => new ProfileSample(p[0]!.Value, p[1]!.Value, p[2]!.Value, (float?)p[3])).ToArray();
            ShowLongitudinalSection(layer.Name, SectionSeries(samples, draft.Record.Vertices[0][2], draft.Record.GradePercent));
        }

        private static string DesignWarningText(NeutralDesignWarning warnings)
        {
            var messages = new List<string>();
            if (warnings.HasFlag(NeutralDesignWarning.TerrainDeviation)) messages.Add(T("The terrain is far from the line."));
            if (warnings.HasFlag(NeutralDesignWarning.SharpTurn)) messages.Add(T("Sharp turn."));
            if (warnings.HasFlag(NeutralDesignWarning.ReverseTurn)) messages.Add(T("Turns back."));
            if (warnings.HasFlag(NeutralDesignWarning.Zigzag)) messages.Add(T("Zigzag."));
            if (warnings.HasFlag(NeutralDesignWarning.SelfIntersection)) messages.Add(T("Crosses the line."));
            if (warnings.HasFlag(NeutralDesignWarning.GradeDeviation)) messages.Add(T("The grade differs by more than 0.25%."));
            return string.Join("\n", messages);
        }

        private void UpdateDesignControls()
        {
            bool exists = _designSession != null, valid = !exists || DesignSourceValid();
            _designSetup.IsVisible = !exists;
            _designSetup.IsEnabled = !_designBusy;
            _designStart.Content = ConnectingTwoPoints ? T("Pick A and B") : T("Pick start");
            _designFooter.IsVisible = exists;
            _designChart.IsVisible = exists;
            _designCsv.IsVisible = _designFinish.IsVisible = exists;
            _designSection.IsEnabled = exists && _designSession!.Segments.Count > 0;
            _designContinuous.IsEnabled = exists && valid && !_designPaused;
            _designGrade.IsEnabled = !exists && !_designBusy;
            _designStep.IsEnabled = !_designBusy && valid;
            _designStart.IsVisible = !exists;
            _designStart.IsEnabled = !_designBusy;
            SetDesignButton(_designPause, _designPaused ? AppTheme.Icons.Play : AppTheme.Icons.Pause, _designPaused ? "Resume" : "Pause");
            _designPause.IsEnabled = valid;
            _designUndo.IsEnabled = exists && !_designBusy && valid && _designSession!.Segments.Count > 0;
            _designRedo.IsEnabled = exists && !_designBusy && valid && _designSession!.CanRedo;
            _designFinish.IsEnabled = _designOtherEnd.IsEnabled = _designUndo.IsEnabled;
            _designActions.IsVisible = exists || _designPickingStart;
            _designProgress.IsVisible = _designBusy;
            _designAcceptWarning.IsVisible = _designPendingWarning != null && !_designPaused && !_designBusy;
            _designSmallerStep.IsEnabled = !_designBusy && valid;
            _designSourceText.Text = L.F("Terrain: {0} · band {1}", _designSource?.Name ?? _view.ActiveLayer?.Name ?? "—", (exists ? _designBand : _view.ActiveLayer?.ActiveBand ?? 0) + 1);
            ShowNeutralHandles();
        }

        private IEnumerable<VectorPolyline> FinishedLines() =>
            _view.VectorLayers.Where(l => l.IsVisible && (l.DesignData != null || l.Recipe?.Operation is "neutral-design" or "road-curve"))
                .SelectMany(l => l.Document.Objects.OfType<VectorPolyline>()).Where(p => p.Points.Count >= 2);

        /// <summary>While an end is being picked, a click near a finished line lands exactly on it, so that roads can branch anywhere.</summary>
        private (double X, double Y) SnapToFinishedLine(double x, double y)
        {
            if (_designSession != null || !_designPickingStart || _view.GetViewState() is not { } view) return (x, y);
            var best = (X: x, Y: y);
            double nearest = 12 * view.WorldPerPixel; // the same reach as the handles at the line ends
            foreach (var line in FinishedLines())
                for (int i = 1; i < line.Points.Count; i++)
                {
                    var (a, b) = (line.Points[i - 1], line.Points[i]);
                    double dx = b.X - a.X, dy = b.Y - a.Y, square = dx * dx + dy * dy;
                    double t = square == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / square, 0, 1);
                    double px = a.X + t * dx, py = a.Y + t * dy, distance = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                    if (distance < nearest) { nearest = distance; best = (px, py); }
                }
            return best;
        }

        /// <summary>Grab points: both ends of the working line, or the ends of finished lines while a start is being picked.</summary>
        private void ShowNeutralHandles() => _view.SetNeutralHandles(
            _designSession is { Segments.Count: > 0 } session
                ? _activeDesignDraft?.Visible == false ? Array.Empty<(double, double)>() : new[] { (session.Vertices[0].X, session.Vertices[0].Y), (session.End.X, session.End.Y) }
            : _designSession == null && _designPickingStart
                ? FinishedLines().SelectMany(p => new[] { p.Points[0], p.Points[^1] }).Distinct().ToArray()
            : Array.Empty<(double, double)>());
    }
}
