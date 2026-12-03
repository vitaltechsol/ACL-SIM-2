using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ACL_SIM_2.Views.Controls
{
    /// <summary>
    /// A compact one-line setting row: label, −/+ stepper buttons (hold to repeat) around a
    /// modern slider, and an editable value box. Optional description line underneath.
    /// <see cref="Value"/> binds two-way by default.
    /// </summary>
    public partial class SettingSlider : UserControl
    {
        public SettingSlider()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshAll();
        }

        #region Dependency properties

        public static readonly DependencyProperty LabelProperty =
            DependencyProperty.Register(nameof(Label), typeof(string), typeof(SettingSlider), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingSlider),
                new PropertyMetadata(null, (d, _) => ((SettingSlider)d).RefreshDescription()));

        public static readonly DependencyProperty UnitProperty =
            DependencyProperty.Register(nameof(Unit), typeof(string), typeof(SettingSlider),
                new PropertyMetadata(string.Empty, (d, _) => ((SettingSlider)d).RefreshCaptions()));

        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register(nameof(Value), typeof(double), typeof(SettingSlider),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    (d, _) => ((SettingSlider)d).RefreshValue()));

        public static readonly DependencyProperty MinimumProperty =
            DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(SettingSlider),
                new PropertyMetadata(0.0, (d, _) => ((SettingSlider)d).RefreshAll()));

        public static readonly DependencyProperty MaximumProperty =
            DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(SettingSlider),
                new PropertyMetadata(100.0, (d, _) => ((SettingSlider)d).RefreshAll()));

        /// <summary>Amount the −/+ buttons and arrow keys change the value by.</summary>
        public static readonly DependencyProperty StepProperty =
            DependencyProperty.Register(nameof(Step), typeof(double), typeof(SettingSlider), new PropertyMetadata(1.0));

        /// <summary>Amount PageUp/PageDown change the value by.</summary>
        public static readonly DependencyProperty LargeStepProperty =
            DependencyProperty.Register(nameof(LargeStep), typeof(double), typeof(SettingSlider), new PropertyMetadata(10.0));

        /// <summary>Interval the slider snaps to while dragging (0 = use <see cref="Step"/>).</summary>
        public static readonly DependencyProperty SnapIntervalProperty =
            DependencyProperty.Register(nameof(SnapInterval), typeof(double), typeof(SettingSlider), new PropertyMetadata(1.0));

        public static readonly DependencyProperty IsSnapEnabledProperty =
            DependencyProperty.Register(nameof(IsSnapEnabled), typeof(bool), typeof(SettingSlider), new PropertyMetadata(true));

        /// <summary>Number of decimals shown and accepted in the value box.</summary>
        public static readonly DependencyProperty DecimalsProperty =
            DependencyProperty.Register(nameof(Decimals), typeof(int), typeof(SettingSlider),
                new PropertyMetadata(0, (d, _) => ((SettingSlider)d).RefreshAll()));

        /// <summary>Optional caption under the left end of the track (defaults to the minimum).</summary>
        public static readonly DependencyProperty MinLabelProperty =
            DependencyProperty.Register(nameof(MinLabel), typeof(string), typeof(SettingSlider),
                new PropertyMetadata(null, (d, _) => ((SettingSlider)d).RefreshCaptions()));

        /// <summary>Optional caption under the right end of the track (defaults to the maximum).</summary>
        public static readonly DependencyProperty MaxLabelProperty =
            DependencyProperty.Register(nameof(MaxLabel), typeof(string), typeof(SettingSlider),
                new PropertyMetadata(null, (d, _) => ((SettingSlider)d).RefreshCaptions()));

        /// <summary>Width of the label column, so rows in a card line up.</summary>
        public static readonly DependencyProperty LabelWidthProperty =
            DependencyProperty.Register(nameof(LabelWidth), typeof(GridLength), typeof(SettingSlider),
                new PropertyMetadata(new GridLength(170)));

        public GridLength LabelWidth { get => (GridLength)GetValue(LabelWidthProperty); set => SetValue(LabelWidthProperty, value); }
        public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
        public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
        public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
        public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
        public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
        public double LargeStep { get => (double)GetValue(LargeStepProperty); set => SetValue(LargeStepProperty, value); }
        public double SnapInterval { get => (double)GetValue(SnapIntervalProperty); set => SetValue(SnapIntervalProperty, value); }
        public bool IsSnapEnabled { get => (bool)GetValue(IsSnapEnabledProperty); set => SetValue(IsSnapEnabledProperty, value); }
        public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
        public string? MinLabel { get => (string?)GetValue(MinLabelProperty); set => SetValue(MinLabelProperty, value); }
        public string? MaxLabel { get => (string?)GetValue(MaxLabelProperty); set => SetValue(MaxLabelProperty, value); }

        #endregion

        #region Value handling

        private string Format(double v) => v.ToString("F" + Math.Max(0, Decimals), CultureInfo.CurrentCulture);

        private double Normalize(double v)
        {
            v = Math.Round(v, Math.Clamp(Decimals, 0, 15));
            return Math.Clamp(v, Minimum, Math.Max(Minimum, Maximum));
        }

        private void Nudge(double delta)
        {
            // Snap to the step grid so repeated presses land on clean values.
            double step = Math.Abs(delta);
            double target = step > 0 ? Math.Round((Value + delta) / step) * step : Value + delta;
            Value = Normalize(target);
        }

        private void DecreaseButton_Click(object sender, RoutedEventArgs e) => Nudge(-Step);
        private void IncreaseButton_Click(object sender, RoutedEventArgs e) => Nudge(Step);

        private void CommitTypedValue()
        {
            var text = ValueBox.Text.Trim();
            if (!string.IsNullOrEmpty(Unit))
                text = text.Replace(Unit.Trim(), string.Empty).Trim();

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) ||
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                Value = Normalize(parsed);
            }

            // Always re-render so invalid or out-of-range input snaps back to the real value.
            RefreshValue(force: true);
        }

        private void ValueBox_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    CommitTypedValue();
                    ValueBox.SelectAll();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    RefreshValue(force: true);
                    ValueBox.SelectAll();
                    e.Handled = true;
                    break;
                case Key.Up:
                    CommitTypedValue();
                    Nudge(Step);
                    RefreshValue(force: true);
                    ValueBox.SelectAll();
                    e.Handled = true;
                    break;
                case Key.Down:
                    CommitTypedValue();
                    Nudge(-Step);
                    RefreshValue(force: true);
                    ValueBox.SelectAll();
                    e.Handled = true;
                    break;
            }
        }

        private void ValueBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            CommitTypedValue();
            ValuePill.BorderBrush = (System.Windows.Media.Brush)FindResource("InputBorderBrush");
        }

        private void ValueBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ValueBox.SelectAll();
            ValuePill.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush");
        }

        // Select-all on first click instead of placing the caret.
        private void ValueBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!ValueBox.IsKeyboardFocusWithin)
            {
                ValueBox.Focus();
                e.Handled = true;
            }
        }

        #endregion

        #region Visual refresh

        private void RefreshAll()
        {
            RefreshValue();
            RefreshCaptions();
            RefreshDescription();
        }

        private void RefreshValue(bool force = false)
        {
            if (ValueBox == null) return;
            if (force || !ValueBox.IsKeyboardFocusWithin)
                ValueBox.Text = Format(Value);

            DecreaseButton.IsEnabled = Value > Minimum;
            IncreaseButton.IsEnabled = Value < Maximum;
        }

        private void RefreshCaptions()
        {
            if (MinCaption == null) return;
            string unit = string.IsNullOrEmpty(Unit) ? string.Empty : (Unit == "%" ? "%" : " " + Unit);

            // End captions only when explicit labels are given; the numeric range lives in the tooltip.
            MinCaption.Text = MinLabel ?? string.Empty;
            MaxCaption.Text = MaxLabel ?? string.Empty;
            CaptionRow.Visibility = MinLabel != null || MaxLabel != null ? Visibility.Visible : Visibility.Collapsed;
            PART_Slider.ToolTip = $"Range {Format(Minimum)}{unit} – {Format(Maximum)}{unit}";
        }

        private void RefreshDescription()
        {
            if (DescriptionText == null) return;
            DescriptionText.Visibility = string.IsNullOrWhiteSpace(Description) ? Visibility.Collapsed : Visibility.Visible;
        }

        #endregion
    }
}
