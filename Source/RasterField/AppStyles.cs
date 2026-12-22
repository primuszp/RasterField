using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Animation;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Themes.Fluent;

namespace RasterField
{
    /// <summary>
    /// The app's visual layer on top of FluentTheme: compact density, one type scale, the
    /// slate + teal palette fed into Fluent's accent/region colours, and restyled sliders, tabs,
    /// icon buttons and menus. Everything lives in code (the app has no XAML).
    /// </summary>
    public static class AppStyles
    {
        /// <summary>FluentTheme configured with the app palette and compact density.</summary>
        public static FluentTheme CreateFluentTheme() => new FluentTheme
        {
            DensityStyle = DensityStyle.Compact,
            Palettes =
            {
                [ThemeVariant.Dark] = new ColorPaletteResources { Accent = AppTheme.AccentPair.Dark.Color, RegionColor = AppTheme.WindowPair.Dark.Color },
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = AppTheme.AccentPair.Light.Color, RegionColor = AppTheme.WindowPair.Light.Color },
            },
        };

        /// <summary>Theme-dependent brushes the custom templates bind to.</summary>
        public static void AddResources(IResourceDictionary resources)
        {
            var dark = new ResourceDictionary();
            var light = new ResourceDictionary();
            resources.ThemeDictionaries[ThemeVariant.Dark] = dark;
            resources.ThemeDictionaries[ThemeVariant.Light] = light;
            void Share(string key, AppTheme.Pair pair) { dark[key] = pair.Dark; light[key] = pair.Light; }
            void Brush(uint darkArgb, uint lightArgb, params string[] keys)
            {
                var pair = new AppTheme.Pair(darkArgb, lightArgb);
                foreach (var key in keys) Share(key, pair);
            }

            Share("RfAccentBrush", AppTheme.AccentPair);
            Share("RfBorderBrush", AppTheme.BorderPair);
            Share("RfPanelBrush", AppTheme.PanelPair);
            Share("RfTextPrimaryBrush", AppTheme.TextPrimaryPair);
            Share("RfTextSecondaryBrush", AppTheme.TextSecondaryPair);
            Brush(0xFF3A414C, 0xFFC9CFD6, "RfTrackBrush");
            Brush(0xFFE8ECF0, 0xFFFFFFFF, "RfThumbRingBrush");

            // Layer cards: resting, hovered, active (selected) and active + hovered.
            Share("RfCardBrush", AppTheme.BarPair);
            Brush(0xFF2B313B, 0xFFE2E6EB, "RfCardHoverBrush");
            Share("RfCardActiveBrush", ActiveCard);
            Share("RfCardActiveHoverBrush", ActiveCardHover);

            // Flat icon buttons: muted glyph at rest, a soft round wash and a stronger glyph on hover.
            Share("RfIconBrush", AppTheme.TextSecondaryPair);
            Brush(0xFFE8ECF0, 0xFF1F2630, "RfIconHoverBrush");
            Brush(0x17FFFFFF, 0x12000000, "RfIconHoverBackground");
            Brush(0x29FFFFFF, 0x21000000, "RfIconPressedBackground");

            // Fields (text, numeric, combo): a quiet inset well with a hairline that firms up on hover
            // and turns accent on focus, plus a soft accent halo — instead of Fluent's thick underline.
            Brush(0xFF171A1F, 0xFFFFFFFF, "TextControlBackground", "TextControlBackgroundFocused",
                "ComboBoxBackground", "ComboBoxBackgroundUnfocused", "ComboBoxBackgroundFocused");
            Brush(0xFF1A1E24, 0xFFFFFFFF, "TextControlBackgroundPointerOver", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed");
            Brush(0xFF2F3540, 0xFFD3D9E0, "TextControlBorderBrush", "ComboBoxBorderBrush");
            Brush(0xFF434B58, 0xFFAEB7C2, "TextControlBorderBrushPointerOver", "ComboBoxBorderBrushPointerOver", "RfFieldBorderHoverBrush",
                "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed");
            Brush(0xFF7F8998, 0xFF6B7582, "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused");
            foreach (var key in new[] { "TextControlBorderBrushFocused", "ComboBoxBorderBrushPressed", "ComboBoxBackgroundBorderBrushFocused" })
                Share(key, AppTheme.AccentPair);
            // Disabled fields and buttons stay the same shape and only fade, never Fluent's grey slab.
            Brush(0x00000000, 0x00000000, "TextControlBackgroundDisabled", "ComboBoxBackgroundDisabled", "ButtonBackgroundDisabled");
            foreach (var key in new[] { "TextControlBorderBrushDisabled", "ComboBoxBorderBrushDisabled", "ButtonBorderBrushDisabled" })
                Share(key, AppTheme.BorderPair);
            static BoxShadows Ring(Color c) => new(new BoxShadow { Spread = 3, Color = Color.FromArgb(0x38, c.R, c.G, c.B) });
            dark["RfFocusRing"] = Ring(AppTheme.AccentPair.Dark.Color);
            light["RfFocusRing"] = Ring(AppTheme.AccentPair.Light.Color);

            // Secondary buttons: a slightly raised tile with a hairline, never Fluent's flat grey slab.
            Brush(0xFF252A32, 0xFFFFFFFF, "ButtonBackground");
            Brush(0xFF2C323B, 0xFFF2F4F7, "ButtonBackgroundPointerOver");
            Brush(0xFF20242B, 0xFFE8EBEF, "ButtonBackgroundPressed");
            Brush(0xFF333A45, 0xFFD3D9E0, "ButtonBorderBrush");
            // Accented buttons in dark mode: a deeper teal, so white text keeps ≥ 4.5 : 1 contrast
            // (the bright dark-theme accent is right for lines and dots, too light under text).
            dark["AccentButtonBackground"] = new SolidColorBrush(0xFF23766D);
            dark["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(0xFF2A847A);
            dark["AccentButtonBackgroundPressed"] = new SolidColorBrush(0xFF1D6860);
            dark["AccentButtonForeground"] = dark["AccentButtonForegroundPointerOver"] = dark["AccentButtonForegroundPressed"] = Brushes.White;

            // Tinted callouts (hints, result summaries) and the stat tiles in the analysis panel.
            Brush(0x1A4FB3A9, 0x141A7B72, "RfCalloutBrush");
            Brush(0xFFE0A458, 0xFFB4700F, "RfWarnBrush");
            Brush(0x1FE0A458, 0x17B4700F, "RfWarnCalloutBrush");

            // Geometry shared by every field and button: one radius, hairline borders also when focused.
            resources["ControlCornerRadius"] = new CornerRadius(6);
            resources["TextControlBorderThemeThickness"] = new Thickness(1);
            resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
            resources["ComboBoxBorderThemeThickness"] = new Thickness(1);
            resources["ButtonBorderThemeThickness"] = new Thickness(1);

            // One control height (28 px) and matching inner padding for every field and button, so a
            // combo next to a numeric box next to a button lines up on both edges and on the text baseline.
            resources["TextControlThemeMinHeight"] = FieldHeight;
            resources["TextControlThemePadding"] = new Thickness(10, 4, 10, 4);
            resources["ComboBoxMinHeight"] = FieldHeight;
            resources["ComboBoxPadding"] = new Thickness(10, 4, 6, 4);
            resources["ButtonPadding"] = new Thickness(12, 4, 12, 4);

            // Sliders: Fluent reserves 15 px above and below the track for tick bars the app never shows.
            resources["SliderPreContentMargin"] = new GridLength(0);
            resources["SliderPostContentMargin"] = new GridLength(0);
            resources["SliderHorizontalHeight"] = 22.0;

            // Expanders are flat, collapsible panel sections: a quiet header row over unboxed content.
            Brush(0x00000000, 0x00000000, "ExpanderHeaderBackground", "ExpanderHeaderBackgroundPointerOver",
                "ExpanderHeaderBackgroundPressed", "ExpanderHeaderBackgroundDisabled", "ExpanderContentBackground");
            foreach (var key in new[] { "ExpanderHeaderForegroundPointerOver", "ExpanderChevronForegroundPointerOver" }) Share(key, AppTheme.AccentPair);
            resources["ExpanderHeaderBorderThickness"] = resources["ExpanderContentDownBorderThickness"] = new Thickness(0);
            resources["ExpanderMinHeight"] = FieldHeight + 4;
            resources["ExpanderHeaderPadding"] = new Thickness(0);
            resources["ExpanderContentPadding"] = new Thickness(0, 2, 0, 10);
        }

        /// <summary>The height of every text field, numeric box, combo box and standard button.</summary>
        public const double FieldHeight = 28;

        private static readonly AppTheme.Pair ActiveCard = new(0xFF1D3031, 0xFFE0F0EE);
        private static readonly AppTheme.Pair ActiveCardHover = new(0xFF233A3B, 0xFFD3EAE7);

        /// <summary>
        /// A segmented ListBox's selected item is a raised tile rather than Fluent's accent wash: Fluent
        /// paints selection from the SystemControlHighlightListAccent* brushes, so they are redefined
        /// for this control only (selected, selected + hover, selected + pressed).
        /// </summary>
        public static void UseSegmentedSelectionBrushes(Control control) =>
            UseSelectionBrushes(control, new(0xFF333A45, 0xFFFFFFFF), new(0xFF3A424E, 0xFFF7F8FA));

        /// <summary>A list's selected row as a soft accent tint (the active-card colours) instead of Fluent's strong wash.</summary>
        public static void UseSoftSelectionBrushes(Control control) => UseSelectionBrushes(control, ActiveCard, ActiveCardHover);

        private static void UseSelectionBrushes(Control control, AppTheme.Pair selected, AppTheme.Pair hover)
        {
            static ResourceDictionary Dict(IBrush selected, IBrush hover) => new ResourceDictionary
            {
                ["SystemControlHighlightListAccentLowBrush"] = selected,
                ["SystemControlHighlightListAccentMediumBrush"] = hover,
                ["SystemControlHighlightListAccentHighBrush"] = hover,
            };
            control.Resources.ThemeDictionaries[ThemeVariant.Dark] = Dict(selected.Dark, hover.Dark);
            control.Resources.ThemeDictionaries[ThemeVariant.Light] = Dict(selected.Light, hover.Light);
        }

        /// <summary>The app's styles; add after the FluentTheme.</summary>
        public static Styles Create()
        {
            var styles = new Styles();
            void Add(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object? Value)[] setters)
            {
                var style = new Style(selector);
                foreach (var (property, value) in setters) style.Setters.Add(new Setter(property, value));
                styles.Add(style);
            }
            static DynamicResourceExtension Res(string key) => new(key);

            // ---- type scale: one body size everywhere (Fluent defaults to 14, tab headers to 24) ----
            Add(x => x.OfType<Window>(), (TextElement.FontSizeProperty, AppTheme.FontBody));
            Add(x => x.OfType<MenuItem>(), (TextElement.FontSizeProperty, AppTheme.FontBody));
            Add(x => x.OfType<Menu>(), (TemplatedControl.PaddingProperty, new Thickness(6, 2)));
            Add(x => x.OfType<ToolTip>(), (TextElement.FontSizeProperty, AppTheme.FontCaption));

            // ---- tabs: small, calm headers; the selected one is semibold with the accent pipe ----
            Add(x => x.OfType<TabItem>(),
                (TextElement.FontSizeProperty, AppTheme.FontBody), (Layoutable.MinHeightProperty, 30.0),
                (TemplatedControl.PaddingProperty, new Thickness(10, 2)), (TextElement.FontWeightProperty, FontWeight.Normal));
            Add(x => x.OfType<TabItem>().Class(":selected"), (TextElement.FontWeightProperty, FontWeight.SemiBold));

            // ---- slider: 3 px track, a small ringed thumb that grows slightly on hover ----
            Add(x => x.OfType<Slider>(), (Layoutable.MinHeightProperty, 22.0));
            Add(x => x.OfType<Slider>().Template().OfType<Track>().Name("PART_Track"), (Layoutable.HeightProperty, 18.0));
            Add(x => x.OfType<Slider>().Template().OfType<RepeatButton>().Name("PART_DecreaseButton"),
                (TemplatedControl.TemplateProperty, TrackPart("RfAccentBrush")));
            Add(x => x.OfType<Slider>().Template().OfType<RepeatButton>().Name("PART_IncreaseButton"),
                (TemplatedControl.TemplateProperty, TrackPart("RfTrackBrush")));
            Add(x => x.OfType<Slider>().Template().OfType<Thumb>().Name("thumb"),
                (TemplatedControl.TemplateProperty, ThumbTemplate()), (Layoutable.WidthProperty, 14.0),
                (Visual.RenderTransformProperty, new ScaleTransform(1, 1)));
            // The Track stretches the thumb to its full height, so the dot is a fixed-size child;
            // hover/drag enlarge it with a transform instead of relayout.
            Add(x => x.OfType<Slider>().Class(":pointerover").Template().OfType<Thumb>().Name("thumb"),
                (Visual.RenderTransformProperty, new ScaleTransform(1.2, 1.2)));
            Add(x => x.OfType<Slider>().Class(":pressed").Template().OfType<Thumb>().Name("thumb"),
                (Visual.RenderTransformProperty, new ScaleTransform(1.3, 1.3)));
            Add(x => x.OfType<Slider>().Class(":disabled"), (Visual.OpacityProperty, 0.45));

            // ---- standard buttons and fields: one height, content centred both ways ----
            Add(x => x.OfType<Button>(),
                (Layoutable.MinHeightProperty, FieldHeight), (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            Add(x => x.OfType<TextBox>(), (TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            Add(x => x.OfType<ComboBox>(), (ComboBox.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            Add(x => x.OfType<CheckBox>(),
                (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center), (Layoutable.MinHeightProperty, FieldHeight));
            Add(x => x.OfType<RadioButton>(),
                (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center), (Layoutable.MinHeightProperty, FieldHeight));

            // ---- flat icon buttons (layer cards) ----
            Add(x => x.OfType<Button>().Class("icon"),
                (Layoutable.MinHeightProperty, 0.0), (TemplatedControl.BackgroundProperty, Brushes.Transparent),
                (TemplatedControl.BorderThicknessProperty, new Thickness(0)), (TemplatedControl.PaddingProperty, new Thickness(0)),
                (TextElement.FontSizeProperty, 11.0), (Layoutable.WidthProperty, 22.0), (Layoutable.HeightProperty, 22.0),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)), (TemplatedControl.ForegroundProperty, Res("RfIconBrush")));
            Add(x => x.OfType<Button>().Class("icon").Presenter(), (Animatable.TransitionsProperty, Fade(ContentPresenter.BackgroundProperty, 110)));
            Add(x => x.OfType<Button>().Class("icon").Class(":pointerover").Presenter(),
                (ContentPresenter.BackgroundProperty, Res("RfIconHoverBackground")), (ContentPresenter.ForegroundProperty, Res("RfIconHoverBrush")),
                (ContentPresenter.BorderBrushProperty, Brushes.Transparent));
            Add(x => x.OfType<Button>().Class("icon").Class(":pressed").Presenter(),
                (ContentPresenter.BackgroundProperty, Res("RfIconPressedBackground")), (ContentPresenter.ForegroundProperty, Res("RfAccentBrush")));
            Add(x => x.OfType<Button>().Class("icon").Class(":disabled").Presenter(),
                (ContentPresenter.BackgroundProperty, Brushes.Transparent), (ContentPresenter.ForegroundProperty, Res("RfIconBrush")));
            Add(x => x.OfType<Button>().Class("icon").Class(":disabled"), (Visual.OpacityProperty, 0.28));
            Add(x => x.OfType<Button>().Class("icon").Class(":pressed"), (Visual.RenderTransformProperty, new ScaleTransform(0.92, 0.92)));

            // ---- map tools: larger icon buttons, tinted while their tool is active ----
            Add(x => x.OfType<Button>().Class("icon").Class("tool"), (Layoutable.WidthProperty, 32.0), (Layoutable.HeightProperty, 32.0));
            Add(x => x.OfType<Button>().Class("icon").Class("tool").Class("active").Presenter(),
                (ContentPresenter.BackgroundProperty, Res("RfCardActiveBrush")), (ContentPresenter.ForegroundProperty, Res("RfAccentBrush")));

            // ---- cards floating over the map: tool strip, tool bars, busy message ----
            Add(x => x.OfType<Border>().Class("floating"),
                (Border.BackgroundProperty, Res("RfPanelBrush")), (Border.BorderBrushProperty, Res("RfBorderBrush")),
                (Border.BorderThicknessProperty, new Thickness(1)), (Border.CornerRadiusProperty, new CornerRadius(10)),
                (Border.BoxShadowProperty, BoxShadows.Parse("0 3 12 0 #38000000")));

            // ---- ghost buttons ("+ Add layer…"): an outline matching the cards, filled only on hover ----
            Add(x => x.OfType<Button>().Class("ghost"),
                (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                (TemplatedControl.BorderBrushProperty, Res("RfBorderBrush")), (TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
                (TemplatedControl.ForegroundProperty, Res("RfIconBrush")), (Layoutable.MinHeightProperty, 30.0));
            Add(x => x.OfType<Button>().Class("ghost").Class(":pointerover").Presenter(),
                (ContentPresenter.BackgroundProperty, Res("RfCardHoverBrush")), (ContentPresenter.BorderBrushProperty, Res("RfBorderBrush")),
                (ContentPresenter.ForegroundProperty, Res("RfIconHoverBrush")));

            // ---- layer cards: the whole card lights up under the pointer; the active one keeps its accent ----
            Add(x => x.OfType<Border>().Class("layerCard"),
                (Border.BackgroundProperty, Res("RfCardBrush")), (Border.BorderBrushProperty, Brushes.Transparent),
                (Animatable.TransitionsProperty, Fade(Border.BackgroundProperty, 120)));
            Add(x => x.OfType<Border>().Class("layerCard").Class(":pointerover"), (Border.BackgroundProperty, Res("RfCardHoverBrush")));
            Add(x => x.OfType<Border>().Class("layerCard").Class("active"),
                (Border.BackgroundProperty, Res("RfCardActiveBrush")), (Border.BorderBrushProperty, Res("RfAccentBrush")));
            Add(x => x.OfType<Border>().Class("layerCard").Class("active").Class(":pointerover"),
                (Border.BackgroundProperty, Res("RfCardActiveHoverBrush")));

            // ---- macOS title-bar buttons (sidebar toggles): borderless, hover-only background ----
            Add(x => x.OfType<Button>().Class("titlebar"),
                (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                (TemplatedControl.PaddingProperty, new Thickness(0)), (Layoutable.WidthProperty, 30.0), (Layoutable.HeightProperty, 28.0),
                (Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
                (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)));

            // ---- fields: a soft accent halo around the focused field (the border itself turns accent via the resources) ----
            Add(x => x.OfType<TextBox>().Class(":focus").Template().OfType<Border>().Name("PART_BorderElement"),
                (Border.BoxShadowProperty, Res("RfFocusRing")));
            Add(x => x.OfType<TextBox>().Template().OfType<Border>().Name("PART_BorderElement"),
                (Animatable.TransitionsProperty, Fade(Border.BorderBrushProperty, 120)));

            // ---- numeric inputs: one field with the digits centred and slim stacked chevrons inside ----
            // Fluent draws two 34 px ▲▼ tiles beside the box, which left e.g. 12 px for the digits of
            // an 80 px R/G/B box; here the spinner is a 16 px column the field itself owns.
            Add(x => x.OfType<NumericUpDown>(),
                (NumericUpDown.TextAlignmentProperty, TextAlignment.Center),
                (NumericUpDown.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                (TextElement.FontFeaturesProperty, AppTheme.TabularDigits));
            Add(x => x.OfType<NumericUpDown>().Template().OfType<TextBox>().Name("PART_TextBox"),
                (TextBox.TextAlignmentProperty, TextAlignment.Center), (TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            // The inner text box draws nothing of its own: the spinner's border is the field.
            foreach (var state in new[] { ":focus", ":pointerover", ":disabled" })
            {
                Add(x => x.OfType<NumericUpDown>().Template().OfType<TextBox>().Name("PART_TextBox").Class(state).Template().OfType<Border>().Name("PART_BorderElement"),
                    (Border.BackgroundProperty, Brushes.Transparent), (Border.BorderBrushProperty, Brushes.Transparent),
                    (Border.BoxShadowProperty, default(BoxShadows)));
            }
            Add(x => x.OfType<ButtonSpinner>(), (TemplatedControl.TemplateProperty, SpinnerTemplate()));
            Add(x => x.OfType<ButtonSpinner>().Class(":pointerover"), (TemplatedControl.BorderBrushProperty, Res("RfFieldBorderHoverBrush")));
            Add(x => x.OfType<ButtonSpinner>().Class(":focus-within"), (TemplatedControl.BorderBrushProperty, Res("RfAccentBrush")));
            Add(x => x.OfType<ButtonSpinner>().Class(":focus-within").Template().OfType<Border>().Name("RfSpinnerBorder"),
                (Border.BoxShadowProperty, Res("RfFocusRing")));
            Add(x => x.OfType<RepeatButton>().Class("rf-spin"),
                (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                (TemplatedControl.PaddingProperty, new Thickness(0)), (TemplatedControl.CornerRadiusProperty, new CornerRadius(3)),
                (Layoutable.MinHeightProperty, 0.0), (Layoutable.MinWidthProperty, 0.0), (TemplatedControl.ForegroundProperty, Res("RfIconBrush")));
            Add(x => x.OfType<RepeatButton>().Class("rf-spin").Class(":pointerover").Presenter(),
                (ContentPresenter.BackgroundProperty, Res("RfIconHoverBackground")), (ContentPresenter.BorderBrushProperty, Brushes.Transparent),
                (ContentPresenter.ForegroundProperty, Res("RfAccentBrush")));
            Add(x => x.OfType<RepeatButton>().Class("rf-spin").Class(":pressed").Presenter(),
                (ContentPresenter.BackgroundProperty, Res("RfIconPressedBackground")), (ContentPresenter.ForegroundProperty, Res("RfAccentBrush")));
            // A chevron at its limit (e.g. ▼ at the minimum) fades out instead of turning into a grey box.
            Add(x => x.OfType<RepeatButton>().Class("rf-spin").Class(":disabled").Presenter(),
                (ContentPresenter.BackgroundProperty, Brushes.Transparent));
            Add(x => x.OfType<RepeatButton>().Class("rf-spin").Class(":disabled"), (Visual.OpacityProperty, 0.3));

            // ---- segmented tab strip (the Analysis panel): pills instead of headers with a pipe ----
            Add(x => x.OfType<TabControl>().Class("segmented").Descendant().OfType<TabItem>(),
                (TextElement.FontSizeProperty, AppTheme.FontCaption + 0.5), (Layoutable.MinHeightProperty, 26.0),
                (TemplatedControl.PaddingProperty, new Thickness(4, 3)), (Layoutable.MarginProperty, new Thickness(0)),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                (TemplatedControl.ForegroundProperty, Res("RfIconBrush")), (TextElement.FontWeightProperty, FontWeight.Medium));
            Add(x => x.OfType<TabControl>().Class("segmented").Descendant().OfType<TabItem>().Class(":selected"),
                (TemplatedControl.BackgroundProperty, Res("RfCardActiveBrush")), (TemplatedControl.ForegroundProperty, Res("RfAccentBrush")),
                (TextElement.FontWeightProperty, FontWeight.SemiBold));
            Add(x => x.OfType<TabControl>().Class("segmented").Descendant().OfType<TabItem>().Class(":selected").Template().OfType<Border>().Name("PART_SelectedPipe"),
                (Visual.IsVisibleProperty, false));
            Add(x => x.OfType<TabControl>().Class("segmented").Descendant().OfType<TabItem>().Class(":pointerover").Template().OfType<Border>().Name("PART_LayoutRoot"),
                (Border.BackgroundProperty, Res("RfCardHoverBrush")), (TextElement.ForegroundProperty, Res("RfIconHoverBrush")));
            Add(x => x.OfType<TabControl>().Class("segmented").Descendant().OfType<TabItem>().Class(":selected").Class(":pointerover").Template().OfType<Border>().Name("PART_LayoutRoot"),
                (Border.BackgroundProperty, Res("RfCardActiveHoverBrush")), (TextElement.ForegroundProperty, Res("RfAccentBrush")));

            // ---- list rows everywhere: comfortable height, rounded selection, text centred vertically ----
            Add(x => x.OfType<ListBoxItem>(),
                (TemplatedControl.PaddingProperty, new Thickness(10, 5)), (ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)));
            Add(x => x.OfType<ListBoxItem>().Presenter(), (ContentPresenter.CornerRadiusProperty, new CornerRadius(6)));

            // ---- segmented control (ListBox.segmented): a recessed track with a raised thumb on the choice ----
            Add(x => x.OfType<ListBox>().Class("segmented"),
                (TemplatedControl.BackgroundProperty, Res("RfCardBrush")), (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(8)), (TemplatedControl.PaddingProperty, new Thickness(2)));
            Add(x => x.OfType<ListBox>().Class("segmented").Descendant().OfType<ListBoxItem>(),
                (TemplatedControl.PaddingProperty, new Thickness(6, 4)), (Layoutable.MinHeightProperty, 0.0),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                (TextElement.FontSizeProperty, AppTheme.FontCaption + 0.5), (TextElement.FontWeightProperty, FontWeight.Medium),
                (TemplatedControl.ForegroundProperty, Res("RfIconBrush")));
            Add(x => x.OfType<ListBox>().Class("segmented").Descendant().OfType<ListBoxItem>().Presenter(),
                (ContentPresenter.CornerRadiusProperty, new CornerRadius(6)),
                (Animatable.TransitionsProperty, Fade(ContentPresenter.BackgroundProperty, 140)));
            foreach (var state in new[] { ":pointerover", ":pressed" })
            {
                Add(x => x.OfType<ListBox>().Class("segmented").Descendant().OfType<ListBoxItem>().Class(state).Presenter(),
                    (ContentPresenter.BackgroundProperty, Res("RfIconHoverBackground")),
                    (ContentPresenter.ForegroundProperty, Res("RfIconHoverBrush")));
            }
            // Fluent restyles a selected item separately when hovered, pressed or focused; cover each combination.
            foreach (var state in new[] { ":selected", ":pointerover", ":pressed", ":focus" })
            {
                Add(x => x.OfType<ListBox>().Class("segmented").Descendant().OfType<ListBoxItem>().Class(":selected").Class(state).Presenter(),
                    (ContentPresenter.ForegroundProperty, Res("RfTextPrimaryBrush")),
                    (ContentPresenter.BoxShadowProperty, BoxShadows.Parse("0 1 2 0 #33000000")));
            }
            Add(x => x.OfType<ListBox>().Class("segmented").Descendant().OfType<ListBoxItem>().Class(":selected"),
                (TextElement.FontWeightProperty, FontWeight.SemiBold));

            // ---- chips: compact preset buttons ----
            Add(x => x.OfType<Button>().Class("chip"),
                (TemplatedControl.PaddingProperty, new Thickness(0, 2)), (Layoutable.MinHeightProperty, 22.0),
                (TemplatedControl.CornerRadiusProperty, new CornerRadius(11)), (TextElement.FontSizeProperty, AppTheme.FontCaption),
                (TextElement.FontFeaturesProperty, AppTheme.TabularDigits));
            Add(x => x.OfType<Button>().Class("chip").Class(":pointerover").Presenter(),
                (ContentPresenter.BorderBrushProperty, Res("RfAccentBrush")), (ContentPresenter.ForegroundProperty, Res("RfAccentBrush")));

            // ---- disclosure: a borderless "› More options" toggle ----
            Add(x => x.OfType<Button>().Class("disclosure"),
                (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                (TemplatedControl.PaddingProperty, new Thickness(2, 3, 6, 3)), (Layoutable.MinHeightProperty, 24.0),
                (TemplatedControl.ForegroundProperty, Res("RfIconBrush")), (TextElement.FontSizeProperty, AppTheme.FontCaption + 0.5));
            Add(x => x.OfType<Button>().Class("disclosure").Class(":pointerover").Presenter(),
                (ContentPresenter.BackgroundProperty, Brushes.Transparent), (ContentPresenter.ForegroundProperty, Res("RfAccentBrush")));

            // ---- callouts: a tinted, rounded note (hints, results) ----
            Add(x => x.OfType<Border>().Class("callout"),
                (Border.BackgroundProperty, Res("RfCalloutBrush")), (Border.CornerRadiusProperty, new CornerRadius(8)),
                (Decorator.PaddingProperty, new Thickness(10, 8)));
            Add(x => x.OfType<Border>().Class("callout").Class("warn"), (Border.BackgroundProperty, Res("RfWarnCalloutBrush")));
            // Stat tiles: a muted caption over a large tabular number.
            Add(x => x.OfType<Border>().Class("stat"),
                (Border.BackgroundProperty, Res("RfCardBrush")), (Border.CornerRadiusProperty, new CornerRadius(8)),
                (Decorator.PaddingProperty, new Thickness(9, 6)));

            // ---- quieter GridSplitters ----
            Add(x => x.OfType<GridSplitter>(), (TemplatedControl.BackgroundProperty, Brushes.Transparent));

            return styles;
        }

        /// <summary>Fluent paints hover / pressed / disabled on the template's presenter, so they are restyled there.</summary>
        private static Selector Presenter(this Selector selector) => selector.Template().OfType<ContentPresenter>().Name("PART_ContentPresenter");

        private static Transitions Fade(AvaloniaProperty property, int milliseconds) =>
            new() { new BrushTransition { Property = property, Duration = TimeSpan.FromMilliseconds(milliseconds) } };

        private static FuncControlTemplate<RepeatButton> TrackPart(string brushKey) => new FuncControlTemplate<RepeatButton>((_, _) =>
        {
            var line = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center };
            line.Bind(Border.BackgroundProperty, line.GetResourceObservable(brushKey));
            return new Grid { Background = Brushes.Transparent, Children = { line } }; // full-height hit area
        });

        private static readonly Geometry ChevronUp = Geometry.Parse("M0,4 L3.5,0.5 L7,4");
        private static readonly Geometry ChevronDown = Geometry.Parse("M0,0.5 L3.5,4 L7,0.5");

        /// <summary>
        /// ButtonSpinner (inside every NumericUpDown): the field's border and background, the content,
        /// and a slim column of two stacked chevrons on the right that fills the field's height.
        /// </summary>
        private static FuncControlTemplate<ButtonSpinner> SpinnerTemplate() => new FuncControlTemplate<ButtonSpinner>((spinner, scope) =>
        {
            RepeatButton Arrow(string name, Geometry chevron)
            {
                var glyph = new Avalonia.Controls.Shapes.Path
                {
                    Data = chevron,
                    StrokeThickness = 1.4,
                    StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round,
                    Width = 7,
                    Height = 4.5,
                };
                glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, glyph.GetObservable(TextElement.ForegroundProperty));
                var button = new RepeatButton
                {
                    Name = name,
                    Content = glyph,
                    Focusable = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                };
                button.Classes.Add("rf-spin");
                return button.RegisterInNameScope(scope);
            }

            var increase = Arrow("PART_IncreaseButton", ChevronUp);
            var decrease = Arrow("PART_DecreaseButton", ChevronDown);
            Grid.SetRow(decrease, 1);
            var arrows = new Grid
            {
                RowDefinitions = new RowDefinitions("*,*"),
                Width = 16,
                Margin = new Thickness(0, 3, 3, 3),
                Children = { increase, decrease },
            };
            arrows.Bind(Visual.IsVisibleProperty, spinner.GetObservable(ButtonSpinner.ShowButtonSpinnerProperty));
            Grid.SetColumn(arrows, 1);

            var content = new ContentPresenter { Name = "PART_ContentPresenter" }.RegisterInNameScope(scope);
            content.Bind(ContentPresenter.ContentProperty, spinner.GetObservable(ContentControl.ContentProperty));
            content.Bind(ContentPresenter.ContentTemplateProperty, spinner.GetObservable(ContentControl.ContentTemplateProperty));
            content.Bind(ContentPresenter.PaddingProperty, spinner.GetObservable(TemplatedControl.PaddingProperty));
            content.Bind(ContentPresenter.HorizontalContentAlignmentProperty, spinner.GetObservable(ContentControl.HorizontalContentAlignmentProperty));
            content.Bind(ContentPresenter.VerticalContentAlignmentProperty, spinner.GetObservable(ContentControl.VerticalContentAlignmentProperty));

            var border = new Border
            {
                Name = "RfSpinnerBorder",
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { content, arrows } },
                Transitions = Fade(Border.BorderBrushProperty, 120),
            }.RegisterInNameScope(scope);
            border.Bind(Border.BackgroundProperty, spinner.GetObservable(TemplatedControl.BackgroundProperty));
            border.Bind(Border.BorderBrushProperty, spinner.GetObservable(TemplatedControl.BorderBrushProperty));
            border.Bind(Border.BorderThicknessProperty, spinner.GetObservable(TemplatedControl.BorderThicknessProperty));
            border.Bind(Border.CornerRadiusProperty, spinner.GetObservable(TemplatedControl.CornerRadiusProperty));
            return border;
        });

        private static FuncControlTemplate<Thumb> ThumbTemplate() => new FuncControlTemplate<Thumb>((_, _) =>
        {
            // A 12 px accent dot with a light ring and a soft shadow, centred in the thumb's hit area.
            var dot = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(2),
                BoxShadow = BoxShadows.Parse("0 1 2 0 #50000000"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("RfAccentBrush"));
            dot.Bind(Border.BorderBrushProperty, dot.GetResourceObservable("RfThumbRingBrush"));
            return new Grid { Background = Brushes.Transparent, Children = { dot } };
        });
    }
}
