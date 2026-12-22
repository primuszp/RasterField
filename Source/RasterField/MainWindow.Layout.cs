using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RasterField.ErMapper;
using RasterField.Rasters;
using RasterField.Rendering;
using RasterField.Vectors;
using static RasterField.L;

namespace RasterField
{
    /// <summary>
    /// The three-column mini-GIS layout (docs/UI-UX-TERV.md §3): layers + analysis on the left,
    /// the map in the middle, the active layer's properties on the right; plus the layer cards,
    /// the path tools' analysis views, the interactive histogram and the command palette.
    /// </summary>
    public sealed partial class MainWindow
    {
        private Border? _leftPanelBorder;
        private ColumnDefinition? _leftColumn, _rightColumn;
        private GridSplitter? _leftSplitter, _rightSplitter;
        private readonly TabControl _analysisTabs = new TabControl { Padding = new Thickness(0) };
        private readonly SelectableTextBlock _identifyText = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = AppTheme.FontCaption + 0.5, LineHeight = 17 };
        private readonly ProfileChartControl _profileChart = new ProfileChartControl { MinHeight = 180 };
        private readonly Button _pathFinishBtn = new Button();
        private readonly CheckBox _profileBezierBox = new CheckBox { IsChecked = true };
        private readonly CheckBox _profileAllLayersBox = new CheckBox { IsChecked = true };
        private readonly CheckBox _profileDeltaBox = new CheckBox { IsChecked = false };
        private readonly TextBlock _profileDeltaText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = AppTheme.FontCaption, VerticalAlignment = VerticalAlignment.Center };
        private readonly SelectableTextBlock _measureText = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = AppTheme.FontCaption + 0.5, LineHeight = 17 };
        private readonly HistogramStretchControl _histogram = new HistogramStretchControl { Height = 70, Margin = new Thickness(0, 4, 0, 2) };
        private readonly Slider _opacitySlider = new Slider { Minimum = 0, Maximum = 100, Value = 100 };
        private readonly TextBlock _opacityText = new TextBlock { Width = 40, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, FontSize = AppTheme.FontCaption };
        private readonly ComboBox _blendBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly Border _derivationGroup = new Border { IsVisible = false };
        private readonly TextBlock _lineageText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = AppTheme.FontCaption, LineHeight = 16 };
        private readonly Button _paramsBtn = new Button();
        private readonly Button _saveLayerBtn = new Button();
        private readonly SelectableTextBlock _metaText = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = AppTheme.FontCaption, LineHeight = 16 };
        private IReadOnlyList<ProfileSeries> _lastProfile = Array.Empty<ProfileSeries>();
        private CancellationTokenSource? _profileCts;
        private int _profileGeneration;
        private CancellationTokenSource? _zoneCts;
        private int _zoneGeneration;
        private DockPanel? _mainShell;

        private static readonly LayerBlendMode[] BlendModes = Enum.GetValues<LayerBlendMode>();

        // ---- layout -----------------------------------------------------------------

        private Grid BuildLayout()
        {
            var root = new DockPanel();
            _mainShell = root;

            // Windows/Linux: the horizontal in-window menu strip on top; macOS uses the system menu bar.
            var menu = OperatingSystem.IsMacOS() ? null : BuildMenu();
            _menuHost = menu;
            if (menu != null) { DockPanel.SetDock(menu, Dock.Top); root.Children.Add(menu); }
            var statusBar = BuildStatusBar();
            _statusBarHost = statusBar;
            var titleBar = BuildTitleBar();
            DockPanel.SetDock(titleBar, Dock.Top);
            root.Children.Add(titleBar);
            DockPanel.SetDock(statusBar, Dock.Bottom);
            root.Children.Add(statusBar);

            _leftColumn = new ColumnDefinition(new GridLength(Math.Max(0, _settings.LeftDockWidth)));
            _rightColumn = new ColumnDefinition(new GridLength(Math.Max(0, _settings.RightDockWidth)));
            var grid = new Grid();
            grid.ColumnDefinitions.Add(_leftColumn);
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(_rightColumn);

            var left = BuildLeftDock();
            _leftPanelBorder = left;
            Grid.SetColumn(left, 0);

            _leftSplitter = new GridSplitter { Width = 3, ResizeDirection = GridResizeDirection.Columns };
            Grid.SetColumn(_leftSplitter, 1);

            var viewHost = new Grid();
            viewHost.Children.Add(_view);
            viewHost.Children.Add(BuildMapTools());
            viewHost.Children.Add(BuildEmptyState());
            viewHost.Children.Add(BuildClipBar());
            viewHost.Children.Add(BuildPathBar());
            Grid.SetColumn(viewHost, 2);

            _rightSplitter = new GridSplitter { Width = 3, ResizeDirection = GridResizeDirection.Columns };
            Grid.SetColumn(_rightSplitter, 3);

            var right = BuildRightDock();
            _sidePanelBorder = right;
            Grid.SetColumn(right, 4);

            grid.Children.Add(left);
            grid.Children.Add(_leftSplitter);
            grid.Children.Add(viewHost);
            grid.Children.Add(_rightSplitter);
            grid.Children.Add(right);
            ApplyDockVisibility();

            root.Children.Add(grid);
            var host = new Grid();
            host.Children.Add(root);
            host.Children.Add(BuildBusyOverlay());
            return host;
        }

        private Menu? _menuHost;

        private static TextBlock Header(string text) => AppTheme.SectionLabel(text);

        /// <summary>A panel's main action: a full-width accented button with an icon, the text centred.</summary>
        private static Button PrimaryAction(Avalonia.Media.Geometry icon, string text)
        {
            var button = new Button
            {
                Content = AppTheme.IconLabel(icon, text, FontWeight.SemiBold),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinHeight = 34,
            };
            button.Classes.Add("accent");
            return button;
        }

        /// <summary>A collapsible group of controls in a side panel.</summary>
        private static Expander Section(string title, params Control[] rows)
        {
            var body = new StackPanel { Spacing = 4 };
            body.Children.AddRange(rows);
            return new Expander
            {
                Header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                Content = body,
                IsExpanded = true,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
        }

        private readonly List<(Button Button, Func<bool> IsChecked)> _mapToolChecks = new();
        private readonly Border _mapTools = new Border
        {
            Classes = { "floating" },
            Padding = new Thickness(3),
            Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>The map tools beside the map; names, shortcuts and on/off state come from the menu model.</summary>
        private Border BuildMapTools()
        {
            var commands = Flatten(BuildMenuModel()).ToList();
            var strip = new StackPanel { Spacing = 2 };
            void Add(string header, Geometry icon)
            {
                var cmd = commands.First(c => c.Header == header);
                string keys = cmd.PlatformGesture is { } g ? Shortcuts.Text(g) : cmd.ToolKey is Key k ? Shortcuts.KeyText(k) : "";
                string tip = MenuText(header) + (keys.Length > 0 ? "  " + keys : "");
                var button = new Button { Content = AppTheme.Icon(icon) };
                button.Classes.Add("icon");
                button.Classes.Add("tool");
                ToolTip.SetTip(button, tip);
                ToolTip.SetPlacement(button, PlacementMode.Right);
                Avalonia.Automation.AutomationProperties.SetName(button, tip);
                button.Click += (_, _) => cmd.Run!();
                if (cmd.IsChecked != null) _mapToolChecks.Add((button, cmd.IsChecked));
                strip.Children.Add(button);
            }
            void Divider()
            {
                var line = new Border { Height = 1, Margin = new Thickness(6, 2) };
                line.Bind(Border.BackgroundProperty, line.GetResourceObservable("RfBorderBrush"));
                strip.Children.Add(line);
            }
            Add("_Identify (click the map)", AppTheme.Icons.Target);
            Add("_Profile (multi-point path)", AppTheme.Icons.Profile);
            Add("_Measure distance / area", AppTheme.Icons.Ruler);
            Add("_Zone (zonal statistics)", AppTheme.Icons.Polygon);
            Add("Neutral line…", AppTheme.Icons.NeutralLine);
            Add("_Clip tool (drag a rectangle)", AppTheme.Icons.Crop);
            Divider();
            Add("Zoom to _fit", AppTheme.Icons.Fit);
            Add("Zoom _in", AppTheme.Icons.Plus);
            Add("Zoom _out", AppTheme.Icons.Minus);
            _mapTools.Child = strip;
            return _mapTools;
        }

        private readonly StackPanel _emptyRecent = new StackPanel { Spacing = 0, Margin = new Thickness(0, 12, 0, 0) };
        private readonly StackPanel _emptyState = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 380,
            Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>What the map area offers before anything is loaded: open, recent files, drag and drop.</summary>
        private StackPanel BuildEmptyState()
        {
            var open = PrimaryAction(AppTheme.Icons.Raster, T("Open raster…"));
            open.Click += async (_, _) => await OpenDialogAsync();
            var project = new Button { Content = T("Open project…"), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 34 };
            project.Click += async (_, _) => await OpenProjectDialogAsync();
            var hint = AppTheme.Caption(T("Or drop .ers, .tif, .erv, .geojson, .csv or .rfproj files anywhere in the window."));
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextAlignment = TextAlignment.Center;
            var emblem = AppTheme.Icon(AppTheme.Icons.Layers, 40, 1);
            emblem.Opacity = 0.55;
            _emptyState.Children.AddRange(new Control[]
            {
                emblem,
                new TextBlock { Text = T("Open a raster to begin"), FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 4) },
                open, project, hint, _emptyRecent,
            });
            return _emptyState;
        }

        private void RebuildEmptyStateRecent()
        {
            _emptyRecent.Children.Clear();
            if (_settings.RecentFiles.Count == 0) return;
            _emptyRecent.Children.Add(Header(T("Recent files")));
            foreach (string path in _settings.RecentFiles.Take(5))
            {
                var item = new Button
                {
                    Content = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                item.Classes.Add("disclosure");
                ToolTip.SetTip(item, path);
                item.Click += (_, _) => OpenRecent(path);
                _emptyRecent.Children.Add(item);
            }
        }

        /// <summary>A floating tool bar's content: title and buttons on one row, the wrapping hint below.</summary>
        private static StackPanel ToolBarContent(TextBlock title, TextBlock hint, params Control[] buttons)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
            actions.Children.AddRange(buttons);
            DockPanel.SetDock(actions, Dock.Right);
            hint.FontSize = AppTheme.FontCaption;
            return new StackPanel { Spacing = 6, Children = { new DockPanel { Children = { actions, title } }, hint } };
        }

        private Border BuildLeftDock()
        {
            var addLayerBtn = new Button
            {
                Content = T("+ Add layer…"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            };
            addLayerBtn.Classes.Add("ghost");
            addLayerBtn.Click += async (_, _) => await AddLayerDialogAsync();

            var layersStack = new StackPanel { Spacing = 2, Margin = new Thickness(10, 0, 10, 8) };
            var layersHeader = Header(T("Layers"));
            ToolTip.SetTip(layersHeader, T("Layers (top = drawn in front)"));
            layersStack.Children.Add(layersHeader);
            layersStack.Children.Add(_layersPanel);
            layersStack.Children.Add(addLayerBtn);
            var layersScroll = new ScrollViewer { Content = layersStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

            // Analysis tabs: identify / profile / measure & zone.
            var identifyStart = PrimaryAction(AppTheme.Icons.Target, T("Identify (I)"));
            identifyStart.Click += (_, _) => SetIdentifyToolActive(true);
            var identifyTab = new TabItem
            {
                Header = T("Identify"),
                Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(10, 4, 10, 10), Spacing = 10, Children = { identifyStart, _identifyText } } },
            };
            _identifyText.Text = T("Click the map to list every visible layer's value there.");

            _profileBezierBox.Content = T("Bézier curve");
            _profileAllLayersBox.Content = T("All visible layers");
            _profileBezierBox.IsCheckedChanged += (_, _) => UpdateProfile();
            _profileAllLayersBox.IsCheckedChanged += (_, _) => UpdateProfile();
            _profileDeltaBox.Content = T("Δ Bézier − bilinear");
            ToolTip.SetTip(_profileDeltaBox, T("Plot the difference between the Bézier and the bilinear profile of the active layer, scaled to fit — on a smooth surface the two curves otherwise overlap."));
            _profileDeltaBox.IsCheckedChanged += (_, _) => UpdateProfile();
            _profileChart.HoverChanged += (_, e) => _view.SetProfileHover(e.Sample);
            var profileWindowBtn = new Button { Content = T("Window…") };
            profileWindowBtn.Click += (_, _) =>
            {
                if (_lastProfile.Count > 0)
                    new ProfileWindow(_lastProfile, DistanceUnit(), UnitLabel(), sample => _view.SetProfileHover(sample)).Show(this);
            };
            var profileCsvBtn = new Button { Content = "CSV…" };
            profileCsvBtn.Click += async (_, _) => await ProfileWindow.ExportCsvAsync(this, _lastProfile, DistanceUnit());
            var profileStart = PrimaryAction(AppTheme.Icons.Profile, T("Draw profile (P)"));
            profileStart.Click += (_, _) => SetPathTool(PathTool.Profile);
            // Top: the action and the two options; bottom: Δ toggle + its reading, then the exports.
            var profileTop = new StackPanel { Spacing = 6, Children = { profileStart, _profileBezierBox, _profileAllLayersBox } };
            var profileExports = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { profileWindowBtn, profileCsvBtn } };
            var deltaRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            _profileDeltaBox.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(_profileDeltaBox, Dock.Left);
            deltaRow.Children.Add(_profileDeltaBox);
            deltaRow.Children.Add(_profileDeltaText);
            var profileBottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { deltaRow, profileExports } };
            var profilePanel = new DockPanel { Margin = new Thickness(10, 4, 10, 10) };
            _profileChart.Margin = new Thickness(0, 10, 0, 0);
            DockPanel.SetDock(profileTop, Dock.Top);
            DockPanel.SetDock(profileBottom, Dock.Bottom);
            profilePanel.Children.Add(profileTop);
            profilePanel.Children.Add(profileBottom);
            profilePanel.Children.Add(_profileChart);
            var profileTab = new TabItem { Header = T("Profile"), Content = new ScrollViewer { Content = profilePanel } };

            // Measure / zone: two equal tool buttons, the by-layer variant under them, then a hint.
            var measureBtn = new Button { Content = AppTheme.IconLabel(AppTheme.Icons.Ruler, T("Measure (M)")), HorizontalAlignment = HorizontalAlignment.Stretch };
            measureBtn.Click += (_, _) => SetPathTool(PathTool.Measure);
            var zoneBtn = new Button { Content = AppTheme.IconLabel(AppTheme.Icons.Polygon, T("Zone (Z)")), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(6, 0, 0, 0) };
            zoneBtn.Click += (_, _) => SetPathTool(PathTool.Zone);
            Grid.SetColumn(zoneBtn, 1);
            var zonalLayerBtn = new Button { Content = AppTheme.IconLabel(AppTheme.Icons.Layers, T("By polygon layer…")), HorizontalAlignment = HorizontalAlignment.Stretch };
            zonalLayerBtn.Click += async (_, _) => await ZonalByLayerAsync(null);
            var measureTools = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { measureBtn, zoneBtn } };
            _measureText.Text = T("Measure: click points on the map; double-click to close the polygon for its area.\nZone: draw a polygon to get the statistics of every visible raster inside it.");
            var measureHint = new Border { Child = _measureText };
            measureHint.Classes.Add("callout");
            var measurePanel = new StackPanel { Margin = new Thickness(10, 4, 10, 10), Spacing = 8, Children = { measureTools, zonalLayerBtn, measureHint } };
            var measureTab = new TabItem { Header = T("Measure / zone"), Content = new ScrollViewer { Content = measurePanel } };

            _analysisTabs.ItemsSource = new[] { identifyTab, profileTab, measureTab, BuildNeutralLineTab() };
            _analysisTabs.SelectedIndex = 0;
            // A segmented strip: four equal pills in one row when the dock is wide enough, else 2 × 2.
            _analysisTabs.Classes.Add("segmented");
            Avalonia.Controls.Primitives.UniformGrid? tabStrip = null;
            int TabColumns() => _analysisTabs.Bounds.Width >= 400 ? 4 : 2;
            _analysisTabs.ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() =>
                tabStrip = new Avalonia.Controls.Primitives.UniformGrid { Columns = TabColumns(), Margin = new Thickness(10, 4, 10, 6) });
            _analysisTabs.SizeChanged += (_, _) => { if (tabStrip != null) tabStrip.Columns = TabColumns(); };

            // The analysis tools need more room than a typical short layer list.
            var split = new Grid { RowDefinitions = new RowDefinitions("2*,Auto,3*") };
            Grid.SetRow(layersScroll, 0);
            var hSplitter = new GridSplitter { Height = 5, ResizeDirection = GridResizeDirection.Rows };
            Grid.SetRow(hSplitter, 1);
            var analysisHost = new DockPanel();
            var analysisHeader = Header(T("Analysis"));
            analysisHeader.Margin = new Thickness(10, 10, 10, 0);
            DockPanel.SetDock(analysisHeader, Dock.Top);
            analysisHost.Children.Add(analysisHeader);
            analysisHost.Children.Add(_analysisTabs);
            var analysisFrame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = analysisHost };
            analysisFrame.Bind(Border.BorderBrushProperty, analysisFrame.GetResourceObservable("RfBorderBrush"));
            Grid.SetRow(analysisFrame, 2);
            split.Children.Add(layersScroll);
            split.Children.Add(hSplitter);
            split.Children.Add(analysisFrame);

            return new Border { Background = AppTheme.PanelBackground, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 1, 0), Child = split };
        }

        private Border BuildRightDock()
        {
            var stack = new StackPanel { Spacing = 2, Margin = new Thickness(14, 8, 14, 10) };

            // Band / RGB
            _rgbCompositeBox.Content = T("True colour (RGB composite)");
            _bandGroup.Child = new StackPanel { Spacing = 4, Children = { AppTheme.Caption(T("Band")), _bandBox, _rgbCompositeBox } };
            _bandGroup.IsVisible = false;
            _reverseBox.Content = T("Reverse palette");

            _histogram.RangeChanged += (min, max) =>
            {
                _syncing = true;
                _minBox.Value = (decimal)min;
                _maxBox.Value = (decimal)max;
                _stretchBox.SelectedIndex = 3;
                _syncing = false;
                _view.SetValueRange(min, max);
                _legend.SetColorizer(_view.Colorizer, UnitLabel());
                _histogram.SetColorizer(_view.Colorizer);
            };
            ToolTip.SetTip(_histogram, T("Drag the two handles to set the stretch (min / max)."));

            var minWrap = new StackPanel { Children = { AppTheme.Caption(T("Min")), _minBox } };
            var maxWrap = new StackPanel { Children = { AppTheme.Caption(T("Max")), _maxBox } };
            Grid.SetColumn(maxWrap, 2);
            var minMax = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Children = { minWrap, maxWrap } };
            stack.Children.Add(Section(T("Symbology"),
                _bandGroup,
                AppTheme.Caption(T("Palette")), _paletteBox, _reverseBox,
                AppTheme.Caption(T("Palette mode")), _modeBox,
                AppTheme.Caption(T("Stretch")), _stretchBox, _histogram, minMax,
                AppTheme.Caption(T("Gamma")), _gammaSlider));

            // Layer compositing
            var opacityRow = new DockPanel();
            DockPanel.SetDock(_opacityText, Dock.Right);
            opacityRow.Children.Add(_opacityText);
            opacityRow.Children.Add(_opacitySlider);
            _blendBox.ItemsSource = BlendModes.Select(m => T(m switch
            {
                LayerBlendMode.Multiply => "Multiply (for hillshade)",
                LayerBlendMode.SoftLight => "Soft light",
                _ => m.ToString(),
            })).ToList();
            _opacitySlider.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty) return;
                _opacityText.Text = $"{_opacitySlider.Value:0} %";
                if (!_syncing && _view.ActiveLayer != null) _view.SetLayerOpacity(_view.ActiveLayer, _opacitySlider.Value / 100.0);
            };
            _blendBox.SelectionChanged += (_, _) =>
            {
                if (!_syncing && _view.ActiveLayer != null && _blendBox.SelectedIndex >= 0)
                    _view.SetLayerBlendMode(_view.ActiveLayer, BlendModes[_blendBox.SelectedIndex]);
            };

            // Derivation (recipe)
            _paramsBtn.Content = T("Parameters…");
            _paramsBtn.Click += async (_, _) => { if (_view.ActiveLayer != null) await EditRecipeAsync(_view.ActiveLayer); };
            _saveLayerBtn.Content = T("Save…");
            _saveLayerBtn.Click += async (_, _) => { if (_view.ActiveLayer != null) await SaveRasterLayerAsync(_view.ActiveLayer); };
            _derivationGroup.Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    AppTheme.Caption(T("Derivation")),
                    _lineageText,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _paramsBtn, _saveLayerBtn } },
                },
            };
            stack.Children.Add(Section(T("Layer"),
                AppTheme.Caption(T("Opacity")), opacityRow, AppTheme.Caption(T("Blend mode")), _blendBox, _derivationGroup));

            // Information
            var headerBtn = new Button { Content = T("Full ERS header…") };
            headerBtn.Click += async (_, _) => await ShowHeaderAsync();
            stack.Children.Add(Section(T("Information"), _metaText, headerBtn));
            var export = Section(T("Save / export format"),
                AppTheme.Caption(T("Output cell type")), _outTypeBox, AppTheme.Caption(T("Output byte order")), _outOrderBox);
            export.IsExpanded = false; // rarely changed
            stack.Children.Add(export);

            var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

            var legendGroup = new DockPanel { Margin = new Thickness(8, 0, 8, 8) };
            // The legend sits below a hairline, its label aligned with the section labels above.
            var legendLabel = AppTheme.SectionLabel(T("Legend"));
            legendLabel.Margin = new Thickness(14, 12, 0, 6);
            _legend.Height = 164;
            _legend.Margin = new Thickness(14, 0, 0, 0);
            _legend.HorizontalAlignment = HorizontalAlignment.Left;
            var legendBox = new DockPanel();
            DockPanel.SetDock(legendLabel, Dock.Top);
            legendBox.Children.Add(legendLabel);
            legendBox.Children.Add(_legend);
            var legendFrame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = legendBox };
            legendFrame.Bind(Border.BorderBrushProperty, legendFrame.GetResourceObservable("RfBorderBrush"));
            DockPanel.SetDock(legendFrame, Dock.Bottom);
            legendGroup.Children.Add(legendFrame);
            legendGroup.Children.Add(scroll);

            return new Border { Background = AppTheme.PanelBackground, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1, 0, 0, 0), Child = legendGroup };
        }

        // ---- docks ------------------------------------------------------------------

        private bool _leftDockVisible = true, _rightDockVisible = true;

        private void ToggleLeftDock() { _leftDockVisible = !_leftDockVisible; ApplyDockVisibility(); }
        private void ToggleRightDock() { _rightDockVisible = !_rightDockVisible; ApplyDockVisibility(); }

        private void ToggleMapOnly()
        {
            bool anyVisible = _leftDockVisible || _rightDockVisible;
            _leftDockVisible = _rightDockVisible = !anyVisible;
            ApplyDockVisibility();
        }

        private void ApplyDockVisibility()
        {
            if (_leftColumn == null || _rightColumn == null) return;
            if (_leftPanelBorder != null) _leftPanelBorder.IsVisible = _leftDockVisible;
            if (_sidePanelBorder != null) _sidePanelBorder.IsVisible = _rightDockVisible;
            if (_leftSplitter != null) _leftSplitter.IsVisible = _leftDockVisible;
            if (_rightSplitter != null) _rightSplitter.IsVisible = _rightDockVisible;
            _leftColumn.Width = _leftDockVisible ? new GridLength(Math.Max(180, _settings.LeftDockWidth)) : new GridLength(0);
            _rightColumn.Width = _rightDockVisible ? new GridLength(Math.Max(200, _settings.RightDockWidth)) : new GridLength(0);
            RefreshMenuChecks();
        }

        private void RememberDockWidths()
        {
            if (_leftColumn != null && _leftDockVisible) _settings.LeftDockWidth = _leftColumn.ActualWidth;
            if (_rightColumn != null && _rightDockVisible) _settings.RightDockWidth = _rightColumn.ActualWidth;
        }

        // ---- path tools (profile / measure / zone) -----------------------------------------

        private Border BuildPathBar()
        {
            _pathFinishBtn.Content = T("Finish (Enter)");
            _pathFinishBtn.Click += (_, _) => _view.FinishPath();
            var clearBtn = new Button { Content = T("Clear") };
            clearBtn.Click += (_, _) => _view.ClearPath();
            var closeBtn = new Button { Content = T("Close") };
            closeBtn.Click += (_, _) => SetPathTool(PathTool.None);

            _pathBar.Child = ToolBarContent(_pathTitleText, _pathInfoText, _pathFinishBtn, clearBtn, closeBtn);
            return _pathBar;
        }

        private void SetPathTool(PathTool tool)
        {
            OnDesignToolChanging(tool);
            if (tool != PathTool.NeutralLine)
            {
                _neutralCts?.Cancel();
                _neutralPendingStart = null;
                if (_neutralStage is NeutralStage.PickStart or NeutralStage.PickEnd) SetNeutralStage(NeutralStage.Ready);
            }
            else if (_neutralStage is NeutralStage.Ready or NeutralStage.Failed) SetNeutralStage(NeutralStage.PickStart);
            if (tool != PathTool.Profile)
            {
                _profileGeneration++;
                _profileCts?.Cancel();
            }
            if (tool != PathTool.Zone)
            {
                _zoneGeneration++;
                _zoneCts?.Cancel();
            }
            if (tool != PathTool.None)
            {
                SetClipToolActive(false);
                _view.IdentifyMode = false;
                Flash(_layerInfo);
                if (!_leftDockVisible) { _leftDockVisible = true; ApplyDockVisibility(); }
                _analysisTabs.SelectedIndex = tool == PathTool.NeutralLine ? 3 : tool == PathTool.Profile ? 1 : 2;
            }
            _view.PathToolMode = tool;
            _pathBar.IsVisible = tool != PathTool.None && tool != PathTool.NeutralLine;
            _pathTitleText.Text = tool switch
            {
                PathTool.Profile => T("Profile"),
                PathTool.NeutralLine => T("Neutral line"),
                PathTool.Measure => T("Measure"),
                PathTool.Zone => T("Zone"),
                _ => "",
            };
            OnPathChanged();
            RefreshMenuChecks();
        }

        private void OnPathChanged()
        {
            var tool = _view.PathToolMode;
            int n = _view.CurrentPath.Count;
            _pathInfoText.Text = n == 0
                ? T("click to add points · drag a point to move it · drag a segment midpoint to insert a point · double-click / right-click / Enter to finish · Backspace removes the last point")
                : _view.IsPathFinished ? L.F("{0} point(s) — drag a point to adjust, click the map to start a new path", n)
                : L.F("{0} point(s) — double-click / Enter to finish, Backspace to undo a point, Esc to clear", n);
            _pathFinishBtn.IsVisible = !_view.IsPathFinished;
            if (tool == PathTool.NeutralLine) _pathInfoText.Text = "";
            switch (tool)
            {
                case PathTool.Profile: UpdateProfile(); break;
                case PathTool.Measure: UpdateMeasure(); break;
                case PathTool.Zone: UpdateZone(); break;
            }
        }

        private string DistanceUnit() => L.UnitName(_view.Document?.Header.CoordinateSpace.EffectiveUnits ?? "m");

        private static readonly Color[] SeriesColors =
        {
            Color.FromRgb(80, 200, 255), Color.FromRgb(255, 170, 60), Color.FromRgb(140, 230, 120),
            Color.FromRgb(240, 110, 200), Color.FromRgb(200, 200, 90),
        };

        private async void UpdateProfile()
        {
            _view.SetProfileHover(null);
            _profileCts?.Cancel();
            _profileCts?.Dispose();
            _profileCts = new CancellationTokenSource();
            CancellationToken token = _profileCts.Token;
            int generation = ++_profileGeneration;

            var path = _view.CurrentPath.ToList();
            var active = _view.ActiveLayer;
            if (path.Count < 2 || active == null || active.IsFrame)
            {
                ApplyProfileCalculation(new ProfileCalculation(new List<ProfileSeries>(), null, null));
                return;
            }

            // Bézier and bilinear agree at the cell centres and differ only between them, so
            // sample at least 4 points per cell of the active layer (capped for responsiveness).
            double length = Measurement.Length(path);
            var (cellX, cellY) = active.Document.GeoReference.CellSize;
            double cell = Math.Min(cellX, cellY);
            double spacing = Math.Max(Math.Min(length / 600.0, cell / 4.0), Math.Max(length / 8000.0, 1e-9));
            var layers = _profileAllLayersBox.IsChecked == true
                ? _view.DrawOrder.OfType<RasterLayer>().Where(l => l.IsVisible && !l.IsFrame).Reverse().ToList()
                : new List<RasterLayer> { active };
            if (!layers.Contains(active)) layers.Insert(0, active);
            layers.Remove(active);
            layers.Insert(0, active);

            var requests = new List<ProfileLayerRequest>();
            int ci = 0;
            foreach (var layer in layers)
            {
                if (layer.ShowRgbComposite) continue;
                var geo = layer.Document.GeoReference;
                if (!geo.IsInvertible || (layer.Raster == null && layer.Source == null)) continue;
                requests.Add(new ProfileLayerRequest(layer.Name, layer.Raster, layer.Source,
                    layer.SourceFactory, layer.ActiveBand, geo, ReferenceEquals(layer, active),
                    SeriesColors[ci++ % SeriesColors.Length]));
            }

            try
            {
                bool includeBezier = _profileBezierBox.IsChecked == true;
                Color bezierColor = AppTheme.IsDark ? Colors.White : Color.FromRgb(0x1F, 0x26, 0x30);
                string bezierName = T("Bézier");
                ProfileCalculation calculation = await Task.Run(
                    () => CalculateProfile(requests, path, spacing, includeBezier, bezierName, bezierColor, token), token);
                if (token.IsCancellationRequested || generation != _profileGeneration) return;
                ApplyProfileCalculation(calculation);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"Profile calculation failed: {ex}");
                if (generation == _profileGeneration)
                    ApplyProfileCalculation(new ProfileCalculation(new List<ProfileSeries>(), null, null));
            }
        }

        private static ProfileCalculation CalculateProfile(
            IReadOnlyList<ProfileLayerRequest> requests, IReadOnlyList<(double X, double Y)> path,
            double spacing, bool includeBezier, string bezierName, Color bezierColor, CancellationToken token)
        {
            var series = new List<ProfileSeries>();
            IReadOnlyList<ProfileSample>? bilinear = null, bezier = null;
            foreach (ProfileLayerRequest request in requests)
            {
                token.ThrowIfCancellationRequested();
                IReadOnlyList<ProfileSample> samples = ReadLayer(request.Raster, request.Source, request.SourceFactory,
                    raster => RasterProfiler.SamplePolylineWorld(raster, request.GeoReference, path, spacing),
                    source => RasterProfiler.SamplePolylineWorld(source, request.GeoReference, path, spacing, request.Band, cancellationToken: token));

                series.Add(new ProfileSeries(request.Name, samples, request.Color));
                if (!request.IsActive) continue;
                bilinear = samples;
                // The current Bézier interpolator needs an in-memory 4×4 neighbourhood. The
                // regular profile remains available for streaming layers without materialising
                // the dataset; Bézier can still be compared on loaded/clipped layers.
                if (includeBezier && request.Raster != null)
                {
                    var options = new BezierPatchOptions();
                    bezier = RasterProfiler.SamplePolylineWorld(request.Raster, request.GeoReference, path, spacing,
                        (r, c, row) => BezierPatchInterpolator.Sample(r, c, row, options));
                    series.Add(new ProfileSeries(request.Name + " · " + bezierName, bezier, bezierColor, dashed: true));
                }
            }
            return new ProfileCalculation(series, bilinear, bezier);
        }

        private void ApplyProfileCalculation(ProfileCalculation calculation)
        {
            _lastProfile = calculation.Series; // CSV, the profile window and the PDF report always get the real profile
            _profileDeltaBox.IsEnabled = calculation.Bezier != null;
            var delta = calculation.Bilinear != null && calculation.Bezier != null
                ? ProfileDifference(calculation.Bilinear, calculation.Bezier)
                : null;
            string unit = UnitLabel() ?? "";
            if (delta == null || !delta.Any(s => s.Value.HasValue))
            {
                _profileDeltaText.IsVisible = false;
                _profileChart.SetSeries(calculation.Series, DistanceUnit(), UnitLabel());
                return;
            }

            var values = delta.Where(s => s.Value.HasValue).Select(s => Math.Abs(s.Value!.Value)).ToList();
            _profileDeltaText.IsVisible = true;
            _profileDeltaText.Foreground = AppTheme.TextSecondary;
            _profileDeltaText.Text = L.F("max |Δ| {0:g3} {1} · mean {2:g3} {1}", values.Max(), unit, values.Average()).Replace("  ", " ", StringComparison.Ordinal);
            _profileChart.SetSeries(
                _profileDeltaBox.IsChecked == true
                    ? new[] { new ProfileSeries(T("Δ Bézier − bilinear"), delta, ((SolidColorBrush)AppTheme.Accent).Color) }
                    : calculation.Series,
                DistanceUnit(), UnitLabel());
        }

        private sealed record ProfileLayerRequest(string Name, Raster? Raster, IRasterSource? Source,
            Func<IRasterSource>? SourceFactory, int Band, RasterGeoReference GeoReference,
            bool IsActive, Color Color);

        private sealed record ProfileCalculation(List<ProfileSeries> Series,
            IReadOnlyList<ProfileSample>? Bilinear, IReadOnlyList<ProfileSample>? Bezier);

        /// <summary>Sample-by-sample <paramref name="bezier"/> − <paramref name="bilinear"/> (same path, same spacing).</summary>
        private static List<ProfileSample> ProfileDifference(IReadOnlyList<ProfileSample> bilinear, IReadOnlyList<ProfileSample> bezier) =>
            bilinear.Zip(bezier, (a, b) => new ProfileSample(a.Distance, a.X, a.Y,
                a.Value.HasValue && b.Value.HasValue ? b.Value.Value - a.Value.Value : null)).ToList();

        private void UpdateMeasure()
        {
            var path = _view.CurrentPath.ToList();
            string unit = DistanceUnit();
            if (path.Count < 2) { _measureText.Text = T("Click at least two points on the map."); return; }

            var sb = new StringBuilder();
            sb.AppendLine(L.F("Length: {0:N2} {1}", Measurement.Length(path), unit));
            var active = _view.ActiveLayer;
            if (active?.Raster != null && !active.IsFrame && active.Document.GeoReference.IsInvertible)
            {
                double surface = Measurement.SurfaceLength(active.Raster, active.Document.GeoReference, path, Math.Max(Measurement.Length(path) / 1000.0, 1e-9));
                sb.AppendLine(L.F("Surface length over “{0}”: {1:N2} {2}", active.Name, surface, unit));
            }
            if (path.Count >= 3)
            {
                sb.AppendLine(L.F("Perimeter (closed): {0:N2} {1}", Measurement.Perimeter(path), unit));
                sb.AppendLine(L.F("Area (closed): {0:N2} {1}²", Measurement.Area(path), unit));
            }
            if (!_view.IsPathFinished) sb.AppendLine().Append(T("(still drawing — double-click to finish)"));
            _measureText.Text = sb.ToString().TrimEnd();
        }

        private async void UpdateZone()
        {
            _zoneCts?.Cancel();
            _zoneCts?.Dispose();
            _zoneCts = new CancellationTokenSource();
            CancellationToken token = _zoneCts.Token;
            int generation = ++_zoneGeneration;

            var path = _view.CurrentPath.ToList();
            if (path.Count < 3) { _measureText.Text = T("Draw a polygon with at least three points."); return; }
            string unit = DistanceUnit();
            string heading = L.F("Zone area: {0:N2} {1}² · perimeter {2:N2} {1}", Measurement.Area(path), unit, Measurement.Perimeter(path));
            _measureText.Text = heading + "\n\n" + T("Computing zonal statistics…");

            var requests = _view.DrawOrder.OfType<RasterLayer>()
                .Where(l => l.IsVisible && !l.IsFrame && (l.Raster != null || l.Source != null))
                .Reverse()
                .Select(l => new ZoneLayerRequest(l.Name, l.Raster, l.Source, l.SourceFactory,
                    l.ActiveBand, l.Document.GeoReference))
                .Where(r => r.GeoReference.IsInvertible)
                .ToList();

            try
            {
                List<ZoneLayerResult> results = await Task.Run(() => CalculateZones(requests, path, token), token);
                if (token.IsCancellationRequested || generation != _zoneGeneration) return;

                var sb = new StringBuilder(heading);
                foreach (ZoneLayerResult result in results)
                {
                    sb.AppendLine().AppendLine();
                    AppendZoneResult(sb, result.Name, result.Result);
                }
                _measureText.Text = sb.ToString().TrimEnd();
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"Zonal statistics failed: {ex}");
                if (generation == _zoneGeneration)
                    _measureText.Text = heading + "\n\n" + T("Operation failed") + ": " + ex.Message;
            }
        }

        private static List<ZoneLayerResult> CalculateZones(
            IReadOnlyList<ZoneLayerRequest> requests, IReadOnlyList<(double X, double Y)> path,
            CancellationToken token)
        {
            var results = new List<ZoneLayerResult>(requests.Count);
            foreach (ZoneLayerRequest request in requests)
            {
                token.ThrowIfCancellationRequested();
                ZonalResult result = ReadLayer(request.Raster, request.Source, request.SourceFactory,
                    raster => ZonalStatistics.Compute(raster, request.GeoReference, path, token),
                    source => ZonalStatistics.Compute(source, request.GeoReference, path, request.Band, cancellationToken: token));
                results.Add(new ZoneLayerResult(request.Name, result));
            }
            return results;
        }

        private static void AppendZoneResult(StringBuilder sb, string name, ZonalResult result)
        {
            sb.AppendLine(name);
            sb.AppendLine(result.Count == 0
                ? "  " + T("no valid cells inside")
                : L.F("  cells {0:N0} (+{1:N0} no-data) · min {2:g6} · max {3:g6}\n  mean {4:g6} · σ {5:g6} · sum {6:g6}",
                    result.Count, result.NoDataCount, result.Minimum, result.Maximum,
                    result.Mean, result.StandardDeviation, result.Sum));
        }

        /// <summary>
        /// Runs a computation on a layer captured for a background thread: on its in-memory raster
        /// when loaded, otherwise on its streaming source — a fresh one from the factory when there
        /// is one (closed afterwards), so the worker never shares the view's own reader.
        /// </summary>
        private static TResult ReadLayer<TResult>(Raster? raster, IRasterSource? source, Func<IRasterSource>? sourceFactory,
            Func<Raster, TResult> loaded, Func<IRasterSource, TResult> streamed)
        {
            if (raster != null) return loaded(raster);
            IRasterSource? owned = null;
            try { return streamed(sourceFactory != null ? owned = sourceFactory() : source!); }
            finally { owned?.Dispose(); }
        }

        private sealed record ZoneLayerRequest(string Name, Raster? Raster, IRasterSource? Source,
            Func<IRasterSource>? SourceFactory, int Band, RasterGeoReference GeoReference);

        private sealed record ZoneLayerResult(string Name, ZonalResult Result);

        private sealed record PolygonZone(string? Attribute, IReadOnlyList<(double X, double Y)> Ring);

        private sealed record PolygonZoneResult(string? Attribute, ZonalResult Result);

        private sealed record RasterLayerRequest(Raster? Raster, IRasterSource? Source,
            Func<IRasterSource>? SourceFactory, int Band, RasterGeoReference GeoReference);

        private static List<PolygonZoneResult> CalculatePolygonZones(
            RasterLayerRequest raster, IReadOnlyList<PolygonZone> zones,
            CancellationToken cancellationToken)
        {
            var results = new List<PolygonZoneResult>(zones.Count);
            IRasterSource? ownedSource = null;
            try
            {
                IRasterSource? source = null;
                if (raster.Raster == null)
                    source = raster.SourceFactory != null ? ownedSource = raster.SourceFactory() : raster.Source;
                foreach (PolygonZone zone in zones)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ZonalResult result = raster.Raster != null
                        ? ZonalStatistics.Compute(raster.Raster, raster.GeoReference, zone.Ring, cancellationToken)
                        : ZonalStatistics.Compute(source!, raster.GeoReference, zone.Ring, raster.Band,
                            cancellationToken: cancellationToken);
                    results.Add(new PolygonZoneResult(zone.Attribute, result));
                }
            }
            finally
            {
                ownedSource?.Dispose();
            }
            return results;
        }

        /// <summary>Zonal statistics of the active raster for every polygon of a vector layer, as a table with CSV export.</summary>
        private async Task ZonalByLayerAsync(VectorLayer? layer)
        {
            var raster = _view.ActiveLayer;
            if (raster == null || raster.IsFrame || (raster.Raster == null && raster.Source == null))
            {
                await MessageAsync(T("Zonal statistics"), T("Select a raster layer first."));
                return;
            }
            layer ??= _view.VectorLayers.FirstOrDefault(v => v.Document.Objects.OfType<VectorPolyObject>().Any(p => p is VectorPolygon or VectorMapPolygon));
            if (layer == null)
            {
                await MessageAsync(T("Zonal statistics"), T("Add a vector layer with polygons (e.g. .erv, GeoJSON) first."));
                return;
            }

            var polygons = layer.Document.Objects.OfType<VectorPolyObject>().Where(p => (p is VectorPolygon or VectorMapPolygon) && p.Points.Count >= 3).ToList();
            var boxes = layer.Document.Objects.OfType<VectorBox>().ToList();
            var geo = raster.Document.GeoReference;
            if (!geo.IsInvertible) return;
            var zones = polygons.Select(p => new PolygonZone(p.Attribute, p.Points.ToList()))
                .Concat(boxes.Select(b => new PolygonZone(b.Attribute,
                    new[] { (b.Ltx, b.Lty), (b.Rbx, b.Lty), (b.Rbx, b.Rby), (b.Ltx, b.Rby) })))
                .ToList();
            if (zones.Count == 0) { await MessageAsync(T("Zonal statistics"), T("The layer has no polygons.")); return; }

            var request = new RasterLayerRequest(raster.Raster, raster.Source, raster.SourceFactory, raster.ActiveBand, geo);
            List<PolygonZoneResult>? computed = null;
            await RunBusyAsync(T("Computing zonal statistics…"), T("Zonal statistics"), T("Zonal statistics cancelled."),
                token => CalculatePolygonZones(request, zones, token), r => computed = r);
            if (computed == null) return;

            var rows = new List<string> { "zone,attribute,cells,nodata,min,max,mean,std,sum,area" };
            var text = new StringBuilder();
            int i = 0;
            foreach (PolygonZoneResult item in computed)
            {
                i++;
                ZonalResult z = item.Result;
                rows.Add(string.Join(",", i, "\"" + (item.Attribute ?? "").Replace("\"", "\"\"", StringComparison.Ordinal) + "\"", z.Count, z.NoDataCount,
                    Inv(z.Minimum), Inv(z.Maximum), Inv(z.Mean), Inv(z.StandardDeviation), Inv(z.Sum), Inv(z.Area)));
                text.AppendLine(L.F("#{0} {1}: n={2:N0}  min {3:g5}  max {4:g5}  mean {5:g5}  σ {6:g5}", i, item.Attribute ?? "", z.Count, z.Minimum, z.Maximum, z.Mean, z.StandardDeviation));
            }

            var export = Dialogs.Secondary(T("Export CSV…"));
            export.Click += async (_, _) =>
            {
                var path = await Dialogs.SavePathAsync(this, T("Export zonal statistics"), "zonal.csv", FileTypes.Only(FileTypes.Csv));
                if (!string.IsNullOrEmpty(path)) File.WriteAllLines(path!, rows);
            };
            await Dialogs.InfoAsync(this, L.F("Zonal statistics — {0} × {1}", raster.Name, layer.Name), MonospaceText(text.ToString()),
                width: 640, height: 420, export);
        }

        /// <summary>A scrollable, selectable block of fixed-width text (headers, tables).</summary>
        private static ScrollViewer MonospaceText(string text) => new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new SelectableTextBlock { Text = text, FontFamily = AppTheme.MonospaceFont, FontSize = 12 },
        };

        private static string Inv(double v) => double.IsNaN(v) ? "" : v.ToString("g9", CultureInfo.InvariantCulture);

        // ---- active-layer panel -------------------------------------------------------------

        private void OnRasterLoaded()
        {
            var active = _view.ActiveLayer;
            if (active == null || active.IsFrame)
            {
                SetControlsEnabled(false);
                _bandGroup.IsVisible = false;
                _derivationGroup.IsVisible = false;
                _histogram.SetData(null, null);
                _legend.SetColorizer(null);
                _metaText.Text = active?.IsFrame == true ? T("Vector-only view — add a raster layer for values, palettes and analysis.") : T("No layers loaded.");
                _infoText.Text = _layerInfo = active?.IsFrame == true ? T("Vector-only view") : T("No layers loaded.");
                _coordText.Text = _cellText.Text = _valueText.Text = "";
                UpdateScaleText();
                return;
            }

            SetControlsEnabled(true);
            var c = _view.Colorizer!;
            _syncing = true;
            _minBox.Value = (decimal)c.Minimum;
            _maxBox.Value = (decimal)c.Maximum;
            _gammaSlider.Value = c.Gamma;
            _modeBox.SelectedIndex = c.Mode switch
            {
                PaletteRenderMode.Discrete when c.ClassCount >= 16 => 2,
                PaletteRenderMode.Discrete => 1,
                PaletteRenderMode.Nearest => 3,
                _ => 0,
            };
            // Show THIS layer's own palette in the side panel.
            string paletteName = c.Palette.Name;
            bool reversed = paletteName.EndsWith(" (reversed)", StringComparison.Ordinal);
            if (reversed) paletteName = paletteName.Substring(0, paletteName.Length - " (reversed)".Length);
            if (_palettes.Resolve(paletteName) is { } knownPalette) _paletteBox.SelectedItem = knownPalette;
            _reverseBox.IsChecked = reversed;
            _opacitySlider.Value = active.Opacity * 100;
            _opacityText.Text = $"{active.Opacity * 100:0} %";
            _blendBox.SelectedIndex = Array.IndexOf(BlendModes, active.BlendMode);
            _syncing = false;

            var header = _view.Document!.Header;
            UpdateBandSelector(header);
            var stats = _view.CurrentStatistics;
            string crs = header.CoordinateSpace.Projection ?? "RAW";
            if (header.CoordinateSpace.TryGetEpsg(out int epsg)) crs += $" (EPSG:{epsg})";
            string statsText = stats == null
                ? "—"
                : L.F("data {0:g4} … {1:g4}  (µ {2:g4}, σ {3:g4}){4}", stats.Minimum, stats.Maximum, stats.Mean, stats.StandardDeviation,
                    _view.IsStreaming ? T(", approx.") : "");
            _infoText.Text = _layerInfo = string.Format(CultureInfo.CurrentCulture,
                "{0}  |  {1}×{2}  {3}  {4}  |  {5}{6}",
                active.Name, header.RasterInfo.NrOfCellsPerLine, header.RasterInfo.NrOfLines,
                header.RasterInfo.CellType, crs, statsText, _view.IsStreaming ? "  |  " + T("streaming (large dataset)") : "");

            _metaText.Text = L.F("{0}\n{1}×{2} cells · {3} band(s) · {4} · {5}\ncell {6:g6} × {7:g6} {8} · rotation {9:g4}°\n{10}\n{11}",
                active.Name, header.RasterInfo.NrOfCellsPerLine, header.RasterInfo.NrOfLines, active.BandCount,
                header.RasterInfo.CellType, header.ByteOrder, header.RasterInfo.CellSizeX, header.RasterInfo.CellSizeY,
                L.UnitName(header.CoordinateSpace.EffectiveUnits), header.CoordinateSpace.Rotation.Degrees, crs,
                active.Document.HeaderPath ?? T("(in memory — not saved)"));

            _derivationGroup.IsVisible = active.Lineage != null || active.IsUnsaved;
            _lineageText.Text = (active.Lineage ?? T("Derived layer")) + (active.IsUnsaved ? "\n● " + T("In memory only — not saved yet") : "");
            _paramsBtn.IsVisible = active.Recipe != null;
            _saveLayerBtn.IsVisible = active.IsUnsaved;

            // Reflect the model without writing the UI's preset class counts back into it.
            _legend.SetColorizer(c, UnitLabel());
            _histogram.SetData(active.ActiveRaster, c);
            UpdateScaleText();
            UpdatePaletteControlsEnabled(); // must come last: overrides the legend/enabled-state above when in RGB composite mode
        }

        private void UpdateStatus(RasterReadoutEventArgs r)
        {
            if (_view.Document == null)
            {
                _coordText.Text = _cellText.Text = _valueText.Text = "";
                return;
            }
            _coordText.Text = L.F("E {0:0.###}   N {1:0.###}", r.WorldX, r.WorldY);
            if (_view.ActiveLayer?.IsFrame == true) { _cellText.Text = _valueText.Text = ""; return; }
            _cellText.Text = r.InsideRaster ? L.F("cell [{0}, {1}]", r.Column, r.Row) : T("cell —");
            _valueText.Text = r.Value.HasValue
                ? T("value") + " " + L.Num(r.Value.Value)
                : (r.InsideRaster ? T("value (no-data)") : T("value —"));
        }

        private void SetControlsEnabled(bool on)
        {
            foreach (var c in new Control[] { _bandBox, _paletteBox, _reverseBox, _stretchBox, _modeBox, _minBox, _maxBox, _gammaSlider, _outTypeBox, _outOrderBox, _opacitySlider, _blendBox, _histogram })
                c.IsEnabled = on;
        }

        private async Task ShowHeaderAsync()
        {
            var doc = _view.Document;
            if (doc == null || _view.ActiveLayer?.IsFrame == true) return;
            await Dialogs.InfoAsync(this, T("ERS header") + " — " + _view.ActiveLayer!.Name, MonospaceText(doc.Header.ToErsText()), width: 620, height: 560);
        }

        // ---- layer cards --------------------------------------------------------------------

        private void RebuildLayersPanel()
        {
            _layersPanel.Children.Clear();
            var drawOrder = _view.DrawOrder;

            _emptyState.IsVisible = drawOrder.Count == 0;
            _mapTools.IsVisible = drawOrder.Count > 0;
            if (drawOrder.Count == 0)
            {
                _layersPanel.Children.Add(AppTheme.Caption(T("No layers yet.")));
                return;
            }

            // The panel reads from the exact shared draw stack, top to bottom.
            for (int i = drawOrder.Count - 1; i >= 0; i--)
            {
                switch (drawOrder[i])
                {
                    case VectorLayer vectorLayer: AddVectorLayerCard(vectorLayer); break;
                    case RasterLayer rasterLayer when !rasterLayer.IsFrame: AddRasterLayerCard(rasterLayer); break;
                }
            }
        }

        private void AddVectorLayerCard(VectorLayer layer)
        {
            var visBox = new CheckBox { IsChecked = layer.IsVisible, VerticalAlignment = VerticalAlignment.Center };
            visBox.IsCheckedChanged += (_, _) => RunLayerActionSafely(() => _view.SetVectorLayerVisible(layer, visBox.IsChecked == true));

            var nameText = new TextBlock
            {
                Text = layer.Name + (layer.IsUnsaved ? " ●" : ""),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(nameText, LayerTip(layer.Name, layer.Lineage, layer.IsUnsaved) + "\n" + L.F("{0} object(s)", layer.Document.Objects.Count));
            // Recompute lives in the ⋮ menu here: the style row has no room for another button.
            var styleRow = BuildVectorStyleRow(layer);
            if (layer.IsUnsaved)
            {
                var saveBtn = IconButton(LayerIcon.Save);
                ToolTip.SetTip(saveBtn, T("Save this derived layer as .erv"));
                saveBtn.Click += async (_, _) => await SaveVectorLayerAsync(layer);
                styleRow.Children.Add(saveBtn);
            }
            _layersPanel.Children.Add(BuildLayerCard(layer, visBox, LayerLabel(AppTheme.Icons.Polygon, layer.Lineage != null, nameText), () => BuildVectorContextMenu(layer), isActive: false, styleRow));
        }

        private void AddRasterLayerCard(RasterLayer layer)
        {
            bool isActive = ReferenceEquals(layer, _view.ActiveLayer);

            var visBox = new CheckBox { IsChecked = layer.IsVisible, VerticalAlignment = VerticalAlignment.Center };
            // Bound to the layer object, not its momentary list position.
            visBox.IsCheckedChanged += (_, _) => RunLayerActionSafely(() => _view.SetLayerVisible(layer, visBox.IsChecked == true));

            // The whole card selects the layer (see below), so the name is plain text.
            var nameText = new TextBlock
            {
                Text = layer.Name + (layer.IsUnsaved ? " ●" : ""),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = isActive ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(2, 0),
            };
            ToolTip.SetTip(nameText, LayerTip(layer.Name, layer.Lineage, layer.IsUnsaved, layer.IsStreaming));

            var card = BuildLayerCard(layer, visBox, LayerLabel(AppTheme.Icons.Raster, layer.Lineage != null, nameText), () => BuildRasterContextMenu(layer), isActive, BuildRasterLayerRow(layer));
            // A left click anywhere on the card selects the layer; its buttons, checkbox and slider
            // handle their own presses first (those arrive here already handled).
            card.Cursor = new Cursor(StandardCursorType.Hand);
            card.PointerPressed += (_, e) =>
            {
                if (e.Handled || !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed || isActive) return;
                RunLayerActionSafely(() => _view.SetActiveLayer(layer));
            };
            _layersPanel.Children.Add(card);
        }

        /// <summary>A raster card's second row: opacity, blend-mode hint, streaming badge, recompute and save buttons.</summary>
        private StackPanel BuildRasterLayerRow(RasterLayer layer)
        {
            var opacity = new Slider { Minimum = 0, Maximum = 100, Value = layer.Opacity * 100, Width = 120, VerticalAlignment = VerticalAlignment.Center };
            var percent = new TextBlock { Text = $"{layer.Opacity * 100:0} %", VerticalAlignment = VerticalAlignment.Center, Width = 36, FontSize = AppTheme.FontCaption, Foreground = AppTheme.TextSecondary };
            ToolTip.SetTip(opacity, T("Layer opacity"));
            opacity.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty) return;
                _view.SetLayerOpacity(layer, opacity.Value / 100.0);
                percent.Text = $"{opacity.Value:0} %";
                if (ReferenceEquals(layer, _view.ActiveLayer)) { _syncing = true; _opacitySlider.Value = opacity.Value; _syncing = false; }
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(28, 0, 0, 0) };
            row.Children.Add(opacity);
            row.Children.Add(percent);
            if (layer.BlendMode != LayerBlendMode.Normal)
                row.Children.Add(new TextBlock { Text = T(layer.BlendMode.ToString()), Foreground = AppTheme.TextSecondary, FontSize = AppTheme.FontCaption, VerticalAlignment = VerticalAlignment.Center });
            if (layer.IsStreaming) row.Children.Add(new TextBlock { Text = T("streaming"), Foreground = AppTheme.TextSecondary, VerticalAlignment = VerticalAlignment.Center, FontSize = AppTheme.FontCaption });
            if (layer.Recipe != null)
            {
                var gear = IconButton(LayerIcon.Recompute);
                ToolTip.SetTip(gear, T("Change parameters and recompute"));
                gear.Click += async (_, _) => await EditRecipeAsync(layer);
                row.Children.Add(gear);
            }
            if (layer.IsUnsaved)
            {
                var saveBtn = IconButton(LayerIcon.Save);
                ToolTip.SetTip(saveBtn, T("Save this derived layer (.ers + data)"));
                saveBtn.Click += async (_, _) => await SaveRasterLayerAsync(layer);
                row.Children.Add(saveBtn);
            }
            return row;
        }

        private static MenuItem Item(string header, Action run)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => run();
            return item;
        }

        private ContextMenu BuildRasterContextMenu(RasterLayer layer)
        {
            void Activate() => _view.SetActiveLayer(layer);
            var menu = new ContextMenu();
            menu.Items.Add(Item(T("Zoom to layer"), () => { var b = layer.Document.GeoReference.WorldBounds(); _view.ZoomToWorld(b.MinX, b.MinY, b.MaxX, b.MaxY); }));
            menu.Items.Add(Item(T("Make active"), Activate));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Statistics & histogram…"), () => { Activate(); _ = ShowStatisticsAsync(); }));
            menu.Items.Add(Item(T("Generate contours…"), () => { Activate(); _ = GenerateContoursAsync(); }));
            menu.Items.Add(Item(T("Bézier-patch subdivision…"), () => { Activate(); _ = BezierSubdivisionAsync(); }));
            menu.Items.Add(Item(T("Filter (convolution)…"), () => { Activate(); _ = FilterAsync(); }));
            menu.Items.Add(Item(T("Hillshade"), () => { Activate(); _ = ComputeTerrainAsync("hillshade", T("Hillshade")); }));
            menu.Items.Add(Item(T("Slope"), () => { Activate(); _ = ComputeTerrainAsync("slope", T("Slope")); }));
            if (layer.Recipe != null)
                menu.Items.Add(Item(T("Parameters / recompute…"), () => _ = EditRecipeAsync(layer)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Save layer as…"), () => _ = SaveRasterLayerAsync(layer)));
            menu.Items.Add(Item(T("Full ERS header…"), () => { Activate(); _ = ShowHeaderAsync(); }));
            if (layer.Document.HeaderPath != null)
                menu.Items.Add(Item(T("Copy file path"), () => _ = Clipboard?.SetTextAsync(layer.Document.HeaderPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Remove"), () => RunLayerActionSafely(() => _view.RemoveLayer(layer))));
            return menu;
        }

        private ContextMenu BuildVectorContextMenu(VectorLayer layer)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item(T("Zoom to layer"), () => { if (layer.Extent() is { } e) _view.ZoomToWorld(e.MinX, e.MinY, e.MaxX, e.MaxY); }));
            var firstLine = layer.Document.Objects.OfType<VectorPolyline>().FirstOrDefault(l => l.Points.Count >= 2);
            if (layer.DesignData is { AcceptedSegments: > 0 })
                menu.Items.Add(Item(T("Longitudinal section…"), () => ShowLongitudinalSection(layer)));
            if (layer.Recipe is { Operation: "neutral-design" } design)
                menu.Items.Add(Item(T("Curves and switchbacks…"), async () => { if (await AskRoadCurveRecipeAsync(design) is { } road) await CreateRoadCurveAsync(road); }));
            if (layer.Recipe is { Operation: "road-curve" } curve)
                menu.Items.Add(Item(T("Longitudinal section…"), () => _ = RunRecipeAsync(curve, T("Fitting curves…"), r => ShowRoadSection(layer.Name, r))));
            if (firstLine != null)
                menu.Items.Add(Item(T("Profile along the first line"), () => { SetPathTool(PathTool.Profile); _view.SetPath(firstLine.Points.ToList()); }));
            if (firstLine != null)
                menu.Items.Add(Item(T("Buffer zone…"), () => _ = BufferAsync(layer)));
            if (ZoneGeometry.HasZones(layer.Document))
                menu.Items.Add(Item(T("Combine zones…"), () => _ = CombineZonesAsync(layer)));
            if (ZoneGeometry.HasZones(layer.Document))
                menu.Items.Add(Item(T("Zonal statistics of the active raster…"), () => _ = ZonalByLayerAsync(layer)));
            if (layer.Recipe != null)
                menu.Items.Add(Item(T("Parameters / recompute…"), () => _ = EditRecipeAsync(layer)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Save as .erv…"), () => _ = SaveVectorLayerAsync(layer)));
            menu.Items.Add(Item(T("Export GeoJSON…"), () => _ = ExportVectorAsync(layer, "geojson")));
            if (layer.Document.Objects.OfType<VectorPoint>().Any())
                menu.Items.Add(Item(T("Export points as CSV…"), () => _ = ExportVectorAsync(layer, "csv")));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Remove"), () => RunLayerActionSafely(() => _view.RemoveVectorLayer(layer))));
            return menu;
        }

        private static string LayerTip(string name, string? lineage, bool unsaved, bool streaming = false)
        {
            string tip = name;
            if (lineage != null) tip += "\n" + T("Made from:") + " " + lineage;
            if (unsaved) tip += "\n● " + T("In memory only — not saved yet");
            if (streaming) tip += "\n" + T("Large dataset, streamed from disk");
            return tip;
        }

        /// <summary>A vector layer's inline style row: a hex-colour swatch/box and a line-width stepper.</summary>
        private StackPanel BuildVectorStyleRow(VectorLayer layer)
        {
            var swatch = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(layer.Color), BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var hexBox = new TextBox { Text = FormatHex(layer.Color), Width = 76, VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, Watermark = "#RRGGBB" };
            void ApplyHex()
            {
                RunLayerActionSafely(() =>
                {
                    var color = Color.Parse(hexBox.Text ?? string.Empty);
                    _view.SetVectorLayerColor(layer, color);
                    swatch.Background = new SolidColorBrush(color);
                    hexBox.Text = FormatHex(color);
                });
            }
            hexBox.LostFocus += (_, _) => ApplyHex();
            hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyHex(); };

            var widthBox = new NumericUpDown
            {
                Value = (decimal)layer.LineWidth, Minimum = 0.5m, Maximum = 20m, Increment = 0.5m, FormatString = "0.#",
                Width = 100, HorizontalAlignment = HorizontalAlignment.Left,
            };
            ToolTip.SetTip(widthBox, T("Line width"));
            widthBox.ValueChanged += (_, e) =>
            {
                if (e.NewValue is decimal v) RunLayerActionSafely(() => _view.SetVectorLayerLineWidth(layer, (double)v));
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(swatch);
            row.Children.Add(hexBox);
            row.Children.Add(widthBox);
            return row;
        }

        private static string FormatHex(Color c) => string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");

        private enum LayerIcon { Up, Down, More, Recompute, Save }

        /// <summary>
        /// A small, flat icon button with a thin line icon (styled by the "icon" class in
        /// <see cref="AppStyles"/>: muted at rest, a soft wash and a stronger stroke on hover).
        /// The icon strokes with the button's current foreground, so it follows every state.
        /// </summary>
        private static Button IconButton(LayerIcon icon)
        {
            (string data, bool filled) = icon switch
            {
                LayerIcon.Up => ("M4.5,10 L8,6.5 L11.5,10", false),
                LayerIcon.Down => ("M4.5,6.5 L8,10 L11.5,6.5", false),
                LayerIcon.More => ("M8,3.2 m-1.25,0 a1.25,1.25 0 1,0 2.5,0 a1.25,1.25 0 1,0 -2.5,0 Z " +
                                   "M8,8 m-1.25,0 a1.25,1.25 0 1,0 2.5,0 a1.25,1.25 0 1,0 -2.5,0 Z " +
                                   "M8,12.8 m-1.25,0 a1.25,1.25 0 1,0 2.5,0 a1.25,1.25 0 1,0 -2.5,0 Z", true),
                LayerIcon.Recompute => ("M12.3,8.6 A4.4,4.4 0 1 1 10.9,4.6 M11.4,2.3 L11.1,5 L8.4,4.7", false),
                _ => ("M8,2.8 V9.8 M5,7 L8,10 L11,7 M3.8,12.9 H12.2", false),
            };
            var path = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Width = 16, Height = 16,
                StrokeThickness = filled ? 0 : 1.5,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var foreground = path.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty);
            path.Bind(filled ? Avalonia.Controls.Shapes.Shape.FillProperty : Avalonia.Controls.Shapes.Shape.StrokeProperty, foreground);

            var b = new Button
            {
                Content = path,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = RelativePoint.Center,
            };
            b.Classes.Add("icon");
            return b;
        }

        /// <summary>A layer's name behind its type icon, plus an arrow when it was derived from another layer.</summary>
        private static DockPanel LayerLabel(Geometry type, bool derived, TextBlock name)
        {
            var panel = new DockPanel { Margin = new Thickness(2, 0) };
            foreach (var icon in derived ? new[] { type, AppTheme.Icons.Derived } : new[] { type })
            {
                var shape = AppTheme.Icon(icon, stroke: 1.2);
                shape.Opacity = 0.7;
                shape.Margin = new Thickness(0, 0, 5, 0);
                panel.Children.Add(shape);
            }
            panel.Children.Add(name);
            return panel;
        }

        /// <summary>Wraps one layer's row controls in a rounded card; the active raster layer gets an accent border and tint, every card a hover tint.</summary>
        private Border BuildLayerCard(object layer, Control visBox, Control name, Func<ContextMenu> buildMenu, bool isActive, Control styleRow)
        {
            Button Move(LayerIcon icon, bool enabled, Action<object> move)
            {
                var button = IconButton(icon);
                button.IsEnabled = enabled;
                button.Click += (_, _) => RunLayerActionSafely(() => move(layer));
                return button;
            }
            var menuBtn = IconButton(LayerIcon.More);
            // Avalonia only opens a ContextMenu on the control it is attached to, so the ⋮ button
            // and the card's right-click each get their own instance of the same menu.
            var buttonMenu = buildMenu();
            menuBtn.ContextMenu = buttonMenu;
            menuBtn.Click += (_, _) => buttonMenu.Open(menuBtn);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 2 };
            foreach (var control in new[] { visBox, name, Move(LayerIcon.Up, _view.CanMoveLayerUp(layer), _view.MoveLayerUp),
                         Move(LayerIcon.Down, _view.CanMoveLayerDown(layer), _view.MoveLayerDown), menuBtn })
            {
                Grid.SetColumn(control, row.Children.Count);
                row.Children.Add(control);
            }

            // Colours come from the "layerCard" / "active" styles (hover included), not local values.
            var card = new Border
            {
                Child = new StackPanel { Children = { row, styleRow } },
                ContextMenu = buildMenu(),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 5, 4, 5),
                Margin = new Thickness(0, 2),
            };
            card.Classes.Add("layerCard");
            if (isActive) card.Classes.Add("active");
            return card;
        }

        // ---- vector export --------------------------------------------------------------

        private async Task ExportVectorAsync(VectorLayer layer, string format)
        {
            bool csv = format == "csv";
            var path = await Dialogs.SavePathAsync(this, csv ? T("Export points as CSV") : T("Export GeoJSON"), SafeFileName(layer.Name) + (csv ? ".csv" : ".geojson"), csv ? FileTypes.Only(FileTypes.Csv) : FileTypes.Only(FileTypes.GeoJson));
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (csv) File.WriteAllText(path!, CsvPointFormat.Write(layer.Document.Objects.OfType<VectorPoint>()));
                else GeoJsonFormat.WriteFile(path!, layer.Document.Objects);
                Flash(L.F("Exported: {0}", Path.GetFileName(path)));
            }
            catch (Exception ex) { await MessageAsync(T("Export failed"), ex.Message); }
        }

        // ---- command palette --------------------------------------------------------------

        private async Task ShowCommandPaletteAsync()
        {
            var commands = new List<(string Path, string Keys, Action Run)>();
            void Walk(Cmd cmd, string prefix)
            {
                string name = MenuText(cmd.Header);
                string path = prefix.Length == 0 ? name : prefix + " ▸ " + name;
                string keys = cmd.PlatformGesture is { } g ? Shortcuts.Text(g) : cmd.ToolKey is Key k ? Shortcuts.KeyText(k) : "";
                if (cmd.Run != null) commands.Add((path, keys, cmd.Run));
                foreach (var child in cmd.Children) if (child != null) Walk(child, path);
            }
            foreach (var top in BuildMenuModel()) Walk(top, "");
            var settings = new Cmd("Settings").Add(
                new Cmd("Appearance").Add(
                    new Cmd("System", () => SetThemeMode(ThemeMode.System)),
                    new Cmd("Light", () => SetThemeMode(ThemeMode.Light)),
                    new Cmd("Dark", () => SetThemeMode(ThemeMode.Dark))));
            if (OperatingSystem.IsMacOS()) settings.Add(new Cmd("Settings…", () => _ = ShowSettingsAsync())); // in the application menu there
            Walk(settings, "");

            var box = new TextBox { Watermark = T("Type a command… (e.g. contour, bézier, undo)") };
            var list = new ListBox { Height = 340, Background = Avalonia.Media.Brushes.Transparent };
            AppStyles.UseSoftSelectionBrushes(list);
            list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<(string Path, string Keys, Action Run)>((c, _) =>
            {
                // Right margin keeps the shortcut clear of the overlay scrollbar.
                var row = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
                var keys = new TextBlock
                {
                    Text = c.Keys,
                    Foreground = AppTheme.TextSecondary,
                    FontSize = AppTheme.FontCaption,
                    FontFeatures = AppTheme.TabularDigits,
                    Margin = new Thickness(12, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(keys, Dock.Right);
                row.Children.Add(keys);
                row.Children.Add(new TextBlock { Text = c.Path, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                return row;
            });
            var empty = Dialogs.Hint(T("No matching command."));
            var window = Dialogs.CreateWindow(T("Command palette"), 560);

            List<(string Path, string Keys, Action Run)> shown = commands;
            void Filter()
            {
                var words = Fold(box.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                shown = commands.Where(c => words.All(w => Fold(c.Path).Contains(w, StringComparison.Ordinal))).ToList();
                list.ItemsSource = shown;
                if (shown.Count > 0) list.SelectedIndex = 0;
                empty.IsVisible = shown.Count == 0;
            }
            void Run()
            {
                int i = list.SelectedIndex;
                if (i < 0 || i >= shown.Count) return;
                var action = shown[i].Run;
                window.Close();
                Dispatcher.UIThread.Post(() => { action(); RefreshMenuChecks(); });
            }
            box.TextChanged += (_, _) => Filter();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Down && list.ItemCount > 0) { list.SelectedIndex = Math.Min(list.ItemCount - 1, list.SelectedIndex + 1); e.Handled = true; }
                else if (e.Key == Key.Up && list.ItemCount > 0) { list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1); e.Handled = true; }
                else if (e.Key == Key.Enter) { Run(); e.Handled = true; }
                else if (e.Key == Key.Escape) window.Close();
            };
            list.DoubleTapped += (_, _) => Run();
            list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Run(); else if (e.Key == Key.Escape) window.Close(); };

            window.Content = new StackPanel { Margin = new Thickness(16), Spacing = 8, Children = { box, empty, list } };
            window.Opened += (_, _) => box.Focus();
            Filter();
            await window.ShowDialog(this);
        }

        /// <summary>Lower-case, accent-free text for forgiving matching ("bezier" finds "Bézier", "szintvonal" finds "Szintvonal").</summary>
        private static string Fold(string s)
        {
            var normalized = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char ch in normalized)
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
            return sb.ToString();
        }

        // ---- interactive histogram ---------------------------------------------------------

        /// <summary>
        /// Histogram of the active layer (log scale, bars in the palette's colours) with two draggable
        /// handles for the stretch minimum and maximum.
        /// </summary>
        private sealed class HistogramStretchControl : Control
        {
            private long[] _bins = Array.Empty<long>();
            private double _dataMin, _dataMax;
            private RasterColorizer? _colorizer;
            private int _drag; // 0 none, 1 min, 2 max

            public event Action<double, double>? RangeChanged;

            public HistogramStretchControl() { ClipToBounds = true; Cursor = new Cursor(StandardCursorType.SizeWestEast); }

            public void SetData(Raster? raster, RasterColorizer? colorizer)
            {
                _colorizer = colorizer;
                _bins = Array.Empty<long>();
                if (raster != null)
                {
                    var stats = raster.Statistics;
                    _dataMin = stats.Minimum; _dataMax = stats.Maximum;
                    // Extend the axis to include the current stretch, so handles outside the data stay grabbable.
                    if (colorizer != null) { _dataMin = Math.Min(_dataMin, colorizer.Minimum); _dataMax = Math.Max(_dataMax, colorizer.Maximum); }
                    if (!(_dataMax > _dataMin)) _dataMax = _dataMin + 1;
                    const int n = 96;
                    _bins = new long[n];
                    double range = _dataMax - _dataMin;
                    var samples = raster.Samples;
                    int step = Math.Max(1, samples.Length / 2_000_000); // sample very large rasters
                    for (int i = 0; i < samples.Length; i += step)
                    {
                        float v = samples[i];
                        if (raster.IsNoData(v)) continue;
                        _bins[Math.Clamp((int)((v - _dataMin) / range * n), 0, n - 1)]++;
                    }
                }
                InvalidateVisual();
            }

            public void SetColorizer(RasterColorizer? colorizer) { _colorizer = colorizer; InvalidateVisual(); }

            private double X(double v) => (v - _dataMin) / (_dataMax - _dataMin) * Bounds.Width;
            private double V(double x) => _dataMin + Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1) * (_dataMax - _dataMin);

            public override void Render(DrawingContext context)
            {
                double w = Bounds.Width, h = Bounds.Height;
                context.FillRectangle(AppTheme.BarBackground, new Rect(0, 0, w, h));
                if (_bins.Length == 0 || w <= 0) return;
                long max = _bins.Max();
                double bw = w / _bins.Length;
                for (int i = 0; i < _bins.Length; i++)
                {
                    if (_bins[i] == 0) continue;
                    double bh = Math.Log(1 + _bins[i]) / Math.Log(1 + Math.Max(1, max)) * (h - 14);
                    double value = _dataMin + (i + 0.5) / _bins.Length * (_dataMax - _dataMin);
                    IBrush brush = AppTheme.Accent;
                    if (_colorizer != null)
                    {
                        var c = _colorizer.Map(value);
                        brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                    }
                    context.FillRectangle(brush, new Rect(i * bw, h - 12 - bh, Math.Max(1, bw - 0.5), bh));
                }
                if (_colorizer == null) return;
                double x0 = X(_colorizer.Minimum), x1 = X(_colorizer.Maximum);
                var shade = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
                if (x0 > 0) context.FillRectangle(shade, new Rect(0, 0, x0, h - 12));
                if (x1 < w) context.FillRectangle(shade, new Rect(x1, 0, w - x1, h - 12));
                var pen = new Pen(Brushes.White, 2);
                foreach (double x in new[] { x0, x1 })
                {
                    context.DrawLine(pen, new Point(x, 0), new Point(x, h - 12));
                    var tri = new StreamGeometry();
                    using (var gc = tri.Open())
                    {
                        gc.BeginFigure(new Point(x, h - 12), true);
                        gc.LineTo(new Point(x - 6, h));
                        gc.LineTo(new Point(x + 6, h));
                        gc.EndFigure(true);
                    }
                    context.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1), tri);
                }
            }

            protected override void OnPointerPressed(PointerPressedEventArgs e)
            {
                base.OnPointerPressed(e);
                if (_colorizer == null || !IsEnabled) return;
                double x = e.GetPosition(this).X;
                _drag = Math.Abs(x - X(_colorizer.Minimum)) <= Math.Abs(x - X(_colorizer.Maximum)) ? 1 : 2;
                e.Pointer.Capture(this);
                Move(x);
            }

            protected override void OnPointerMoved(PointerEventArgs e)
            {
                base.OnPointerMoved(e);
                if (_drag != 0) Move(e.GetPosition(this).X);
            }

            protected override void OnPointerReleased(PointerReleasedEventArgs e)
            {
                base.OnPointerReleased(e);
                _drag = 0;
                e.Pointer.Capture(null);
            }

            private void Move(double x)
            {
                if (_colorizer == null) return;
                double v = V(x);
                double min = _colorizer.Minimum, max = _colorizer.Maximum;
                double eps = (_dataMax - _dataMin) / 1000;
                if (_drag == 1) min = Math.Min(v, max - eps); else max = Math.Max(v, min + eps);
                RangeChanged?.Invoke(min, max);
                InvalidateVisual();
            }
        }
    }
}
