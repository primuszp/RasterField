using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Shapes = Avalonia.Controls.Shapes;

namespace RasterField
{
    /// <summary>
    /// A small, curated set of semantic colours for the app's chrome — window/panel backgrounds,
    /// bars, borders, text, the raster canvas backdrop — with a distinct light and dark palette.
    /// The one central place the app's look lives, instead of colours hardcoded ad hoc at each
    /// call site (which is how a UI silently breaks the moment a user's system is in a different
    /// theme than whoever wrote the hardcoded value assumed). Read <see cref="IsDark"/> or any of
    /// the brush properties fresh wherever you need them — they always reflect the current
    /// <see cref="Application.ActualThemeVariant"/>.
    /// </summary>
    public static class AppTheme
    {
        /// <summary><see langword="true"/> when the effective theme (system-followed or user-forced) is dark.</summary>
        public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

        /// <summary>One semantic colour in both themes; <see cref="Now"/> is the brush for the current one.</summary>
        internal sealed class Pair
        {
            public Pair(uint dark, uint light) { Dark = new SolidColorBrush(dark); Light = new SolidColorBrush(light); }
            public SolidColorBrush Dark { get; }
            public SolidColorBrush Light { get; }
            public IBrush Now => IsDark ? Dark : Light;
        }

        // One calm palette: cool slate neutrals plus a single muted teal accent, which sits well
        // next to the earth/green/blue colours of elevation palettes without competing with them.
        internal static readonly Pair WindowPair = new(0xFF15181D, 0xFFECEFF2);
        internal static readonly Pair PanelPair = new(0xFF1B1F25, 0xFFFAFBFC);
        internal static readonly Pair BarPair = new(0xFF232830, 0xFFECEFF3);
        internal static readonly Pair BorderPair = new(0xFF2E343E, 0xFFD6DBE1);
        internal static readonly Pair TextPrimaryPair = new(0xFFE2E5EA, 0xFF1F2630);
        internal static readonly Pair TextSecondaryPair = new(0xFF8B94A2, 0xFF626C7A);
        internal static readonly Pair AccentPair = new(0xFF4FB3A9, 0xFF1A7B72);
        private static readonly Pair ScrimPair = new(0x960B0D10, 0x5A1F2630);
        private static readonly Pair CanvasPair = new(0xFF111418, 0xFFDCE1E6);

        /// <summary>The window's own backdrop, behind every panel.</summary>
        public static IBrush WindowBackground => WindowPair.Now;

        /// <summary>A raised panel's background (the side panel, dialogs' content areas).</summary>
        public static IBrush PanelBackground => PanelPair.Now;

        /// <summary>A slightly-off-window bar's background (status bar, floating toolbars).</summary>
        public static IBrush BarBackground => BarPair.Now;

        /// <summary>Hairline borders and dividers.</summary>
        public static IBrush Border => BorderPair.Now;

        /// <summary>Primary (high-emphasis) text.</summary>
        public static IBrush TextPrimary => TextPrimaryPair.Now;

        /// <summary>Secondary (de-emphasised, e.g. captions/hints) text.</summary>
        public static IBrush TextSecondary => TextSecondaryPair.Now;

        /// <summary>A dimming scrim behind a modal-ish overlay (the busy indicator).</summary>
        public static IBrush OverlayScrim => ScrimPair.Now;

        /// <summary>The raster canvas's own backdrop, showing through where no data is loaded/no-data cells are transparent.</summary>
        public static IBrush CanvasBackground => CanvasPair.Now;

        /// <summary>The app's accent colour — used sparingly, for "this is the one that's selected/active" borders and similar emphasis.</summary>
        public static IBrush Accent => AccentPair.Now;

        /// <summary>A fixed, moderately-saturated red for destructive actions (e.g. "remove"), legible on either theme.</summary>
        public static IBrush Danger { get; } = new SolidColorBrush(0xFFD96C6C);

        // ---- typography ------------------------------------------------------------------
        // A small, fixed scale: body 12.5, captions 11, section labels 10.5 (upper-case, tracked).

        /// <summary>
        /// Fixed-width text (ERS headers, matrices, tables): the platform's own monospaced face —
        /// Menlo on macOS, Consolas on Windows, DejaVu Sans Mono on Linux — rather than the generic
        /// "monospace", which macOS does not resolve and silently replaces with a proportional font.
        /// </summary>
        public static FontFamily MonospaceFont { get; } = new FontFamily("Menlo, Consolas, DejaVu Sans Mono, Liberation Mono, monospace");

        /// <summary>Digits of equal width, for numbers that change or line up in columns.</summary>
        public static FontFeatureCollection TabularDigits { get; } = new() { FontFeature.Parse("tnum") };

        /// <summary>Body text size (controls, menus, cards).</summary>
        public const double FontBody = 12.5;

        /// <summary>Captions, hints, secondary values.</summary>
        public const double FontCaption = 11;

        /// <summary>Upper-case section labels in the side panels.</summary>
        public const double FontSection = 10.5;

        /// <summary>A tracked, upper-case, muted section label.</summary>
        public static TextBlock SectionLabel(string text) => Muted(new TextBlock
        {
            Text = text.ToUpper(System.Globalization.CultureInfo.CurrentCulture),
            FontSize = FontSection,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = 0.8,
            Margin = new Thickness(0, 14, 0, 5),
        });

        /// <summary>Secondary text colour bound to the theme, so it follows a live light / dark switch.</summary>
        private static TextBlock Muted(TextBlock text)
        {
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("RfTextSecondaryBrush"));
            return text;
        }

        /// <summary>Stroked line icons on a 14 × 14 grid (drawn, so they sit exactly centred, unlike font fallback glyphs).</summary>
        public static class Icons
        {
            public static readonly Geometry Rising = Geometry.Parse("M2.5,11.5 L11.5,2.5 M5.5,2.5 H11.5 V8.5");
            public static readonly Geometry Falling = Geometry.Parse("M2.5,2.5 L11.5,11.5 M11.5,5.5 V11.5 H5.5");
            public static readonly Geometry ChevronRight = Geometry.Parse("M5,2.5 L9.5,7 L5,11.5");
            public static readonly Geometry Target = Geometry.Parse("M7,0.5 V3.5 M7,10.5 V13.5 M0.5,7 H3.5 M10.5,7 H13.5 M7,2.8 A4.2,4.2 0 1 1 6.99,2.8");
            public static readonly Geometry Close = Geometry.Parse("M3,3 L11,11 M11,3 L3,11");
            public static readonly Geometry Ruler = Geometry.Parse("M1.5,9.5 L9.5,1.5 L12.5,4.5 L4.5,12.5 Z M4,7 L5.5,8.5 M6,5 L7.5,6.5 M8,3 L9.5,4.5");
            public static readonly Geometry Polygon = Geometry.Parse("M2,4.5 L7,1.5 L12.5,5 L10.5,12 L3,11 Z");
            public static readonly Geometry Profile = Geometry.Parse("M1,11 L4.5,6 L7,8.5 L10,3 L13,7 M1,13 H13");
            public static readonly Geometry Layers = Geometry.Parse("M7,1.5 L12.5,4.5 L7,7.5 L1.5,4.5 Z M1.5,7.5 L7,10.5 L12.5,7.5 M1.5,10 L7,13 L12.5,10");
            public static readonly Geometry Raster = Geometry.Parse("M1.5,1.5 H12.5 V12.5 H1.5 Z M1.5,7 H12.5 M7,1.5 V12.5");
            public static readonly Geometry Derived = Geometry.Parse("M3,2 V8.5 H11 M8,5.5 L11,8.5 L8,11.5");
            public static readonly Geometry NeutralLine = Geometry.Parse("M1,13 C5,13 5,8 7,7 S9,1 13,1 M1,8 C3,8 4,5.5 4.5,1 M9.5,13 C10,9.5 11,7 13,6.5");
            public static readonly Geometry Crop = Geometry.Parse("M3.5,0.5 V10.5 H13.5 M0.5,3.5 H10.5 V13.5");
            public static readonly Geometry Undo = Geometry.Parse("M5,2 L2,5 L5,8 M2,5 H8.5 A3.5,3.5 0 0 1 8.5,12 H5");
            public static readonly Geometry Redo = Geometry.Parse("M9,2 L12,5 L9,8 M12,5 H5.5 A3.5,3.5 0 0 0 5.5,12 H9");
            public static readonly Geometry Pause = Geometry.Parse("M4.5,2.5 V11.5 M9.5,2.5 V11.5");
            public static readonly Geometry Play = Geometry.Parse("M4,2.5 L11.5,7 L4,11.5 Z");
            public static readonly Geometry OtherEnd = Geometry.Parse("M4,4.5 L1.5,7 L4,9.5 M10,4.5 L12.5,7 L10,9.5 M1.5,7 H12.5");
            public static readonly Geometry Follow = Geometry.Parse("M1,12.5 C4,12.5 3.5,8.5 7,8 M7,1.5 L12.5,6.5 L9.5,7 L8,10 Z");
            public static readonly Geometry HalfStep = Geometry.Parse("M1.5,4 V10 M12.5,4 V10 M7,5 V9 M1.5,7 H7");
            public static readonly Geometry Buffer = Geometry.Parse("M4,10 L10,4 M1.8,7.8 L7.8,1.8 A3.1,3.1 0 0 1 12.2,6.2 L6.2,12.2 A3.1,3.1 0 0 1 1.8,7.8");
            public static readonly Geometry Fit = Geometry.Parse("M1.5,5 V1.5 H5 M9,1.5 H12.5 V5 M12.5,9 V12.5 H9 M5,12.5 H1.5 V9");
            public static readonly Geometry Plus = Geometry.Parse("M7,2 V12 M2,7 H12");
            public static readonly Geometry Minus = Geometry.Parse("M2,7 H12");
        }

        /// <summary>A stroked icon that takes the surrounding text colour.</summary>
        public static Shapes.Path Icon(Geometry data, double size = 14, double stroke = 1.5)
        {
            var path = new Shapes.Path
            {
                Data = data,
                Width = 14,
                Height = 14,
                Stretch = Stretch.None,
                StrokeThickness = stroke,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            if (size != 14) path.RenderTransform = new ScaleTransform(size / 14, size / 14);
            path.Bind(Shapes.Shape.StrokeProperty, path.GetObservable(TextElement.ForegroundProperty));
            return path;
        }

        /// <summary>An icon and a label side by side, both centred on the same line.</summary>
        public static StackPanel IconLabel(Geometry icon, string text, FontWeight? weight = null) => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Icon(icon),
                new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = weight ?? FontWeight.Normal },
            },
        };

        /// <summary>A small caption above a control.</summary>
        public static TextBlock Caption(string text) => Muted(new TextBlock
        {
            Text = text,
            FontSize = FontCaption,
            Margin = new Thickness(0, 4, 0, 2),
        });
    }

    /// <summary>The app's theme preference — "System" follows the OS light/dark setting live.</summary>
    public enum ThemeMode { System, Light, Dark }

    internal static class ThemeModeExtensions
    {
        public static ThemeVariant ToVariant(this ThemeMode mode) => mode switch
        {
            ThemeMode.Light => ThemeVariant.Light,
            ThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }
}
