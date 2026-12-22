using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RasterField.ErMapper;
using RasterField.Gdal;
using RasterField.Rasters;
using RasterField.Rendering;
using RasterField.Vectors;
using static RasterField.L;

namespace RasterField
{
    /// <summary>
    /// Cross-platform host window: menu, palette / stretch controls and a live legend on the
    /// right, a status bar with the world coordinate and sampled value under the pointer, and
    /// the <see cref="RasterView"/> filling the rest. Reads and writes ERS/BIL and GeoTIFF.
    /// </summary>
    public sealed partial class MainWindow : Window, IDisposable
    {
        private readonly RasterView _view = new RasterView();
        private readonly LegendControl _legend = new LegendControl { Width = 150 };
        private readonly PaletteLibrary _palettes;

        // Items are the stable English palette names (saved in settings/projects); shown translated.
        private readonly ComboBox _paletteBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        private readonly CheckBox _reverseBox = new CheckBox { Content = T("Reverse palette") };
        private readonly ComboBox _stretchBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly ComboBox _modeBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly NumericUpDown _minBox = new NumericUpDown { FormatString = "0.###", Increment = 1, ShowButtonSpinner = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly NumericUpDown _maxBox = new NumericUpDown { FormatString = "0.###", Increment = 1, ShowButtonSpinner = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly Slider _gammaSlider = new Slider { Minimum = 0.1, Maximum = 3.0, Value = 1.0, TickFrequency = 0.1 };
        private readonly ComboBox _outTypeBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly ComboBox _outOrderBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };

        private readonly TextBlock _coordText = new TextBlock { MinWidth = 260 };
        private readonly TextBlock _cellText = new TextBlock { MinWidth = 150 };
        private readonly TextBlock _valueText = new TextBlock { MinWidth = 170 };
        private readonly TextBlock _scaleText = new TextBlock { MinWidth = 190 };
        private readonly TextBlock _infoText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };

        /// <summary>A tool's floating bar over the map, outlined in the tool's own colour.</summary>
        private static Border ToolBar(Color line) => new Border
        {
            Classes = { "floating" },
            BorderBrush = new SolidColorBrush(line),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(12),
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsVisible = false,
        };

        private readonly Border _clipBar = ToolBar(Color.FromRgb(255, 210, 0));
        private readonly TextBlock _clipTitleText = new TextBlock { Text = T("Clip tool"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _clipInfoText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly Button _clipCropBtn = new Button { Content = T("Crop → new layer"), IsEnabled = false };

        private readonly Border _pathBar = ToolBar(Color.FromRgb(80, 200, 255));
        private readonly TextBlock _pathTitleText = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _pathInfoText = new TextBlock { TextWrapping = TextWrapping.Wrap };

        private readonly ComboBox _bandBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly Border _bandGroup = new Border(); // wraps the band header+box; hidden for single-band datasets
        private readonly CheckBox _rgbCompositeBox = new CheckBox { Content = T("True colour (RGB composite)") };
        private readonly StackPanel _layersPanel = new StackPanel { Spacing = 2 };

        private readonly TextBlock _busyText = new TextBlock
        {
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly Border _busyOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            IsVisible = false,
            IsHitTestVisible = true,
        };
        private readonly ProgressBar _busyProgress = new ProgressBar { Height = 3, MinHeight = 3 };
        private readonly Button _busyCancelButton = new Button
        {
            Content = T("Cancel"),
            HorizontalAlignment = HorizontalAlignment.Center,
            MinWidth = 92,
            IsVisible = false,
        };
        private CancellationTokenSource? _busyCancellation;
        private bool _isBusy;

        private readonly AppSettings _settings = AppSettings.Load();
        private MenuItem? _recentMenu;

        private bool _syncing;
        private Avalonia.Controls.NativeMenu? _nativeRecentMenu;
        private Border? _sidePanelBorder;
        private DockPanel? _statusBarHost;

        public MainWindow()
        {
            Title = T("RasterField — raster analysis");
            Width = 1180;
            Height = 720;
            MinWidth = 900;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://RasterField/Assets/RasterField-256.png")));

            // A native-feeling backdrop where the platform offers one (Windows 11's Mica, macOS's
            // vibrancy) — Avalonia tries each in order and silently falls back to a plain
            // background wherever none apply, so one shared hint list is safe cross-platform.
            TransparencyLevelHint = new[]
            {
                WindowTransparencyLevel.Mica,
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur,
                WindowTransparencyLevel.None,
            };

            if (OperatingSystem.IsMacOS())
            {
                // The menus live in the system menu bar on macOS (see BuildNativeMenu). The client
                // area extends under the title bar, and BuildTitleBar draws a unified bar there —
                // traffic lights, title, search — like native Mac apps.
                ExtendClientAreaToDecorationsHint = true;
                ExtendClientAreaTitleBarHeightHint = MacTitleBarHeight;
                ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.PreferSystemChrome;
            }

            _palettes = PaletteLibrary.CreateDefault(PaletteStorage.BundledPaletteDirectory());
            _palettes.AddPalFiles(PaletteStorage.UserPaletteDirectory());
            LoadImageStripPalettes();
            foreach (var legacy in PaletteStorage.BundledLegacyNames) _palettes.AddAlias(legacy.Key, legacy.Value);

            Content = BuildLayout();
            if (OperatingSystem.IsMacOS())
                App.SetNativeMenuItems(this, BuildNativeMenu());
            PopulateControls();
            WireEvents();
            SetControlsEnabled(false);
            RebuildLayersPanel();
            RebuildRecentMenu();
            ApplyWindowSettings();
            ApplyTheme();
            Application.Current!.ActualThemeVariantChanged += (_, _) => ApplyTheme();

            KeyDown += OnWindowKeyDown;
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DropEvent, OnDrop);
            AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects =
                e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);
            Closing += OnWindowClosing;
            UpdateTitle();
            Closed += (_, _) => Dispose();
        }

        /// <summary>
        /// Re-applies <see cref="AppTheme"/>'s current colours to every piece of chrome that
        /// isn't already following the platform theme automatically (FluentTheme handles the
        /// built-in controls' own look; this covers the app's own custom-drawn/coloured pieces).
        /// Called once at startup and again whenever the effective theme changes — system-follow
        /// switching live, or the user picking a different one from *View ▸ Theme*.
        /// </summary>
        private void ApplyTheme()
        {
            Background = AppTheme.WindowBackground;
            ApplyTitleBarTheme();
            foreach (var panel in new[] { _sidePanelBorder, _leftPanelBorder })
            {
                if (panel == null) continue;
                panel.Background = AppTheme.PanelBackground;
                panel.BorderBrush = AppTheme.Border;
            }
            if (_statusBarHost != null) _statusBarHost.Background = AppTheme.PanelBackground;
            foreach (var t in new[] { _coordText, _cellText, _valueText, _scaleText, _infoText }) t.Foreground = AppTheme.TextSecondary;
            _clipTitleText.Foreground = AppTheme.Accent;
            _clipInfoText.Foreground = AppTheme.TextPrimary;
            _pathTitleText.Foreground = AppTheme.Accent;
            _pathInfoText.Foreground = AppTheme.TextPrimary;
            _busyOverlay.Background = AppTheme.OverlayScrim;
            _view.Background = AppTheme.CanvasBackground;
            foreach (var drawn in new Control[] { _view, _legend, _histogram, _profileChart, _designChart }) drawn.InvalidateVisual();
            RebuildLayersPanel(); // the active-layer row highlight is theme-aware too
        }

        private void SetThemeMode(ThemeMode mode)
        {
            _settings.Theme = mode;
            _settings.Save();
            Application.Current!.RequestedThemeVariant = mode.ToVariant();
        }

        /// <summary>Releases background analysis work, rendered bitmaps and streaming readers.</summary>
        public void Dispose()
        {
            StopContinuousDesign();
            _designCts?.Cancel();
            _designCts?.Dispose();
            _designGeneration++;
            _busyCancellation?.Cancel();
            _busyCancellation = null;
            _profileGeneration++;
            _neutralCts?.Cancel();
            _neutralCts?.Dispose();
            _neutralCts = null;
            _profileCts?.Cancel();
            _profileCts?.Dispose();
            _profileCts = null;
            _zoneGeneration++;
            _zoneCts?.Cancel();
            _zoneCts?.Dispose();
            _zoneCts = null;
            _view.Dispose();
        }

        // ---- app settings (recent files, window geometry, last palette/stretch) -----

        private void ApplyWindowSettings()
        {
            if (_settings.WindowWidth is > 0 && _settings.WindowHeight is > 0)
            {
                Width = _settings.WindowWidth.Value;
                Height = _settings.WindowHeight.Value;
            }
            if (_settings.WindowX.HasValue && _settings.WindowY.HasValue)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint((int)_settings.WindowX.Value, (int)_settings.WindowY.Value);
            }
            if (_settings.WindowMaximized) WindowState = WindowState.Maximized;

            _syncing = true;
            if (_palettes.Resolve(_settings.LastPaletteName) is { } lastPalette)
                _paletteBox.SelectedItem = lastPalette;
            _reverseBox.IsChecked = _settings.LastPaletteReversed;
            if (_settings.LastStretchIndex >= 0 && _settings.LastStretchIndex < 4)
                _stretchBox.SelectedIndex = _settings.LastStretchIndex;
            _syncing = false;
        }

        private void SaveWindowSettings()
        {
            _settings.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal)
            {
                _settings.WindowWidth = Width;
                _settings.WindowHeight = Height;
            }
            _settings.WindowX = Position.X;
            _settings.WindowY = Position.Y;
            _settings.LastPaletteName = _paletteBox.SelectedItem as string;
            _settings.LastPaletteReversed = _reverseBox.IsChecked == true;
            _settings.LastStretchIndex = _stretchBox.SelectedIndex;
            _settings.Save();
        }

        private void RebuildRecentMenu()
        {
            RebuildEmptyStateRecent();
            if (_recentMenu != null)
            {
                _recentMenu.Items.Clear();
                if (_settings.RecentFiles.Count == 0)
                {
                    _recentMenu.Items.Add(new MenuItem { Header = T("(no recent files)"), IsEnabled = false });
                }
                else
                {
                    foreach (string path in _settings.RecentFiles)
                    {
                        var item = new MenuItem { Header = path };
                        item.Click += (_, _) => OpenRecent(path);
                        _recentMenu.Items.Add(item);
                    }
                    _recentMenu.Items.Add(new Separator());
                    var clear = new MenuItem { Header = T("Clear recent files") };
                    clear.Click += (_, _) => { _settings.RecentFiles.Clear(); RebuildRecentMenu(); };
                    _recentMenu.Items.Add(clear);
                }
            }

            if (_nativeRecentMenu != null)
            {
                _nativeRecentMenu.Items.Clear();
                if (_settings.RecentFiles.Count == 0)
                {
                    _nativeRecentMenu.Items.Add(new Avalonia.Controls.NativeMenuItem(T("(no recent files)")) { IsEnabled = false });
                }
                else
                {
                    foreach (string path in _settings.RecentFiles)
                    {
                        var item = new Avalonia.Controls.NativeMenuItem(path);
                        item.Click += (_, _) => OpenRecent(path);
                        _nativeRecentMenu.Items.Add(item);
                    }
                    _nativeRecentMenu.Items.Add(new Avalonia.Controls.NativeMenuItemSeparator());
                    var clear = new Avalonia.Controls.NativeMenuItem(T("Clear recent files"));
                    clear.Click += (_, _) => { _settings.RecentFiles.Clear(); RebuildRecentMenu(); };
                    _nativeRecentMenu.Items.Add(clear);
                }
            }
        }

        // ---- layout -----------------------------------------------------------------

        private DockPanel BuildStatusBar()
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 20,
                Margin = new Thickness(12, 4),
            };
            foreach (var t in new[] { _scaleText, _coordText, _cellText, _valueText })
            {
                t.FontSize = AppTheme.FontCaption;
                t.FontFeatures = AppTheme.TabularDigits; // tabular digits: the readout does not jitter
                panel.Children.Add(t);
            }
            _coordText.MinWidth = 230; _cellText.MinWidth = 110; _valueText.MinWidth = 130; _scaleText.MinWidth = 170;

            var host = new DockPanel();
            DockPanel.SetDock(panel, Dock.Left);
            host.Children.Add(panel);
            _infoText.Margin = new Thickness(12, 4);
            _infoText.FontSize = AppTheme.FontCaption;
            host.Children.Add(_infoText);
            return host;
        }

        /// <summary>The floating toolbar shown over the raster while the clip tool is active.</summary>
        private Border BuildClipBar()
        {
            var cancelBtn = new Button { Content = T("Cancel") };
            cancelBtn.Click += (_, _) => SetClipToolActive(false);
            _clipCropBtn.Click += async (_, _) => await CropSelectionAsync();

            _clipBar.Child = ToolBarContent(_clipTitleText, _clipInfoText, _clipCropBtn, cancelBtn);
            return _clipBar;
        }

        private void SetClipToolActive(bool active)
        {
            _view.SelectionMode = active;
            _clipBar.IsVisible = active;
            if (active) { SetPathTool(PathTool.None); _view.IdentifyMode = false; Flash(_layerInfo); }
            UpdateClipPanel();
            RefreshMenuChecks();
        }

        /// <summary>The dimming overlay + centred message shown while a heavy computation runs.</summary>
        private Border BuildBusyOverlay()
        {
            _busyCancelButton.Click += (_, _) => CancelBusyOperation();
            _busyOverlay.Child = new Border
            {
                Classes = { "floating" },
                Padding = new Thickness(24, 18),
                MinWidth = 260,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Spacing = 14,
                    Children = { _busyText, _busyProgress, _busyCancelButton },
                },
            };
            return _busyOverlay;
        }

        /// <summary>
        /// Toggles the busy overlay and disables the application shell so no second operation can
        /// start while an in-flight one is reading its state. The overlay remains enabled and can
        /// therefore offer cancellation for operations that accept a token.
        /// </summary>
        private void SetBusy(bool busy, string? message = null, CancellationTokenSource? cancellation = null)
        {
            _isBusy = busy;
            _busyCancellation = busy ? cancellation : null;
            _busyText.Text = message ?? T("Working…");
            _busyCancelButton.IsVisible = busy && cancellation != null;
            _busyCancelButton.IsEnabled = busy && cancellation is { IsCancellationRequested: false };
            _busyProgress.IsIndeterminate = busy; // an animation left running would keep redrawing the window
            _busyOverlay.IsVisible = busy;
            if (_mainShell != null) _mainShell.IsEnabled = !busy;
        }

        /// <summary>
        /// Computes off the UI thread under the busy overlay, then hands the result to <paramref name="done"/>
        /// with the overlay gone. An exception in either step ends in a dialog titled <paramref name="failedTitle"/>;
        /// the overlay offers Cancel when there is a <paramref name="cancelledText"/> to show for it.
        /// </summary>
        private Task RunBusyAsync<TResult>(string busyText, string failedTitle, string? cancelledText,
            Func<CancellationToken, TResult> compute, Action<TResult> done) =>
            RunBusyAsync(busyText, failedTitle, cancelledText, token => Task.Run(() => compute(token), token),
                result => { done(result); return Task.CompletedTask; });

        private async Task RunBusyAsync<TResult>(string busyText, string failedTitle, string? cancelledText,
            Func<CancellationToken, Task<TResult>> compute, Func<TResult, Task> done, bool cancellable = true)
        {
            using var cancellation = cancellable && cancelledText != null ? new CancellationTokenSource() : null;
            SetBusy(true, busyText, cancellation);
            try
            {
                TResult result = await compute(cancellation?.Token ?? CancellationToken.None);
                SetBusy(false);
                await done(result);
            }
            catch (OperationCanceledException) when (cancelledText != null) { SetBusy(false); Flash(cancelledText); }
            catch (Exception ex) { SetBusy(false); await MessageAsync(failedTitle, ex.Message); }
        }

        private void CancelBusyOperation()
        {
            if (_busyCancellation is not { IsCancellationRequested: false } cancellation) return;
            cancellation.Cancel();
            _busyText.Text = T("Cancelling…");
            _busyCancelButton.IsEnabled = false;
        }

        private void UpdateClipPanel()
        {
            var rect = _view.CurrentSelection;
            if (rect == null)
            {
                _clipInfoText.Text = T("drag a rectangle on the raster to mark the area to keep");
                _clipCropBtn.IsEnabled = false;
                return;
            }

            _clipCropBtn.IsEnabled = true;
            string text = $"{rect.Value.Width} × {rect.Value.Height} px";
            if (_view.Document != null)
            {
                var (cellX, cellY) = _view.Document.GeoReference.CellSize;
                string unit = _view.Document.Header.CoordinateSpace.EffectiveUnits;
                text += L.F("  ({0:0.##} × {1:0.##} {2}) — drag the handles to adjust", cellX * rect.Value.Width, cellY * rect.Value.Height, L.UnitName(unit));
            }
            _clipInfoText.Text = text;
        }

        private async Task CropSelectionAsync()
        {
            var rect = _view.CurrentSelection;
            if (rect == null || _view.Document == null) return;
            var doc = _view.Document;

            await RunBusyAsync(T("Cropping…"), T("Clip failed"), null, _ => doc.Clip(rect.Value.X, rect.Value.Y, rect.Value.Width, rect.Value.Height), clip =>
            {
                AddComputedLayer(clip, "_clip", "Clip");
                SetClipToolActive(false);
            });
        }

        // ---- populate & wire -------------------------------------------------------

        private void PopulateControls()
        {
            _syncing = true;

            _paletteBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((name, _) => PaletteRow(name));
            _paletteBox.ItemsSource = _palettes.Names.ToList();
            _paletteBox.SelectedItem = _palettes.Names.Contains("Elevation") ? "Elevation" : _palettes.Names.FirstOrDefault();

            _stretchBox.ItemsSource = new[] { T("Full min / max"), T("Mean ± 2σ"), T("2 – 98 %"), T("Manual") };
            _stretchBox.SelectedIndex = 2;

            _modeBox.ItemsSource = new[] { T("Continuous"), T("Discrete (8)"), T("Discrete (16)"), T("Nearest") };
            _modeBox.SelectedIndex = 0;

            _outTypeBox.ItemsSource = new[]
            {
                T("Keep current"),
                "IEEE4ByteReal", "IEEE8ByteReal",
                "Unsigned8BitInteger", "Signed16BitInteger", "Unsigned16BitInteger", "Signed32BitInteger",
            };
            _outTypeBox.SelectedIndex = 0;

            _outOrderBox.ItemsSource = new[] { T("Keep current"), T("LSBFirst (little-endian)"), T("MSBFirst (big-endian)") };
            _outOrderBox.SelectedIndex = 0;

            _syncing = false;
        }

        private void WireEvents()
        {
            _view.PointerReadout += (_, r) => UpdateStatus(r);
            // Wrapped: an exception here (e.g. while refreshing the info/legend panel for the
            // newly-active layer) must never silently swallow the rest of the event chain — it
            // used to abort before LayersChanged could fire, leaving the layer panel's active
            // highlight visibly stuck on the old layer even though the switch had happened.
            _view.RasterLoaded += (_, _) => RunLayerActionSafely(OnRasterLoaded);
            _view.RasterLoaded += (_, _) => UpdateTitleBarText();
            _view.LayersChanged += (_, _) => UpdateTitleBarText();
            // Deferred: rebuilding the panel synchronously, from inside the very button Click
            // that triggered it, tears down and replaces that button mid-click. Posting it lets
            // the click finish first.
            _view.LayersChanged += (_, _) => QueueRebuildLayersPanel();
            _view.ViewChanged += (_, _) => UpdateScaleText();
            _view.SelectionChanged += (_, _) => UpdateClipPanel();
            _view.PathChanged += (_, _) => OnPathChanged();
            _view.PathFinished += (_, _) => OnPathChanged();
            _view.ComparisonChanged += (_, _) => RefreshMenuChecks();
            _view.HistoryChanged += (_, _) => RefreshMenuChecks();
            _view.IdentifyRequested += OnIdentifyRequested;
            _view.NeutralStartRequested += async (_, e) =>
            {
                var (x, y) = SnapToFinishedLine(e.WorldX, e.WorldY);
                await DispatchNeutralPointAsync(x, y);
            };

            _bandBox.SelectionChanged += (_, _) => { if (!_syncing) _view.SetActiveBand(_bandBox.SelectedIndex); };
            _rgbCompositeBox.IsCheckedChanged += (_, _) => { if (!_syncing) _view.ShowRgbComposite = _rgbCompositeBox.IsChecked == true; };
            _paletteBox.SelectionChanged += (_, _) => ApplyPalette();
            _reverseBox.IsCheckedChanged += (_, _) => ApplyPalette();
            _modeBox.SelectionChanged += (_, _) => ApplyMode();
            _stretchBox.SelectionChanged += (_, _) => ApplyStretch();
            _gammaSlider.PropertyChanged += (_, e) =>
            {
                if (!_syncing && e.Property == RangeBase.ValueProperty)
                {
                    _view.SetGamma(_gammaSlider.Value);
                    _legend.SetColorizer(_view.Colorizer, UnitLabel());
                }
            };
            _minBox.ValueChanged += (_, _) => ApplyManualRange();
            _maxBox.ValueChanged += (_, _) => ApplyManualRange();
        }

        // ---- open ----------------------------------------------------------------

        /// <summary>
        /// Opens files however they arrive — command line, drag and drop, the Finder / Dock on
        /// macOS: a project replaces the session (after the unsaved-layer check); a raster opens
        /// as the base layer when nothing is loaded and is added on top otherwise; vector files
        /// (.erv, GeoJSON, CSV points) are added as layers. Unsupported files are skipped.
        /// </summary>
        public async Task OpenPathsAsync(IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                try
                {
                    if (IsProjectFile(path))
                    {
                        if (await ConfirmDiscardAsync(T("Open project"))) await LoadProjectAsync(path);
                        return;
                    }
                    if (IsVectorFile(path)) AddVectorFromFile(path);
                    else if (IsRasterFile(path))
                    {
                        if (_view.DrawOrder.Count == 0) _view.LoadRaster(path, CurrentPalette());
                        else _view.AddLayerFromPath(path, CurrentPalette());
                    }
                    else continue;
                    RememberOpened(path);
                }
                catch (Exception ex) { await MessageAsync(T("Could not open"), $"{Path.GetFileName(path)}: {ex.Message}"); }
            }
        }

        /// <summary>File ▸ Open recent: a project or raster replaces the session (like File ▸ Open), a vector file is added.</summary>
        private async void OpenRecent(string path)
        {
            try
            {
                if (IsProjectFile(path)) { if (await ConfirmDiscardAsync(T("Open project"))) await LoadProjectAsync(path); }
                else if (IsVectorFile(path)) { AddVectorFromFile(path); RememberOpened(path); }
                else OpenDataset(path);
            }
            catch (Exception ex) { await MessageAsync(T("Could not open"), ex.Message); }
        }

        /// <summary>Opens a raster as the only layer (File ▸ Open raster).</summary>
        private async void OpenDataset(string path)
        {
            try
            {
                _view.LoadRaster(path, CurrentPalette());
                RememberOpened(path);
            }
            catch (Exception ex) { await MessageAsync(T("Could not open dataset"), ex.Message); }
        }

        /// <summary>Puts a file at the top of Open recent and remembers its folder for the next file dialog.</summary>
        private void RememberOpened(string path)
        {
            string full = Path.GetFullPath(path);
            _settings.AddRecentFile(full);
            _settings.LastOpenDirectory = Path.GetDirectoryName(full);
            _settings.Save();
            RebuildRecentMenu();
        }

        /// <summary>The folder file dialogs start in: the last one a file was opened from, when it still exists.</summary>
        private async Task<IStorageFolder?> StartFolderAsync() =>
            _settings.LastOpenDirectory != null && Directory.Exists(_settings.LastOpenDirectory)
                ? await StorageProvider.TryGetFolderFromPathAsync(_settings.LastOpenDirectory)
                : null;

        /// <summary>The platform's Open panel; the local paths chosen (none when cancelled).</summary>
        private async Task<List<string>> PickFilesAsync(string title, IReadOnlyList<FilePickerFileType> types, bool multiple = false) =>
            LocalPaths(await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = multiple,
                SuggestedStartLocation = await StartFolderAsync(),
                FileTypeFilter = types,
            }));

        internal static List<string> LocalPaths(IEnumerable<IStorageItem>? items) =>
            (items ?? Enumerable.Empty<IStorageItem>()).Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => p.Length > 0).ToList();

        private async Task OpenDialogAsync()
        {
            foreach (string path in await PickFilesAsync(T("Open raster dataset"), FileTypes.OpenRaster)) OpenDataset(path);
        }

        private async void OnDrop(object? sender, DragEventArgs e) =>
            await OpenPathsAsync(LocalPaths(e.Data.GetFiles()));

        // ---- layers --------------------------------------------------------------

        private async Task AddLayerDialogAsync()
        {
            foreach (string path in await PickFilesAsync(T("Add layer(s) — raster (.ers, .tif, .tiff) or vector (.erv, .geojson, .csv)"), FileTypes.OpenLayer, multiple: true))
            {
                try
                {
                    if (IsVectorFile(path)) AddVectorFromFile(path);
                    else _view.AddLayerFromPath(path, CurrentPalette());
                    RememberOpened(path);
                }
                catch (Exception ex) { await MessageAsync(T("Add layer failed"), $"{Path.GetFileName(path)}: {ex.Message}"); }
            }
        }

        private bool _layersPanelRebuildQueued;

        /// <summary>
        /// Defers the actual rebuild to the next UI-thread dispatch instead of running it
        /// synchronously inside whatever raised <see cref="RasterView.LayersChanged"/> — which,
        /// for a layer-panel button, is that very button's own Click handler. Rebuilding the
        /// panel there tears down and replaces that button (and every other row control) while
        /// it is still mid-click, which is timing that should never be relied on to "just work".
        /// Coalesces bursts of the event into a single rebuild.
        /// </summary>
        private void QueueRebuildLayersPanel()
        {
            if (_layersPanelRebuildQueued) return;
            _layersPanelRebuildQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _layersPanelRebuildQueued = false;
                RebuildLayersPanel();
            });
        }

        /// <summary>
        /// Runs a layer-panel action and surfaces any exception via a dialog instead of letting
        /// it vanish inside an event handler — the layer panel's buttons previously failed
        /// silently on some environments, and a swallowed exception looks identical to "nothing
        /// happened" from the user's side. If this ever fires again, the dialog's message is the
        /// actual root cause.
        /// </summary>
        private void RunLayerActionSafely(Action action)
        {
            try { action(); }
            catch (Exception ex) { _ = MessageAsync(T("Layer action failed"), ex.Message); }
        }

        // ---- save --------------------------------------------------------------

        private async Task SaveHeaderAsAsync()
        {
            if (_view.Document == null) return;
            var path = await Dialogs.SavePathAsync(this, T("Save ER Mapper header"), SuggestName() + ".ers", FileTypes.Only(FileTypes.ErsHeader));
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                _view.Document.SaveHeader(path!);
                Flash(L.F("Header written: {0}", Path.GetFileName(path)));
            }
            catch (Exception ex) { await MessageAsync(T("Save failed"), ex.Message); }
        }

        private async Task SaveDatasetAsAsync()
        {
            if (_view.Document == null) return;
            var path = await Dialogs.SavePathAsync(this, T("Save raster dataset"), SuggestName() + "_out.ers", FileTypes.SaveRaster);
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                if (IsGeoTiff(path!))
                {
                    await Task.Run(() => GeoTiffDataset.Save(_view.Document, path!));
                }
                else
                {
                    var options = new ErsSaveOptions
                    {
                        CellType = SelectedOutputCellType(),
                        ByteOrder = SelectedOutputByteOrder(),
                    };
                    await Task.Run(() => _view.Document.Save(path!, options));
                }
                if (_view.ActiveLayer is { IsUnsaved: true } saved) _view.MarkSaved(saved, path!);
                Flash(IsGeoTiff(path!)
                    ? L.F("GeoTIFF written: {0}", Path.GetFileName(path))
                    : L.F("Dataset written: {0} (+ data file)", Path.GetFileName(path)));
            }
            catch (Exception ex) { await MessageAsync(T("Save failed"), ex.Message); }
        }

        private async Task ExportPngAsync()
        {
            var image = _view.RenderToImage();
            if (image == null) return;

            var path = await Dialogs.SavePathAsync(this, T("Export coloured raster as PNG"), SuggestName() + ".png", FileTypes.Only(FileTypes.Png));
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                SaveImageAsPng(image, path!);
                Flash(L.F("PNG written: {0}", Path.GetFileName(path)));
            }
            catch (Exception ex) { await MessageAsync(T("Export failed"), ex.Message); }
        }

        private async Task ExportInspectionReportAsync()
        {
            RasterLayer? layer = _view.ActiveLayer;
            Raster? raster = layer?.ActiveRaster;
            if (layer == null || layer.IsFrame || raster == null)
            {
                await MessageAsync(T("Inspection report"), T("Open a raster dataset first."));
                return;
            }

            string? path = await Dialogs.SavePathAsync(this, T("Export inspection report as PDF"), SuggestName() + "_report.pdf", FileTypes.Only(FileTypes.Pdf));
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                byte[] mapPng = CaptureControlPng(_view);
                RasterStatistics stats = raster.Statistics;
                var info = layer.Document.Header.RasterInfo;
                var coordinateSpace = layer.Document.Header.CoordinateSpace;
                string crs = string.Join(" · ", new[]
                {
                    coordinateSpace.Projection,
                    coordinateSpace.Datum,
                    coordinateSpace.EpsgCode.HasValue ? "EPSG:" + coordinateSpace.EpsgCode.Value.ToString(CultureInfo.InvariantCulture) : null,
                }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(crs)) crs = T("Not specified");

                string valueUnit = info.Bands.Count > layer.ActiveBand
                    ? info.Bands[layer.ActiveBand].Units ?? ""
                    : "";
                string band = layer.ShowRgbComposite
                    ? T("True colour (RGB composite)")
                    : info.Bands.Count > layer.ActiveBand && !string.IsNullOrWhiteSpace(info.Bands[layer.ActiveBand].Value)
                        ? L.F("Band {0}: {1}", layer.ActiveBand + 1, info.Bands[layer.ActiveBand].Value!)
                        : L.F("Band {0}", layer.ActiveBand + 1);
                string noData = double.IsNaN(raster.NoDataValue)
                    ? T("Not declared")
                    : raster.NoDataValue.ToString("g9", CultureInfo.CurrentCulture);

                IReadOnlyList<ReportColor> palette = layer.ShowRgbComposite || layer.Colorizer == null
                    ? Array.Empty<ReportColor>()
                    : Enumerable.Range(0, 32)
                        .Select(i => layer.Colorizer.Palette.Sample(i / 31.0))
                        .Select(c => new ReportColor(c.R, c.G, c.B))
                        .ToArray();
                IReadOnlyList<ReportProfileSeries> profile = _lastProfile
                    .Select(s => new ReportProfileSeries(s.Name, s.Samples,
                        new ReportColor(s.Color.R, s.Color.G, s.Color.B), s.Dashed))
                    .ToArray();

                var report = new InspectionReportData
                {
                    Title = layer.Name + " - " + T("Raster inspection report"),
                    CreatedAt = DateTimeOffset.Now,
                    LayerName = layer.Name,
                    SourcePath = layer.Document.HeaderPath ?? T("(in memory — not saved)"),
                    Dimensions = string.Format(CultureInfo.CurrentCulture, "{0:N0} × {1:N0} · {2} {3}",
                        layer.DatasetWidth, layer.DatasetHeight, layer.BandCount, T("band(s)")),
                    Band = band,
                    CellType = info.CellType + " · " + layer.Document.Header.ByteOrder,
                    CellSize = string.Format(CultureInfo.CurrentCulture, "{0:g7} × {1:g7} {2}",
                        info.CellSizeX, info.CellSizeY, L.UnitName(coordinateSpace.EffectiveUnits)),
                    CoordinateReferenceSystem = crs,
                    NoDataValue = noData,
                    Lineage = layer.Lineage,
                    StatisticsAreApproximate = layer.IsStreaming,
                    ValidCount = stats.ValidCount,
                    NoDataCount = (long)raster.Width * raster.Height - stats.ValidCount,
                    Minimum = stats.Minimum,
                    Maximum = stats.Maximum,
                    Mean = stats.Mean,
                    StandardDeviation = stats.StandardDeviation,
                    DisplayMinimum = layer.Colorizer?.Minimum ?? stats.Minimum,
                    DisplayMaximum = layer.Colorizer?.Maximum ?? stats.Maximum,
                    ValueUnit = valueUnit,
                    DistanceUnit = DistanceUnit(),
                    MapPng = mapPng,
                    Palette = palette,
                    ProfileSeries = profile,
                };

                InspectionReportWriter.EnsureFontResolver();
                await RunBusyAsync(T("Creating PDF report…"), T("Report export failed"), null,
                    _ => { InspectionReportWriter.Write(path!, report); return true; },
                    _ => Flash(L.F("PDF report written: {0}", Path.GetFileName(path))));
            }
            catch (Exception ex) { await MessageAsync(T("Report export failed"), ex.Message); }
        }

        private static byte[] CaptureControlPng(Control control)
        {
            int width = Math.Max(1, (int)Math.Ceiling(control.Bounds.Width));
            int height = Math.Max(1, (int)Math.Ceiling(control.Bounds.Height));
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            bitmap.Render(control);
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            return stream.ToArray();
        }

        private ErsCellType? SelectedOutputCellType() => (_outTypeBox.SelectedItem as string) switch
        {
            "IEEE4ByteReal" => ErsCellType.IEEE4ByteReal,
            "IEEE8ByteReal" => ErsCellType.IEEE8ByteReal,
            "Unsigned8BitInteger" => ErsCellType.Unsigned8BitInteger,
            "Signed16BitInteger" => ErsCellType.Signed16BitInteger,
            "Unsigned16BitInteger" => ErsCellType.Unsigned16BitInteger,
            "Signed32BitInteger" => ErsCellType.Signed32BitInteger,
            _ => null,
        };

        private ErsByteOrder? SelectedOutputByteOrder() => _outOrderBox.SelectedIndex switch
        {
            1 => ErsByteOrder.LsbFirst,
            2 => ErsByteOrder.MsbFirst,
            _ => null,
        };

        // ---- colourisation glue ------------------------------------------------

        private Palette CurrentPalette()
        {
            var p = _palettes.GetOrDefault(_paletteBox.SelectedItem as string);
            return _reverseBox.IsChecked == true ? p.Reversed() : p;
        }

        /// <summary>A palette list row: a colour strip and the translated name.</summary>
        private DockPanel PaletteRow(string? name)
        {
            var ramp = new LinearGradientBrush { EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
            if (_palettes.Get(name) is { } palette)
                for (int i = 0; i <= 16; i++)
                {
                    var c = palette.Sample(i / 16.0);
                    ramp.GradientStops.Add(new GradientStop(Color.FromArgb(c.A, c.R, c.G, c.B), i / 16.0));
                }
            return new DockPanel
            {
                Children =
                {
                    new Border { Width = 40, Height = 12, CornerRadius = new CornerRadius(3), Background = ramp, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = T(name ?? string.Empty), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                },
            };
        }

        private void ApplyPalette()
        {
            if (_syncing || _view.Colorizer == null) return;
            _view.SetPalette(CurrentPalette());
            _legend.SetColorizer(_view.Colorizer, UnitLabel());
        }

        private void ApplyMode()
        {
            if (_view.Colorizer == null) return;
            switch (_modeBox.SelectedIndex)
            {
                case 1: _view.SetRenderMode(PaletteRenderMode.Discrete, 8); break;
                case 2: _view.SetRenderMode(PaletteRenderMode.Discrete, 16); break;
                case 3: _view.SetRenderMode(PaletteRenderMode.Nearest); break;
                default: _view.SetRenderMode(PaletteRenderMode.Continuous); break;
            }
            _legend.SetColorizer(_view.Colorizer, UnitLabel());
        }

        private void ApplyStretch()
        {
            if (_syncing || _view.Colorizer == null) return;
            switch (_stretchBox.SelectedIndex)
            {
                case 0: _view.AutoRange(RangeMode.MinMax); break;
                case 1: _view.AutoRange(RangeMode.TwoSigma); break;
                case 2: _view.AutoRange(RangeMode.Percentile); break;
                default: ApplyManualRange(); return;
            }
            _syncing = true;
            _minBox.Value = (decimal)_view.Colorizer.Minimum;
            _maxBox.Value = (decimal)_view.Colorizer.Maximum;
            _syncing = false;
            _legend.SetColorizer(_view.Colorizer, UnitLabel());
        }

        private void ApplyManualRange()
        {
            if (_syncing || _view.Colorizer == null) return;
            if (_stretchBox.SelectedIndex != 3) { _syncing = true; _stretchBox.SelectedIndex = 3; _syncing = false; }

            double min = (double)(_minBox.Value ?? 0);
            double max = (double)(_maxBox.Value ?? 0);
            if (max > min)
            {
                _view.SetValueRange(min, max);
                _legend.SetColorizer(_view.Colorizer, UnitLabel());
            }
        }

        private void UpdateBandSelector(ErsHeader header)
        {
            if (_view.BandCount <= 1)
            {
                _bandGroup.IsVisible = false;
                return;
            }

            var bandInfos = header.RasterInfo.Bands;
            var names = new List<string>();
            for (int i = 0; i < _view.BandCount; i++)
            {
                string label = bandInfos != null && i < bandInfos.Count && !string.IsNullOrWhiteSpace(bandInfos[i].Value)
                    ? L.F("Band {0} — {1}", i + 1, bandInfos[i].Value)
                    : L.F("Band {0}", i + 1);
                names.Add(label);
            }

            _syncing = true;
            _bandBox.ItemsSource = names;
            _bandBox.SelectedIndex = _view.ActiveBand;
            _rgbCompositeBox.IsVisible = _view.CanShowRgbComposite;
            _rgbCompositeBox.IsChecked = _view.ShowRgbComposite;
            _syncing = false;
            _bandGroup.IsVisible = true;
        }

        private void UpdateScaleText()
        {
            double? gsd = _view.GroundSampleDistance;
            if (gsd == null) { _scaleText.Text = ""; return; }

            string unit = L.UnitName(_view.Document?.Header.CoordinateSpace.EffectiveUnits ?? "m");
            double dpi = (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0) * 96.0;
            double? denom = _view.MapScaleDenominator(dpi);
            _scaleText.Text = denom.HasValue
                ? string.Format(CultureInfo.CurrentCulture, "{0:0.####} {1}/px   1:{2:N0}", gsd.Value, unit, denom.Value)
                : string.Format(CultureInfo.CurrentCulture, "{0:0.####} {1}/px", gsd.Value, unit);
        }

        private string? UnitLabel()
        {
            var bands = _view.Document?.Header.RasterInfo.Bands;
            return bands != null && bands.Count > 0 ? bands[0].Units : null;
        }

        /// <summary>
        /// The palette/stretch/gamma controls (and the band selector, which picks what the
        /// palette is applied to) don't mean anything while a true-colour RGB composite is
        /// showing — bands 1-3 are all in use at once, with no single value to map through a
        /// palette. Disable them (without hiding — the dataset can still be a normal multi-band
        /// one where the user might switch back).
        /// </summary>
        private void UpdatePaletteControlsEnabled()
        {
            bool rgb = _view.ShowRgbComposite;
            foreach (var c in new Control[] { _bandBox, _paletteBox, _reverseBox, _modeBox, _stretchBox, _minBox, _maxBox, _gammaSlider })
                c.IsEnabled = !rgb;
            _legend.SetColorizer(rgb ? null : _view.Colorizer, UnitLabel());
        }

        // ---- palette editor -----------------------------------------------------

        private void OpenPaletteEditor(Palette? seed)
        {
            Palette? original = _view.Colorizer?.Palette;
            bool saved = false;

            var editor = new PaletteEditorWindow(_palettes, seed,
                onPreview: p => { if (_view.Colorizer != null) _view.SetPalette(p); },
                onSavedToLibrary: p =>
                {
                    saved = true;
                    _paletteBox.ItemsSource = _palettes.Names.ToList();
                    _paletteBox.SelectedItem = p.Name;
                    Flash(L.F("Palette saved: {0}", p.Name));
                });

            editor.Closed += (_, _) =>
            {
                if (!saved && original != null) _view.SetPalette(original);
            };
            editor.Show(this);
        }

        // ---- no-data gap fill -----------------------------------------------------

        private enum FillMethod { InverseDistanceWeighted, Nearest }

        private async Task FillNoDataAsync()
        {
            if (await TryGetLoadedRasterAsync(T("Fill no-data gaps")) == null || _view.Raster == null || _view.Document == null) return;

            // Only cells within the convex hull of the valid data count as real "gaps" — the
            // no-data margin outside the data's actual footprint (a rotated scene's background
            // corners, a mosaic's missing corner, …) is left alone and isn't a gap to report.
            long gaps = NoDataFiller.CountNoDataWithinHull(_view.Raster);
            if (gaps == 0)
            {
                await MessageAsync(T("Fill no-data gaps"), T("This band has no no-data gaps within its data footprint to fill."));
                return;
            }

            var choice = await ShowFillNoDataDialogAsync(gaps);
            if (choice == null) return;

            var raster = _view.Raster;
            var source = _view.ActiveLayer!;
            await RunBusyAsync(T("Filling no-data gaps…"), T("Fill no-data gaps"), null, _ => choice.Value.Method == FillMethod.Nearest
                ? NoDataFiller.FillNearest(raster)
                : NoDataFiller.FillInverseDistanceWeighted(raster, choice.Value.MaxSearchDistance, choice.Value.SmoothingIterations), filled =>
            {
                AddFilledLayer(source, filled);

                // Every in-hull gap is now guaranteed filled (see NoDataFiller's remarks) — anything
                // still no-data afterwards is, by construction, outside the data's footprint.
                Flash(L.F("Filled all {0:N0} gap cell(s) within the data's footprint.", gaps));
            });
        }

        /// <summary>A copy of the layer with its shown band gap-filled; the original stays as it was.</summary>
        private void AddFilledLayer(RasterLayer source, Raster filled)
        {
            var info = source.Document.Header.RasterInfo;
            var bands = source.Document.Bands.ToArray();
            bands[source.ActiveBand] = filled;
            var layer = AddDerivedRasterLayer(BuildDerivedDocument(source.Document, info.CellType, info.NullCellValue, bands, info.Bands.ToArray()),
                source.Name + "_filled", L.F("{0} of {1}", T("Fill no-data gaps"), source.Name));
            _view.SetActiveBand(source.ActiveBand);
            _view.CopyDisplaySettings(source, layer);
        }

        private async Task<(FillMethod Method, int MaxSearchDistance, int SmoothingIterations)?> ShowFillNoDataDialogAsync(long gapCount)
        {
            var methodBox = new ComboBox
            {
                ItemsSource = new[] { T("Inverse-distance weighted (recommended)"), T("Nearest neighbour (fast)") },
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var distBox = new NumericUpDown { Minimum = 1, Maximum = 100000, Value = 100, Increment = 10, Width = 130, HorizontalAlignment = HorizontalAlignment.Left };
            var smoothBox = new NumericUpDown { Minimum = 0, Maximum = 10, Value = 1, Increment = 1, Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
            // The IDW parameters mean nothing for the nearest-cell fill.
            methodBox.SelectionChanged += (_, _) => distBox.IsEnabled = smoothBox.IsEnabled = methodBox.SelectedIndex == 0;

            var body = Dialogs.Stack(
                Dialogs.Paragraph(L.F("{0:N0} gap cell(s) found within the data's footprint.", gapCount)),
                Dialogs.Hint(T("Only gaps inside the data are filled; the outer margin stays empty.")),
                methodBox,
                Dialogs.Captioned(T("Max search distance (cells, IDW only)"), distBox),
                Dialogs.Captioned(T("Smoothing passes (IDW only)"), smoothBox));
            return await Dialogs.ShowAsync<(FillMethod, int, int)?>(this, T("Fill no-data gaps"), body, Dialogs.Primary(T("Fill")),
                () => (methodBox.SelectedIndex == 0 ? FillMethod.InverseDistanceWeighted : FillMethod.Nearest, (int)(distBox.Value ?? 100), (int)(smoothBox.Value ?? 0)),
                null, width: 440);
        }

        // ---- clip / cutout tool ---------------------------------------------------

        private async Task ClipByExtentAsync()
        {
            if (_view.Document == null)
            {
                await MessageAsync(T("Clip by extent"), T("Open a dataset first."));
                return;
            }

            var bounds = _view.Document.GeoReference.WorldBounds();
            var extent = await ShowClipExtentDialogAsync(bounds);
            if (extent == null) return;

            var doc = _view.Document;
            await RunBusyAsync(T("Cropping…"), T("Clip failed"), null,
                _ => doc.ClipToWorldExtent(extent.Value.MinX, extent.Value.MinY, extent.Value.MaxX, extent.Value.MaxY),
                clip => AddComputedLayer(clip, "_clip", "Clip"));
        }

        private async Task<(double MinX, double MinY, double MaxX, double MaxY)?> ShowClipExtentDialogAsync(
            (double MinX, double MinY, double MaxX, double MaxY) current)
        {
            NumericUpDown Box(double v) => new NumericUpDown { Value = (decimal)v, FormatString = "0.###", Increment = 1, Width = 150, HorizontalAlignment = HorizontalAlignment.Left };
            var minXBox = Box(current.MinX);
            var minYBox = Box(current.MinY);
            var maxXBox = Box(current.MaxX);
            var maxYBox = Box(current.MaxY);

            var body = Dialogs.Stack(
                Dialogs.Paragraph(T("World-coordinate extent to keep (pre-filled with the full raster bounds):")),
                Dialogs.Row(Dialogs.Captioned(T("Min E (west)"), minXBox), Dialogs.Captioned(T("Max E (east)"), maxXBox)),
                Dialogs.Row(Dialogs.Captioned(T("Min N (south)"), minYBox), Dialogs.Captioned(T("Max N (north)"), maxYBox)));
            return await Dialogs.ShowAsync<(double, double, double, double)?>(this, T("Clip by extent"), body, Dialogs.Primary(T("Clip")),
                () => ((double)(minXBox.Value ?? 0), (double)(minYBox.Value ?? 0), (double)(maxXBox.Value ?? 0), (double)(maxYBox.Value ?? 0)),
                null, width: 380);
        }

        /// <summary>
        /// Adds a computed result (a clip, a terrain/band-math/mosaic raster, …) as a new derived
        /// layer in memory — nothing is written until the user saves it (the layer card's ⤓, or
        /// Layer ▸ Save active layer).
        /// </summary>
        private void AddComputedLayer(ErsDocument result, string suffix, string label)
        {
            string source = _view.ActiveLayer?.Name ?? SuggestName();
            AddDerivedRasterLayer(result, source + suffix, L.F("{0} of {1}", T(label), source));
        }

        /// <summary>
        /// Wraps a computed single-band result (terrain derivative, band-math output, …) into a
        /// new document sharing the current dataset's exact affine georeference and coordinate system.
        /// </summary>
        private ErsDocument BuildDerivedDocument(Raster result, ErsDocument? source = null, string description = "Derived result", string? units = null) =>
            BuildDerivedDocument(source, ErsCellType.IEEE4ByteReal, double.IsNaN(result.NoDataValue) ? null : result.NoDataValue,
                new[] { result }, new BandInfo { Value = description, Units = units });

        private ErsDocument BuildDerivedDocument(ErsDocument? source, ErsCellType cellType, double? nullValue, Raster[] rasters, params BandInfo[] bands)
        {
            var doc = source ?? _view.Document ?? throw new InvalidOperationException("No dataset is open.");
            ErsHeader header = ErsHeader.Parse(doc.Header.ToErsText());
            header.DataSetType = ErsDataSetType.ErStorage;
            header.DataFile = null;
            header.HeaderOffset = 0;
            header.RasterInfo.CellType = cellType;
            header.RasterInfo.NullCellValue = nullValue;
            header.RasterInfo.Bands.Clear();
            foreach (var band in bands) header.RasterInfo.Bands.Add(band);
            return ErsDocument.Create(header, rasters, doc.GeoReference, doc.CoordinateReferenceWkt);
        }

        /// <summary>
        /// Gets the loaded band and its cell size for a terrain/band-math computation, showing the
        /// usual "this dataset is streaming" message when the raster is not (fully) loaded.
        /// </summary>
        private async Task<(Raster Raster, double CellSizeX, double CellSizeY)?> TryGetLoadedRasterAsync(string toolName)
        {
            if (_view.Document == null || _view.ActiveLayer?.IsFrame == true)
            {
                await MessageAsync(toolName, T("Open a raster dataset first."));
                return null;
            }
            if (_view.Raster == null)
            {
                await MessageAsync(toolName,
                    _view.IsStreaming
                        ? T("This dataset is large and is shown in streaming mode, so it is never fully loaded into memory. Clip a smaller region first (Tools ▸ Clip tool), then run this on the clipped layer.")
                        : T("The raster is not loaded."));
                return null;
            }

            var (cellSizeX, cellSizeY) = _view.Document.GeoReference.CellSize;
            return (_view.Raster, cellSizeX, cellSizeY);
        }

        // ---- terrain analysis ---------------------------------------------------

        /// <summary>Recipe operations whose result is a terrain product, not an elevation surface.</summary>
        private static readonly HashSet<string> TerrainProductOperations = new(StringComparer.Ordinal)
        {
            "slope", "aspect", "hillshade", "curvature", "flowdir", "flowacc", "swissrelief",
        };

        /// <summary>
        /// Terrain tools need an elevation model. A new result layer becomes the active one, so
        /// running e.g. Slope right after Hillshade would otherwise measure the slope of the
        /// hillshade's 0–255 brightness. When the active layer is such a product, switch back to
        /// the (still loaded) elevation layer it was derived from.
        /// </summary>
        private void UseElevationSourceForTerrain()
        {
            var layer = _view.ActiveLayer;
            var source = layer;
            while (source?.Recipe is { } recipe && TerrainProductOperations.Contains(recipe.Operation)
                   && recipe.Source is RasterLayer parent && _view.Layers.Contains(parent))
                source = parent;
            if (source != null && !ReferenceEquals(source, layer))
            {
                _view.SetActiveLayer(source);
                Flash(L.F("Computed from the elevation layer “{0}” (the active layer is a terrain product).", source.Name));
            }
        }

        /// <summary>Runs a parameterless terrain / hydrology recipe on the elevation layer.</summary>
        private async Task ComputeTerrainAsync(string operation, string toolName, string? busyText = null)
        {
            UseElevationSourceForTerrain();
            if (await TryGetLoadedRasterAsync(toolName) == null) return;
            await CreateDerivedAsync(new LayerRecipe(operation, _view.ActiveLayer!), busyText ?? L.F("Computing {0}…", toolName));
        }

        private async Task ComputeSlopeAsync()
        {
            UseElevationSourceForTerrain();
            if (await TryGetLoadedRasterAsync(T("Slope")) == null) return;
            if (await AskSlopeRecipeAsync(_view.ActiveLayer!, null) is { } recipe)
                await CreateDerivedAsync(recipe, L.F("Computing {0}…", T("Slope")));
        }

        private async Task<LayerRecipe?> AskSlopeRecipeAsync(RasterLayer src, LayerRecipe? initial)
        {
            var unitBox = new ComboBox
            {
                ItemsSource = new[] { T("Degrees (°)"), T("Percent (%)") },
                SelectedIndex = initial?.Get("units", "") == nameof(SlopeUnits.Percent) ? 1 : 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            return await Dialogs.ShowAsync<LayerRecipe?>(this, T("Slope"), Dialogs.Captioned(T("Unit"), unitBox), Dialogs.Primary(T("Compute")),
                () => new LayerRecipe("slope", src, new Dictionary<string, string> { ["units"] = (unitBox.SelectedIndex == 1 ? SlopeUnits.Percent : SlopeUnits.Degrees).ToString() }),
                null, width: 320);
        }

        private async Task ComputeHillshadeAsync()
        {
            UseElevationSourceForTerrain();
            if (await TryGetLoadedRasterAsync(T("Hillshade")) == null) return;
            if (await AskHillshadeRecipeAsync(_view.ActiveLayer!, null) is { } recipe)
                await CreateDerivedAsync(recipe, L.F("Computing {0}…", T("Hillshade")));
        }

        private async Task<LayerRecipe?> AskHillshadeRecipeAsync(RasterLayer src, LayerRecipe? initial)
        {
            NumericUpDown Box(decimal max, double value) =>
                new NumericUpDown { Minimum = 0, Maximum = max, Value = (decimal)value, Increment = 5, FormatString = "0.#", Width = 140 };
            var azimuth = Box(360, initial?.Get("azimuth", 315.0) ?? 315);
            var altitude = Box(90, initial?.Get("altitude", 45.0) ?? 45);
            var body = Dialogs.Row(Dialogs.Captioned(T("Sun direction (°, 0 = north)"), azimuth), Dialogs.Captioned(T("Sun height (°)"), altitude));
            return await Dialogs.ShowAsync<LayerRecipe?>(this, T("Hillshade"), body, Dialogs.Primary(T("Compute")),
                () => new LayerRecipe("hillshade", src, new Dictionary<string, string>
                {
                    ["azimuth"] = LayerRecipe.Num((double)(azimuth.Value ?? 315)), ["altitude"] = LayerRecipe.Num((double)(altitude.Value ?? 45)),
                }), null, width: 380);
        }

        // ---- curvature -------------------------------------------------------------

        private async Task ComputeCurvatureAsync()
        {
            UseElevationSourceForTerrain();
            var loaded = await TryGetLoadedRasterAsync(T("Curvature"));
            if (loaded == null) return;
            var type = await ShowCurvatureDialogAsync();
            if (type == null) return;
            await CreateDerivedAsync(new LayerRecipe("curvature", _view.ActiveLayer!, new Dictionary<string, string> { ["type"] = type.Value.ToString() }),
                L.F("Computing {0} curvature…", T(type.Value.ToString())));
        }

        private async Task<CurvatureType?> ShowCurvatureDialogAsync()
        {
            var typeBox = new ComboBox
            {
                ItemsSource = new[] { T("General (convex/concave overall shape)"), T("Profile (along the slope — affects flow speed)"), T("Plan (across the slope — affects flow convergence)") },
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var body = Dialogs.Stack(
                Dialogs.Hint(T("Positive = convex (dome/ridge); negative = concave (bowl/valley); zero = planar.")),
                typeBox);
            return await Dialogs.ShowAsync<CurvatureType?>(this, T("Curvature"), body, Dialogs.Primary(T("Compute")),
                () => typeBox.SelectedIndex switch { 1 => CurvatureType.Profile, 2 => CurvatureType.Plan, _ => CurvatureType.General },
                null, width: 420);
        }

        // ---- viewshed ----------------------------------------------------------------

        private async Task ComputeViewshedAsync()
        {
            UseElevationSourceForTerrain();
            var loaded = await TryGetLoadedRasterAsync(T("Viewshed"));
            if (loaded == null) return;
            SetIdentifyToolActive(true);
            _viewshedLayer = _view.ActiveLayer;
            Flash(T("Click the observer's position on the map (Esc to stop)."));
        }

        /// <summary>The terrain waiting for a click on the observer's position.</summary>
        private RasterLayer? _viewshedLayer;

        private async Task ComputeViewshedAsync(RasterLayer layer, double x, double y)
        {
            if (!_view.Layers.Contains(layer) || layer.Raster is not { } raster) return;
            _view.SetActiveLayer(layer);
            var geo = layer.Document.GeoReference;
            var bounds = geo.WorldBounds();
            string unit = L.UnitName(layer.Document.Header.CoordinateSpace.EffectiveUnits);
            bool feet = unit is "ft" or "US ft";
            NumericUpDown Box(double min, double max, double value, decimal step, string format) =>
                new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, Value = (decimal)Math.Clamp(value, min, max), Increment = step, FormatString = format, Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
            string coordinates = layer.Document.Header.CoordinateSpace.IsGeographic ? "0.######" : "0.##";
            var xBox = Box(bounds.MinX, bounds.MaxX, x, 1, coordinates);
            var yBox = Box(bounds.MinY, bounds.MaxY, y, 1, coordinates);
            var observerBox = Box(0, 10000, 1.8, 0.5M, "0.##");
            var targetBox = Box(0, 10000, 0, 0.5M, "0.##");
            var distanceBox = Box(0, 1e7, 0, 100, "0");
            var body = Dialogs.Stack(
                Dialogs.Row(Dialogs.Captioned(T("Easting"), xBox), Dialogs.Captioned(T("Northing"), yBox)),
                Dialogs.Row(Dialogs.Captioned(T("Eye height"), observerBox), Dialogs.Captioned(T("Target height"), targetBox)),
                Dialogs.Captioned(L.F("Largest distance ({0}, 0 = unlimited)", feet ? unit : "m"), distanceBox));
            if (!await Dialogs.ShowAsync(this, T("Viewshed"), body, Dialogs.Primary(T("Compute")), () => true, false, width: 400)) return;

            var (col, row) = geo.WorldToPixel((double)(xBox.Value ?? (decimal)x), (double)(yBox.Value ?? (decimal)y));
            double eye = (double)(observerBox.Value ?? 1.8M), target = (double)(targetBox.Value ?? 0), distance = (double)(distanceBox.Value ?? 0);
            var (cellX, cellY) = layer.Document.GroundCellSize;
            await RunBusyAsync(T("Computing viewshed…"), T("Viewshed failed"), T("Viewshed cancelled."),
                token => ViewshedAnalysis.Compute(raster, Math.Clamp((int)Math.Floor(col), 0, raster.Width - 1), Math.Clamp((int)Math.Floor(row), 0, raster.Height - 1),
                    eye, target, distance > 0 ? distance : double.PositiveInfinity, cellX, cellY, earthCurvature: !feet, token),
                result => AddComputedLayer(BuildDerivedDocument(result, layer.Document), "_viewshed", "Viewshed"));
        }

        /// <summary>Wraps a rendered colour image as a georeferenced 3-band (Red/Green/Blue) 8-bit dataset.</summary>
        private ErsDocument BuildRgbDocument(RasterImage image, ErsDocument? source = null)
        {
            var (r, g, b) = image.ToRgbBands();
            return BuildDerivedDocument(source, ErsCellType.Unsigned8BitInteger, 0, new[] { r, g, b },
                new BandInfo { Value = "Red" }, new BandInfo { Value = "Green" }, new BandInfo { Value = "Blue" });
        }

        private static void SaveImageAsPng(RasterImage image, string path)
        {
            using var bmp = RasterView.ToBitmap(image);
            bmp.Save(path);
        }

        // ---- band math -----------------------------------------------------------

        private async Task BandMathAsync()
        {
            var layer = _view.ActiveLayer;
            var doc = layer?.Document;
            if (layer == null || layer.IsFrame || doc == null) { await MessageAsync(T("Band math"), T("Open a raster dataset first.")); return; }
            if (doc.Bands.Count == 0)
            {
                await MessageAsync(T("Band math"), T("This dataset is large and is shown in streaming mode, so its bands are never fully loaded into memory."));
                return;
            }
            if (await AskBandMathRecipeAsync(layer, null) is { } recipe) await CreateDerivedAsync(recipe, T("Evaluating expression…"));
        }

        private async Task<LayerRecipe?> AskBandMathRecipeAsync(RasterLayer src, LayerRecipe? initial)
        {
            static string Names(string prefix, RasterLayer layer) =>
                string.Join(", ", Enumerable.Range(1, Math.Max(1, layer.Document.Bands.Count)).Select(i => prefix + i)) + " = " + layer.Name;
            var others = _view.Layers.Where(l => !l.IsFrame && l.Raster != null && !ReferenceEquals(l, src)).ToList();
            var secondBox = new ComboBox
            {
                ItemsSource = new[] { T("None") }.Concat(others.Select(l => l.Name)).ToList(),
                SelectedIndex = initial?.Second == null ? 0 : others.IndexOf(initial.Second) + 1,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            RasterLayer? Second() => secondBox.SelectedIndex > 0 ? others[secondBox.SelectedIndex - 1] : null;
            var bandText = Dialogs.Paragraph("");
            void Update() => bandText.Text = Names("b", src) + (Second() is { } s ? "\n" + Names("c", s) : "");
            secondBox.SelectionChanged += (_, _) => Update();
            Update();
            var exprBox = new TextBox { Watermark = T("e.g. (b1 - b2) / (b1 + b2)"), Text = initial?.Get("expr", "") ?? "", FontFamily = AppTheme.MonospaceFont };
            var body = Dialogs.Stack(
                Dialogs.Captioned(T("Second layer"), secondBox),
                bandText,
                exprBox,
                Dialogs.Hint("+ - * /  > >= < <= == !=  abs sqrt exp log log10 min max pow  iif(a > b, x, y)  pi e"));
            string? expr = await Dialogs.ShowAsync<string?>(this, T("Band math"), body, Dialogs.Primary(T("Compute")), () => exprBox.Text, null,
                width: 460, opened: _ => { exprBox.Focus(); exprBox.SelectAll(); });
            return string.IsNullOrWhiteSpace(expr) ? null : new LayerRecipe("bandmath", src, new Dictionary<string, string> { ["expr"] = expr! }, Second());
        }

        // ---- mosaic ----------------------------------------------------------------

        private async Task MosaicAsync()
        {
            var paths = await PickFilesAsync(T("Select rasters to mosaic (2 or more)"), FileTypes.OpenRaster, multiple: true);
            if (paths.Count < 2)
            {
                if (paths.Count == 1) await MessageAsync(T("Mosaic rasters"), T("Select at least two datasets to mosaic."));
                return;
            }

            List<ErsDocument>? docs = null;
            await RunBusyAsync(T("Loading rasters…"), T("Mosaic rasters"), T("Mosaic loading cancelled."), token =>
            {
                var loaded = new List<ErsDocument>(paths.Count);
                foreach (string path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    try { loaded.Add(IsGeoTiff(path) ? GeoTiffDataset.Open(path, loadAll: true).Document : ErsDocument.Load(path)); }
                    catch (Exception ex) { throw new InvalidOperationException(L.F("Could not load one of the selected files: {0}", ex.Message), ex); }
                }
                return loaded;
            }, loaded => docs = loaded);
            if (docs == null) return;

            var (defaultCellX, defaultCellY) = docs[0].GeoReference.CellSize;
            var options = await ShowMosaicOptionsDialogAsync(docs.Count, defaultCellX, defaultCellY);
            if (options == null) return;

            await RunBusyAsync(T("Merging rasters…"), T("Mosaic failed"), T("Mosaic cancelled."),
                token => ErsDocument.Mosaic(docs, options.Value.CellSizeX, options.Value.CellSizeY, options.Value.OverlapMode, token),
                mosaic => AddComputedLayer(mosaic, "_mosaic", "Mosaic"));
        }

        private async Task<(double CellSizeX, double CellSizeY, MosaicOverlapMode OverlapMode)?> ShowMosaicOptionsDialogAsync(
            int fileCount, double defaultCellX, double defaultCellY)
        {
            var cellXBox = new NumericUpDown { Value = (decimal)defaultCellX, FormatString = "0.####", Increment = 1, Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
            var cellYBox = new NumericUpDown { Value = (decimal)defaultCellY, FormatString = "0.####", Increment = 1, Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
            var overlapBox = new ComboBox
            {
                ItemsSource = new[] { T("Last wins (later files overwrite)"), T("First wins (earlier files kept)"), T("Average") },
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var body = Dialogs.Stack(
                Dialogs.Paragraph(L.F("{0} datasets selected. Output cell size:", fileCount)),
                Dialogs.Row(Dialogs.Captioned(T("Cell size X"), cellXBox), Dialogs.Captioned(T("Cell size Y"), cellYBox)),
                Dialogs.Captioned(T("Where datasets overlap"), overlapBox));
            return await Dialogs.ShowAsync<(double, double, MosaicOverlapMode)?>(this, T("Mosaic rasters"), body, Dialogs.Primary(T("Mosaic")),
                () => ((double)(cellXBox.Value ?? (decimal)defaultCellX), (double)(cellYBox.Value ?? (decimal)defaultCellY),
                    overlapBox.SelectedIndex switch { 1 => MosaicOverlapMode.FirstWins, 2 => MosaicOverlapMode.Average, _ => MosaicOverlapMode.LastWins }),
                null, width: 400);
        }

        // ---- misc -------------------------------------------------------------

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            if (_isBusy)
            {
                if (e.Key == Key.Escape) CancelBusyOperation();
                e.Handled = true;
                return;
            }
            if (HandleToolKey(e) || HandleMenuGesture(e)) e.Handled = true;
        }

        /// <summary>The active layer's summary, the status bar's text when no message is due.</summary>
        private string _layerInfo = "";

        private void Flash(string message) => _infoText.Text = message;

        /// <summary>The About panel: icon, name and version, what the app does, and what it is built on.</summary>
        internal async Task ShowAboutAsync()
        {
            var assembly = typeof(MainWindow).Assembly;
            string version = (Attribute.GetCustomAttribute(assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))
                as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion?.Split('+')[0]
                ?? assembly.GetName().Version?.ToString(3) ?? "";
            var icon = new Image
            {
                Source = new Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://RasterField/Assets/RasterField-256.png"))),
                Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center,
            };
            var body = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Children =
                {
                    icon,
                    new TextBlock { Text = "RasterField", FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = L.F("Version {0}", version), Foreground = AppTheme.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock
                    {
                        Text = T("A raster viewer and terrain-analysis workspace for ER Mapper (.ers + BIL) and GeoTIFF data."),
                        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
                    },
                    new TextBlock
                    {
                        Text = T("Built with Avalonia, RasterField.Core and GDAL."),
                        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                        Foreground = AppTheme.TextSecondary, FontSize = AppTheme.FontCaption,
                    },
                },
            };
            await Dialogs.InfoAsync(this, T("About RasterField"), body, width: 360);
        }

        private Task MessageAsync(string title, string message) => Dialogs.MessageAsync(this, title, message);

        private string SuggestName()
        {
            var hp = _view.Document?.HeaderPath;
            if (hp != null) return Path.GetFileNameWithoutExtension(hp);
            return _view.ActiveLayer != null ? SafeFileName(_view.ActiveLayer.Name) : "raster";
        }

        private void LoadImageStripPalettes()
        {
            string? dir = PaletteStorage.BundledPaletteDirectory();
            if (dir == null) return;

            foreach (var file in Directory.EnumerateFiles(dir)
                         .Where(f => new[] { ".png", ".bmp" }.Contains(Path.GetExtension(f).ToLowerInvariant())))
            {
                try
                {
                    using var bmp = new Bitmap(file);
                    int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
                    int stride = w * 4;
                    var buffer = new byte[stride * h];
                    var handle = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
                    try
                    {
                        bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), buffer.Length, stride);
                    }
                    finally { handle.Free(); }

                    _palettes.Add(Palette.FromImage(Path.GetFileNameWithoutExtension(file), buffer, w, h, stride));
                }
                catch
                {
                    // ignore an unreadable strip
                }
            }
        }
    }
}
