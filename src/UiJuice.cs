using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MaydayModManager;

public enum JuiceKind { Secondary, Primary, Danger, Chrome, Navigation, Toggle }

public static class UiJuice
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(UiJuice), new PropertyMetadata(false, Attach));
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(JuiceKind), typeof(UiJuice), new PropertyMetadata(JuiceKind.Secondary));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(Motion), typeof(UiJuice));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);
    public static JuiceKind GetKind(DependencyObject element) => (JuiceKind)element.GetValue(KindProperty);
    public static void SetKind(DependencyObject element, JuiceKind value) => element.SetValue(KindProperty, value);

    internal static TimeSpan ToggleSettleTime => SystemParameters.ClientAreaAnimation
        ? TimeSpan.FromMilliseconds(180) : TimeSpan.Zero;

    internal static void Reject(ButtonBase button) => (button.GetValue(StateProperty) as Motion)?.Shake();

    private static void Attach(DependencyObject element, DependencyPropertyChangedEventArgs change)
    {
        if (element is not ButtonBase button) return;
        if (button.GetValue(StateProperty) is Motion previous) previous.Detach();
        button.SetValue(StateProperty, (bool)change.NewValue ? new Motion(button) : null);
    }

    private readonly record struct Palette(Color Background, Color Border, Color Foreground);

    private sealed class Motion
    {
        private static readonly DependencyPropertyDescriptor Pressed = DependencyPropertyDescriptor.FromProperty(
            ButtonBase.IsPressedProperty, typeof(ButtonBase));
        private static readonly Color Clear = Color.FromArgb(0, 248, 242, 228);
        private static readonly Color Ink = Color.FromRgb(35, 50, 84);
        private static readonly Color Soft = Color.FromRgb(91, 102, 128);
        private static readonly Color Teal = Color.FromRgb(31, 138, 143);
        private static readonly Color DeepTeal = Color.FromRgb(19, 97, 102);
        private static readonly Color HoverTeal = Color.FromRgb(66, 157, 161);
        private static readonly Color PaperDk = Color.FromRgb(237, 227, 205);
        private static readonly Color PaperDeep = Color.FromRgb(226, 212, 182);
        private static readonly Color HoverPaper = Color.FromRgb(245, 236, 216);
        private static readonly Color Red = Color.FromRgb(216, 67, 58);
        private static readonly Color DeepRed = Color.FromRgb(158, 43, 38);
        private static readonly Color Off = Color.FromRgb(181, 178, 168);

        private readonly ButtonBase button;
        private readonly ScaleTransform scaleTransform = new();
        private readonly TranslateTransform offset = new();
        private readonly TranslateTransform knobTransform = new();
        private readonly SolidColorBrush background = new();
        private readonly SolidColorBrush border = new();
        private readonly SolidColorBrush foreground = new();
        private Spring scale = new(1);
        private Spring knob = new(0);
        private Spring shake = new(0);
        private Spring squash = new(0);
        private Palette target;
        private TimeSpan? lastFrame;
        private double releaseRemaining;
        private bool rendering;
        private bool loaded;

        internal Motion(ButtonBase button)
        {
            this.button = button;
            button.Loaded += Load;
            button.Unloaded += Unload;
            if (button.IsLoaded) Load(button, new RoutedEventArgs());
        }

        private void Load(object sender, RoutedEventArgs args)
        {
            button.ApplyTemplate();
            if (loaded || button.Template?.FindName("Frame", button) is not Border frame) return;
            frame.RenderTransformOrigin = new Point(0.5, 0.5);
            frame.RenderTransform = new TransformGroup { Children = { scaleTransform, offset } };
            frame.Background = background;
            frame.BorderBrush = border;
            button.SetCurrentValue(Control.ForegroundProperty, foreground);
            if (button.Template.FindName("Knob", button) is FrameworkElement ellipse)
                ellipse.RenderTransform = knobTransform;

            loaded = true;
            button.MouseEnter += OnMouseEnter;
            button.MouseLeave += OnMouseLeave;
            button.IsKeyboardFocusedChanged += OnVisualState;
            button.IsEnabledChanged += OnVisualState;
            button.Click += OnClick;
            Pressed.AddValueChanged(button, OnPress);
            if (button is ToggleButton toggle)
            {
                toggle.Checked += OnToggle;
                toggle.Unchecked += OnToggle;
            }
            UpdateTarget();
            ApplyRestingState();
        }

        private void Unload(object sender, RoutedEventArgs args)
        {
            if (!loaded) return;
            loaded = false;
            Stop();
            button.MouseEnter -= OnMouseEnter;
            button.MouseLeave -= OnMouseLeave;
            button.IsKeyboardFocusedChanged -= OnVisualState;
            button.IsEnabledChanged -= OnVisualState;
            button.Click -= OnClick;
            Pressed.RemoveValueChanged(button, OnPress);
            if (button is ToggleButton toggle)
            {
                toggle.Checked -= OnToggle;
                toggle.Unchecked -= OnToggle;
            }
        }

        internal void Detach()
        {
            Unload(button, new RoutedEventArgs());
            button.Loaded -= Load;
            button.Unloaded -= Unload;
        }

        private void OnMouseEnter(object sender, MouseEventArgs args)
        {
            if (button.IsEnabled) UiSound.Play(UiSound.Cue.Hover);
            Refresh();
        }

        private void OnMouseLeave(object sender, MouseEventArgs args) => Refresh();

        private void OnPress(object? sender, EventArgs args)
        {
            if (button.IsPressed)
            {
                releaseRemaining = 0;
                UiSound.Play(UiSound.Cue.Press);
            }
            Refresh();
        }

        private void OnClick(object sender, RoutedEventArgs args)
        {
            releaseRemaining = 0.22;
            scale.Velocity = 1.32;
            UiSound.Play(GetKind(button) == JuiceKind.Toggle
                ? Checked ? UiSound.Cue.On : UiSound.Cue.Off
                : UiSound.Cue.Click);
            Refresh();
        }

        private void OnVisualState(object sender, DependencyPropertyChangedEventArgs args) => Refresh();
        private void OnToggle(object sender, RoutedEventArgs args) => Refresh();

        internal void Shake()
        {
            shake.Velocity = 420;
            Refresh();
        }

        private bool Checked => button is ToggleButton { IsChecked: true };
        private bool Hover => button.IsEnabled && button.IsMouseOver;
        private double TargetScale => button.IsPressed ? 0.965 : Hover ? 1.035 : 1;
        private double TargetKnob => Checked ? 22 : 0;

        private void UpdateTarget()
        {
            bool highlight = Hover || button.IsKeyboardFocused;
            bool pressed = button.IsPressed;
            Color focus = button.IsKeyboardFocused ? DeepTeal : Clear;
            target = GetKind(button) switch
            {
                JuiceKind.Primary => new(pressed ? DeepTeal : Hover ? HoverTeal : Teal, focus, Colors.White),
                JuiceKind.Navigation when Checked => new(pressed ? DeepTeal : Teal, focus, Colors.White),
                JuiceKind.Navigation => new(pressed ? HoverPaper : Clear, highlight ? Teal : Clear, highlight ? Ink : Soft),
                JuiceKind.Toggle => new(Checked ? Teal : Off, highlight ? DeepTeal : Clear, Ink),
                JuiceKind.Danger when pressed => new(DeepRed, DeepRed, Colors.White),
                JuiceKind.Danger when highlight => new(Red, Red, Colors.White),
                JuiceKind.Chrome => new(pressed ? PaperDeep : highlight ? HoverPaper : Clear, focus, Ink),
                _ => new(pressed ? PaperDeep : highlight ? HoverPaper : PaperDk, highlight ? Teal : Clear, highlight ? DeepTeal : Ink)
            };
        }

        private void Refresh()
        {
            UpdateTarget();
            if (!SystemParameters.ClientAreaAnimation)
            {
                ApplyRestingState();
                return;
            }
            if (rendering) return;
            rendering = true;
            CompositionTarget.Rendering += Render;
        }

        private void Render(object? sender, EventArgs args)
        {
            var time = ((RenderingEventArgs)args).RenderingTime;
            var dt = lastFrame is TimeSpan previous ? Math.Clamp((time - previous).TotalSeconds, 0, 1.0 / 15) : 1.0 / 60;
            lastFrame = time;
            if (dt == 0) return;

            var (hz, ratio) = button.IsPressed ? (11.0, 0.72) : releaseRemaining > 0 ? (5.5, 0.30) : (5.0, 0.50);
            releaseRemaining = Math.Max(0, releaseRemaining - dt);
            bool moving = scale.Step(TargetScale, hz, ratio, dt, 0.0005);
            moving |= squash.Step(button.IsPressed ? 1 : 0, hz, ratio, dt, 0.005);
            moving |= knob.Step(TargetKnob, 6.5, 0.55, dt, 0.04);
            moving |= shake.Step(0, 11.0, 0.17, dt, 0.04);
            scaleTransform.ScaleX = scale.Value + 0.015 * squash.Value;
            scaleTransform.ScaleY = scale.Value - 0.015 * squash.Value;
            offset.X = shake.Value;
            offset.Y = squash.Value;
            knobTransform.X = knob.Value;
            moving |= Approach(background, target.Background, dt);
            moving |= Approach(border, target.Border, dt);
            moving |= Approach(foreground, target.Foreground, dt);
            if (!moving) Stop();
        }

        private void ApplyRestingState()
        {
            Stop();
            scale = new(TargetScale);
            squash = new(button.IsPressed ? 1 : 0);
            knob = new(TargetKnob);
            shake = new(0);
            releaseRemaining = 0;
            scaleTransform.ScaleX = scale.Value + 0.015 * squash.Value;
            scaleTransform.ScaleY = scale.Value - 0.015 * squash.Value;
            offset.X = 0;
            offset.Y = squash.Value;
            knobTransform.X = knob.Value;
            background.Color = target.Background;
            border.Color = target.Border;
            foreground.Color = target.Foreground;
        }

        private void Stop()
        {
            if (rendering) CompositionTarget.Rendering -= Render;
            rendering = false;
            lastFrame = null;
        }

        private static bool Approach(SolidColorBrush brush, Color target, double dt)
        {
            var current = brush.Color;
            if (current == target) return false;
            double remaining = Math.Exp(-32 * dt);
            static byte Channel(byte from, byte to, double fraction)
            {
                int delta = from - to;
                return (byte)(to + Math.Truncate(delta * fraction));
            }
            brush.Color = Color.FromArgb(Channel(current.A, target.A, remaining),
                Channel(current.R, target.R, remaining), Channel(current.G, target.G, remaining),
                Channel(current.B, target.B, remaining));
            return brush.Color != target;
        }
    }

    private struct Spring(double value)
    {
        internal double Value = value;
        internal double Velocity;

        internal bool Step(double target, double hz, double ratio, double dt, double tolerance)
        {
            double omega = 2 * Math.PI * hz;
            double damping = omega * ratio;
            double frequency = omega * Math.Sqrt(1 - ratio * ratio);
            double start = Value - target;
            double sineComponent = (Velocity + damping * start) / frequency;
            var (sin, cos) = Math.SinCos(frequency * dt);
            double decay = Math.Exp(-damping * dt);
            double displacement = decay * (start * cos + sineComponent * sin);
            Velocity = decay * frequency * (-start * sin + sineComponent * cos) - damping * displacement;
            Value = target + displacement;
            if (Math.Abs(displacement) > tolerance || Math.Abs(Velocity) > tolerance * hz) return true;
            Value = target;
            Velocity = 0;
            return false;
        }
    }
}
