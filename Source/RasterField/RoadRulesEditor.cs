using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RasterField.Rasters;
using static RasterField.L;

namespace RasterField
{
    /// <summary>Fields for <see cref="RoadRules"/>; choosing a design speed fills in its limits, and every value can still be changed.</summary>
    internal sealed class RoadRulesEditor : StackPanel
    {
        private readonly ComboBox _speed = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        internal readonly NumericUpDown Radius, Switchback, Transition, Straight, MaximumGrade, CurveGrade, MinimumGrade, Crest, Sag, Earthwork, Platform, CutSlope, FillSlope;
        private bool _filling;

        public RoadRulesEditor(double smallestRadius)
        {
            Spacing = 6;
            _speed.ItemsSource = new[] { T("Custom") }.Concat(RoadRules.DesignSpeeds.Select(d => $"{d.Speed} km/h")).ToArray();
            Children.Add(Dialogs.Captioned(T("Design speed"), _speed));
            Children.Add(AppTheme.SectionLabel(T("Curves")));
            Radius = Add("Curve radius (m)", 30, 1, smallestRadius, tip: "Smallest radius of a curve.");
            Switchback = Add("Switchback radius (m)", 12, 1, tip: "0: the same as the curve radius.");
            Transition = Add("Transition A (m)", 21, 1, tip: "Clothoid parameter, A² = L·R. 0: arcs only.");
            Straight = Add("Straight (m)", 0, 5, tip: "Shortest straight between two curves.");
            Children.Add(AppTheme.SectionLabel(T("Grade")));
            MaximumGrade = Add("Largest grade (%)", 11, 0.5m, maximum: 100);
            CurveGrade = Add("Less in curves (%)", 30, 5, maximum: 100, tip: "30: below a 100 m radius only 70% of the largest grade is allowed.");
            MinimumGrade = Add("Smallest grade (%)", 0.5m, 0.1m, maximum: 100, tip: "Needed for drainage.");
            Crest = Add("Crest radius (m)", 160, 10, tip: "Rounds the grade line where it bends down. 0: no rounding.");
            Sag = Add("Sag radius (m)", 250, 10, tip: "Rounds the grade line where it bends up. 0: no rounding.");
            Children.Add(AppTheme.SectionLabel(T("Earthwork")));
            Earthwork = Add("Cut or fill (m)", 5, 0.5m, tip: "Largest height difference from the terrain.");
            Platform = Add("Platform width (m)", 8, 0.5m, maximum: 100, tip: "For the cut and fill volumes. 0: no volumes.");
            CutSlope = Add("Cut slope 1 : n", 1.5m, 0.25m, maximum: 20, tip: "Metres sideways per metre of height. 0: wall.");
            FillSlope = Add("Fill slope 1 : n", 1.5m, 0.25m, maximum: 20, tip: "Metres sideways per metre of height. 0: wall.");
            Children.Add(Dialogs.Hint(T("0: rule off. Check the values against the standard in force.")));
            _speed.SelectionChanged += (_, _) =>
            {
                if (_speed.SelectedIndex < 1) return;
                var d = RoadRules.DesignSpeeds[_speed.SelectedIndex - 1];
                _filling = true;
                Radius.Value = (decimal)d.Radius; Transition.Value = (decimal)d.Transition; MaximumGrade.Value = (decimal)d.Grade;
                CurveGrade.Value = 30; MinimumGrade.Value = 0.5m; Crest.Value = (decimal)d.Crest; Sag.Value = (decimal)d.Sag;
                _filling = false;
            };
            _speed.SelectedIndex = 1;
            foreach (var box in new[] { Radius, Transition, MaximumGrade, CurveGrade, MinimumGrade, Crest, Sag })
                box.ValueChanged += (_, _) => { if (!_filling) _speed.SelectedIndex = 0; };
        }

        private NumericUpDown Add(string label, decimal value, decimal increment, double minimum = 0, decimal maximum = 10000, string? tip = null)
        {
            var box = new NumericUpDown { Value = value, Minimum = (decimal)minimum, Maximum = maximum, Increment = increment, FormatString = "0.##", Width = 100 };
            Grid.SetColumn(box, 1);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(new TextBlock { Text = T(label), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(box);
            Avalonia.Automation.AutomationProperties.SetName(box, T(label));
            if (tip != null) ToolTip.SetTip(row, T(tip));
            Children.Add(row);
            return box;
        }

        public RoadRules Rules
        {
            get
            {
                static double Get(NumericUpDown box) => (double)(box.Value ?? 0);
                return new RoadRules
                {
                    MinimumRadius = Get(Radius), SwitchbackRadius = Get(Switchback), TransitionParameter = Get(Transition), MinimumStraight = Get(Straight),
                    MaximumGradePercent = Get(MaximumGrade), CurveGradeReductionPercent = Get(CurveGrade), MinimumGradePercent = Get(MinimumGrade), CrestRadius = Get(Crest), SagRadius = Get(Sag), MaximumEarthwork = Get(Earthwork),
                    PlatformWidth = Get(Platform), CutSlope = Get(CutSlope), FillSlope = Get(FillSlope),
                };
            }
            set
            {
                Radius.Value = (decimal)value.MinimumRadius; Switchback.Value = (decimal)value.SwitchbackRadius; Transition.Value = (decimal)value.TransitionParameter; Straight.Value = (decimal)value.MinimumStraight;
                MaximumGrade.Value = (decimal)value.MaximumGradePercent; CurveGrade.Value = (decimal)value.CurveGradeReductionPercent; MinimumGrade.Value = (decimal)value.MinimumGradePercent; Crest.Value = (decimal)value.CrestRadius; Sag.Value = (decimal)value.SagRadius; Earthwork.Value = (decimal)value.MaximumEarthwork;
                Platform.Value = (decimal)value.PlatformWidth; CutSlope.Value = (decimal)value.CutSlope; FillSlope.Value = (decimal)value.FillSlope;
            }
        }
    }
}
