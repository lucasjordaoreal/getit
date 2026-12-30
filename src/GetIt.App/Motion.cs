using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace GetIt_App;

internal static class Motion
{
    private static readonly UISettings Preferences = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> Tracked = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> Entering = new();
    private static FrameworkElement? _root;
    private static bool _enabled = Preferences.AnimationsEnabled;
    internal static bool Enabled => _enabled;
    internal static event Action? MotionDisabled;

    internal static void Observe(FrameworkElement root)
    {
        _root = root;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            Preferences.AnimationsEnabledChanged += PreferenceChanged;
    }

    internal static void Detach()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            Preferences.AnimationsEnabledChanged -= PreferenceChanged;
        _root = null;
    }

    private static void PreferenceChanged(UISettings sender, object args) =>
        _root?.DispatcherQueue.TryEnqueue(() => SetEnabled(Preferences.AnimationsEnabled));

    internal static void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        foreach (var pair in Tracked) Configure(pair.Key);
        if (enabled) return;
        MotionDisabled?.Invoke();
        foreach (var pair in Entering)
        {
            var visual = ElementCompositionPreview.GetElementVisual(pair.Key);
            visual.StopAnimation("Opacity");
            if (visual.Properties.TryGetVector3("Translation", out _) == CompositionGetValueStatus.Succeeded)
                visual.Properties.StopAnimation("Translation");
        }
    }

    private static CompositionEasingFunction Curve(Compositor compositor, bool exit = false) =>
        exit ? compositor.CreateCubicBezierEasingFunction(new(.42f, 0), new(.85f, .55f))
             : compositor.CreateCubicBezierEasingFunction(new(.16f, .84f), new(.30f, 1));

    // Transforms belong to the compositor. Input, keyboard focus and layout never wait on them.
    internal static void Enter(FrameworkElement element, float x = 0, float y = 12, int ms = 200, int delay = 0)
    {
        if (!Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (Entering.TryAdd(element, new object())) element.Unloaded += EndEntry;
        var compositor = visual.Compositor;
        var ease = Curve(compositor);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        fade.DelayTime = TimeSpan.FromMilliseconds(delay);
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        fade.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        visual.StartAnimation("Opacity", fade);
        if (x == 0 && y == 0) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, new Vector3(x, y, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, ease);
        slide.Duration = fade.Duration;
        slide.DelayTime = fade.DelayTime;
        slide.DelayBehavior = fade.DelayBehavior;
        slide.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        visual.Properties.StartAnimation("Translation", slide);
    }

    private static void EndEntry(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        element.Unloaded -= EndEntry;
        Entering.Remove(element);
    }

    private static void Untrack(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        element.Unloaded -= Untrack;
        Tracked.Remove(element);
    }

    internal static void Track(FrameworkElement element)
    {
        if (Tracked.TryGetValue(element, out _)) return;
        Tracked.Add(element, new object());
        element.Unloaded += Untrack;
        Configure(element);
    }

    private static void Configure(FrameworkElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!Enabled)
        {
            visual.ImplicitAnimations = null;
            visual.StopAnimation("Offset");
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)element.Opacity;
            ElementCompositionPreview.SetImplicitShowAnimation(element, null);
            ElementCompositionPreview.SetImplicitHideAnimation(element, null);
            return;
        }
        var c = visual.Compositor;
        if (element is Page)
        {
            // The new page owns the short directional slide. The previous page just dissolves.
            ElementCompositionPreview.SetImplicitHideAnimation(element, Fade(false));
            return;
        }
        var movement = c.CreateVector3KeyFrameAnimation();
        movement.Target = "Offset";
        // Keep long reorders local even when several items leave the queue together.
        movement.InsertExpressionKeyFrame(0,
            "this.FinalValue + Clamp(this.StartingValue - this.FinalValue, Vector3(-24,-24,0), Vector3(24,24,0))");
        movement.InsertExpressionKeyFrame(1, "this.FinalValue", Curve(c));
        movement.Duration = TimeSpan.FromMilliseconds(210);
        movement.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        var transitions = c.CreateImplicitAnimationCollection();
        transitions["Offset"] = movement;
        visual.ImplicitAnimations = transitions;
        ScalarKeyFrameAnimation Fade(bool show)
        {
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.InsertKeyFrame(1, show ? 1 : 0, Curve(c, !show));
            fade.Duration = TimeSpan.FromMilliseconds(show ? 180 : 135);
            return fade;
        }
        ElementCompositionPreview.SetImplicitShowAnimation(element, Fade(true));
        ElementCompositionPreview.SetImplicitHideAnimation(element, Fade(false));
    }

    // Limit the cascade to one small group. Recycled rows must not reanimate on every scroll.
    internal sealed class Rows
    {
        private readonly ConditionalWeakTable<object, object> _seen = new();
        private long _last;
        private int _order;

        internal void Loaded(object sender, RoutedEventArgs args)
        {
            if (sender is not FrameworkElement row || row.DataContext is not object item) return;
            var parent = VisualTreeHelper.GetParent(row);
            while (parent is not null && parent is not ListViewItem)
                parent = VisualTreeHelper.GetParent(parent);
            if (parent is ListViewItem container) Track(container);
            if (_seen.TryGetValue(item, out _)) return;
            _seen.Add(item, new object());
            var now = Environment.TickCount64;
            _order = now - _last > 60 ? 0 : Math.Min(4, _order + 1);
            _last = now;
            Enter(row, delay: 18 * _order);
        }
    }
}

// Preserve the native dialog's focus trap, keyboard dismissal and command results.
// Only customize the presentation timelines supplied by the WinUI template.
internal sealed class MotionDialog : ContentDialog
{
#if DEBUG
    internal int ScaleTracks { get; private set; }
#endif

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("Container") is not FrameworkElement container) return;
        foreach (var group in VisualStateManager.GetVisualStateGroups(container))
        {
            if (group.Name != "DialogShowingStates") continue;
            foreach (var transition in group.Transitions)
            {
                if (transition.Storyboard is not { } timeline) continue;
                var exiting = transition.To == "DialogHidden";
                foreach (var child in timeline.Children)
                {
                    if (child is not DoubleAnimationUsingKeyFrames track) continue;
                    var property = Storyboard.GetTargetProperty(child);
                    if (property is not ("ScaleX" or "ScaleY" or "Opacity")) continue;
                    var scale = property != "Opacity";
#if DEBUG
                    if (scale) ScaleTracks++;
#endif
                    var hidden = scale ? (Motion.Enabled ? 0.972 : 1) : 0;
                    track.KeyFrames.Clear();
                    if (!exiting)
                        track.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = hidden });
                    track.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        Value = exiting ? hidden : 1,
                        KeyTime = TimeSpan.FromMilliseconds(Motion.Enabled ? (exiting ? 150 : 200) : 0),
                        EasingFunction = new CubicEase { EasingMode = exiting ? EasingMode.EaseIn : EasingMode.EaseOut }
                    });
                }
            }
        }
    }
}
