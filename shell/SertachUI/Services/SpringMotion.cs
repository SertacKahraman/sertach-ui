using System.Diagnostics;
using System.Windows.Media;
using CompositionTarget = System.Windows.Media.CompositionTarget;
using RenderingEventArgs = System.Windows.Media.RenderingEventArgs;
using ScaleTransform = System.Windows.Media.ScaleTransform;
using TransformGroup = System.Windows.Media.TransformGroup;
using TranslateTransform = System.Windows.Media.TranslateTransform;
using UIElement = System.Windows.UIElement;

namespace SertachUI.Services;

/// <summary>
/// Parameters for a critically-damped harmonic spring.
/// </summary>
public readonly record struct SpringPreset(double Stiffness, double Damping, double Precision = 0.20)
{
    /// <summary>Crisp critically-damped entrance, hover, and card reveal (zero overshoot).</summary>
    public static readonly SpringPreset Snappy = new(380, 39.5, 0.20);

    /// <summary>Critically-damped fluid morph (position glide, page slide, gliding indicator pill).</summary>
    public static readonly SpringPreset Smooth = new(260, 33.0, 0.20);

    /// <summary>Brisk, clean critically-damped dismissal (~115–125 ms).</summary>
    public static readonly SpringPreset QuickExit = new(1100, 66.5, 0.35);

    /// <summary>Fluid critically-damped dismissal (~160 ms) for layered glass popups.</summary>
    public static readonly SpringPreset Dismiss = new(560, 48.0, 0.25);

    /// <summary>Subtle lift for pills and badges.</summary>
    public static readonly SpringPreset Bouncy = new(320, 32.0, 0.15);

    /// <summary>Constructs a mass-1 spring from angular frequency (omega) and damping ratio (zeta).</summary>
    public static SpringPreset FromOmegaZeta(double omega, double zeta, double precision = 0.20) =>
        new(omega * omega, 2.0 * zeta * omega, precision);

    /// <summary>fursonek/smooth panel open: organic ~2.5% overshoot with plush silky landing.</summary>
    public static readonly SpringPreset SmoothPanelOpen = FromOmegaZeta(14.8, 0.76, 0.10);

    /// <summary>fursonek/smooth retreat/close: strictly critically damped (zero bounce).</summary>
    public static readonly SpringPreset SmoothPanelRetreat = FromOmegaZeta(20.0, 1.00, 0.18);

    /// <summary>fursonek/smooth crisp popover and sub-view entrance.</summary>
    public static readonly SpringPreset SmoothPopoverIn = FromOmegaZeta(21.0, 0.84, 0.12);

    /// <summary>fursonek/smooth follow glide for page morphs and selection rings.</summary>
    public static readonly SpringPreset SmoothFollow = FromOmegaZeta(22.0, 0.82, 0.15);

    /// <summary>fursonek/smooth fast clean opacity fade-in (~140 ms).</summary>
    public static readonly SpringPreset SmoothFadeIn = FromOmegaZeta(26.0, 1.00, 0.008);

    /// <summary>fursonek/smooth crisp opacity fade-out (~90 ms).</summary>
    public static readonly SpringPreset SmoothFadeOut = FromOmegaZeta(34.0, 1.00, 0.012);
}

/// <summary>
/// Reusable 60–144+ FPS interruptible spring physics engine driven by CompositionTarget.Rendering.
/// Automatically subscribes only while at least one spring is active and unsubscribes when settled
/// to guarantee 0% idle CPU usage.
/// </summary>
public static class SpringMotion
{
    private sealed class SpringTrack
    {
        public required object Owner { get; init; }
        public required string Key { get; init; }
        public double Value { get; set; }
        public double Velocity { get; set; }
        public double Target { get; set; }
        public double RemainingDelay { get; set; }
        public SpringPreset Preset { get; set; }
        public required Action<double> OnUpdate { get; set; }
        public Action? OnCompleted { get; set; }
    }

    private static readonly List<SpringTrack> Tracks = new();
    private static bool _isSubscribed;
    private static TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private static long _lastTimestamp;

    /// <summary>
    /// Animates a scalar property toward <paramref name="targetValue"/>.
    /// If a spring for (<paramref name="owner"/>, <paramref name="key"/>) is already running,
    /// its live value and velocity are preserved so mid-flight interruptions redirect smoothly.
    /// </summary>
    public static void Animate(
        object owner,
        string key,
        double currentValue,
        double targetValue,
        SpringPreset preset,
        Action<double> onUpdate,
        Action? onCompleted = null,
        double initialVelocity = 0.0,
        double delaySeconds = 0.0)
    {
        for (int i = 0; i < Tracks.Count; i++)
        {
            var existing = Tracks[i];
            if (ReferenceEquals(existing.Owner, owner) && string.Equals(existing.Key, key, StringComparison.Ordinal))
            {
                existing.Target = targetValue;
                existing.Preset = preset;
                existing.RemainingDelay = Math.Max(0.0, delaySeconds);
                existing.OnUpdate = onUpdate;
                existing.OnCompleted = onCompleted;
                return;
            }
        }

        if (delaySeconds <= 0.0
            && Math.Abs(targetValue - currentValue) <= preset.Precision
            && Math.Abs(initialVelocity) <= preset.Precision * 12.0)
        {
            onUpdate(targetValue);
            onCompleted?.Invoke();
            return;
        }

        Tracks.Add(new SpringTrack
        {
            Owner = owner,
            Key = key,
            Value = currentValue,
            Velocity = initialVelocity,
            Target = targetValue,
            RemainingDelay = Math.Max(0.0, delaySeconds),
            Preset = preset,
            OnUpdate = onUpdate,
            OnCompleted = onCompleted,
        });

        EnsureSubscribed();
    }

    /// <summary>
    /// Starts (or restarts) a spring from an explicit <paramref name="fromValue"/> toward <paramref name="targetValue"/>.
    /// </summary>
    public static void AnimateFrom(
        object owner,
        string key,
        double fromValue,
        double targetValue,
        SpringPreset preset,
        Action<double> onUpdate,
        Action? onCompleted = null,
        double initialVelocity = 0.0,
        double delaySeconds = 0.0)
    {
        Cancel(owner, key);

        onUpdate(fromValue);

        if (delaySeconds <= 0.0
            && Math.Abs(targetValue - fromValue) <= preset.Precision
            && Math.Abs(initialVelocity) <= preset.Precision * 10.0)
        {
            onUpdate(targetValue);
            onCompleted?.Invoke();
            return;
        }

        Tracks.Add(new SpringTrack
        {
            Owner = owner,
            Key = key,
            Value = fromValue,
            Velocity = initialVelocity,
            Target = targetValue,
            RemainingDelay = Math.Max(0.0, delaySeconds),
            Preset = preset,
            OnUpdate = onUpdate,
            OnCompleted = onCompleted,
        });

        EnsureSubscribed();
    }

    /// <summary>Cancels a single active spring track without invoking its completion callback.</summary>
    public static void Cancel(object owner, string key)
    {
        for (int i = Tracks.Count - 1; i >= 0; i--)
        {
            var t = Tracks[i];
            if (ReferenceEquals(t.Owner, owner) && string.Equals(t.Key, key, StringComparison.Ordinal))
            {
                Tracks.RemoveAt(i);
            }
        }

        CheckUnsubscribe();
    }

    /// <summary>Cancels all active spring tracks owned by <paramref name="owner"/>.</summary>
    public static void CancelByOwner(object owner)
    {
        for (int i = Tracks.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(Tracks[i].Owner, owner))
            {
                Tracks.RemoveAt(i);
            }
        }

        CheckUnsubscribe();
    }

    /// <summary>
    /// Ensures <paramref name="element"/> has a reusable TransformGroup containing a ScaleTransform
    /// and a TranslateTransform so repeated animations never reset or jump mid-flight.
    /// </summary>
    public static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransformPair(UIElement element)
    {
        if (element.RenderTransform is TransformGroup group && group.Children.Count >= 2)
        {
            if (group.Children[0] is ScaleTransform existingScale && group.Children[1] is TranslateTransform existingTranslate)
            {
                return (existingScale, existingTranslate);
            }
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var newGroup = new TransformGroup();
        newGroup.Children.Add(scale);
        newGroup.Children.Add(translate);
        element.RenderTransform = newGroup;
        return (scale, translate);
    }

    /// <summary>
    /// Plays a coordinated spring entrance driving Translate.X, Translate.Y, Scale, and Opacity to rest.
    /// </summary>
    public static void AnimateEntrance(
        object owner,
        string keyPrefix,
        UIElement element,
        double fromX,
        double fromY,
        double fromScale,
        double fromOpacity,
        SpringPreset preset,
        Action? onCompleted = null)
    {
        var (scale, translate) = EnsureTransformPair(element);
        var opacityPreset = preset with { Precision = 0.004 };
        var scalePreset = preset with { Precision = 0.002 };

        bool hasX = Math.Abs(fromX) > preset.Precision;
        bool hasY = Math.Abs(fromY) > preset.Precision;
        bool hasScale = Math.Abs(1.0 - fromScale) > scalePreset.Precision;
        bool hasOpacity = Math.Abs(1.0 - fromOpacity) > opacityPreset.Precision;

        Action? completion = onCompleted;

        if (hasX)
        {
            AnimateFrom(owner, $"{keyPrefix}.tx", fromX, 0.0, preset, v => translate.X = v, completion);
            completion = null;
        }
        else
        {
            Cancel(owner, $"{keyPrefix}.tx");
            translate.X = 0.0;
        }

        if (hasY)
        {
            AnimateFrom(owner, $"{keyPrefix}.ty", fromY, 0.0, preset, v => translate.Y = v, completion);
            completion = null;
        }
        else
        {
            Cancel(owner, $"{keyPrefix}.ty");
            translate.Y = 0.0;
        }

        if (hasScale)
        {
            AnimateFrom(owner, $"{keyPrefix}.sc", fromScale, 1.0, scalePreset, v =>
            {
                scale.ScaleX = v;
                scale.ScaleY = v;
            }, completion);
            completion = null;
        }
        else
        {
            Cancel(owner, $"{keyPrefix}.sc");
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }

        if (hasOpacity)
        {
            AnimateFrom(owner, $"{keyPrefix}.op", fromOpacity, 1.0, opacityPreset, v => element.Opacity = Math.Clamp(v, 0.0, 1.0), completion);
            completion = null;
        }
        else
        {
            Cancel(owner, $"{keyPrefix}.op");
            element.Opacity = 1.0;
        }

        completion?.Invoke();
    }

    /// <summary>
    /// Plays a coordinated spring exit driving Translate.X, Translate.Y, Scale, and Opacity to target values.
    /// </summary>
    public static void AnimateExit(
        object owner,
        string keyPrefix,
        UIElement element,
        double toX,
        double toY,
        double toScale,
        double toOpacity,
        SpringPreset preset,
        Action? onCompleted = null)
    {
        var (scale, translate) = EnsureTransformPair(element);
        var opacityPreset = preset with { Precision = 0.005 };
        var scalePreset = preset with { Precision = 0.003 };

        Action? completion = onCompleted;

        Animate(owner, $"{keyPrefix}.op", element.Opacity, toOpacity, opacityPreset, v => element.Opacity = Math.Clamp(v, 0.0, 1.0), completion);
        completion = null;

        Animate(owner, $"{keyPrefix}.tx", translate.X, toX, preset, v => translate.X = v);
        Animate(owner, $"{keyPrefix}.ty", translate.Y, toY, preset, v => translate.Y = v);
        Animate(owner, $"{keyPrefix}.sc", scale.ScaleX, toScale, scalePreset, v =>
        {
            scale.ScaleX = v;
            scale.ScaleY = v;
        });

        if (completion != null) completion();
    }

    private static void EnsureSubscribed()
    {
        if (_isSubscribed) return;
        _isSubscribed = true;
        _lastRenderingTime = TimeSpan.MinValue;
        _lastTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private static void CheckUnsubscribe()
    {
        if (!_isSubscribed || Tracks.Count > 0) return;
        _isSubscribed = false;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnRendering;
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        if (Tracks.Count == 0)
        {
            CheckUnsubscribe();
            return;
        }

        double dt;
        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastRenderingTime) return;
            dt = _lastRenderingTime == TimeSpan.MinValue
                ? 1.0 / 60.0
                : Math.Clamp((rea.RenderingTime - _lastRenderingTime).TotalSeconds, 0.004, 0.025);
            _lastRenderingTime = rea.RenderingTime;
            _lastTimestamp = Stopwatch.GetTimestamp();
        }
        else
        {
            long now = Stopwatch.GetTimestamp();
            dt = Math.Clamp((now - _lastTimestamp) / (double)Stopwatch.Frequency, 0.004, 0.025);
            _lastTimestamp = now;
        }
        double h = dt * 0.5;

        // Snapshot tracks so callbacks may freely start or cancel tracks during the frame.
        var snapshot = Tracks.ToArray();
        List<Action>? completedCallbacks = null;

        for (int i = 0; i < snapshot.Length; i++)
        {
            var track = snapshot[i];
            if (!Tracks.Contains(track)) continue;

            if (track.RemainingDelay > 0.0)
            {
                track.RemainingDelay -= dt;
                if (track.RemainingDelay > 0.0) continue;
                track.RemainingDelay = 0.0;
            }

            // Two semi-implicit Euler sub-steps keep springs unconditionally stable across 60–240 Hz.
            double value = track.Value;
            double velocity = track.Velocity;
            double target = track.Target;
            double k = track.Preset.Stiffness;
            double c = track.Preset.Damping;

            double accel1 = (target - value) * k - velocity * c;
            velocity += accel1 * h;
            value += velocity * h;

            double accel2 = (target - value) * k - velocity * c;
            velocity += accel2 * h;
            value += velocity * h;

            double precision = track.Preset.Precision;
            bool settled = Math.Abs(target - value) <= precision
                && Math.Abs(velocity) <= precision * 12.0;

            if (settled)
            {
                track.Value = target;
                track.Velocity = 0.0;
                Tracks.Remove(track);
                track.OnUpdate(target);
                if (track.OnCompleted != null)
                {
                    completedCallbacks ??= new List<Action>();
                    completedCallbacks.Add(track.OnCompleted);
                }
            }
            else
            {
                track.Value = value;
                track.Velocity = velocity;
                track.OnUpdate(value);
            }
        }

        if (completedCallbacks != null)
        {
            for (int i = 0; i < completedCallbacks.Count; i++)
            {
                completedCallbacks[i]();
            }
        }

        CheckUnsubscribe();
    }
}
