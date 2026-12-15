using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Gamepadly.Desktop.Core.PairingGuide;

namespace Gamepadly.Desktop.App.PairingGuide;

/// <summary>
/// ~60fps vector pairing animation stage powered by <see cref="PairingAnimationCatalog"/>.
/// Uses a Background-priority DispatcherTimer rather than CompositionTarget.Rendering so
/// Win32 input, DragMove(), ComboBox, and Slider interactions are never starved, and stops
/// completely (0% CPU) when hidden, minimized, dragging, or connected.
/// </summary>
public sealed class PairingDemoCanvas : FrameworkElement
{
    public static readonly DependencyProperty ControllerModelProperty = DependencyProperty.Register(
        nameof(ControllerModel),
        typeof(PairingControllerModel),
        typeof(PairingDemoCanvas),
        new FrameworkPropertyMetadata(
            PairingControllerModel.Switch2Pro,
            FrameworkPropertyMetadataOptions.AffectsRender,
            OnSpecParameterChanged));

    public static readonly DependencyProperty DemoModeProperty = DependencyProperty.Register(
        nameof(DemoMode),
        typeof(PairingDemoMode),
        typeof(PairingDemoCanvas),
        new FrameworkPropertyMetadata(
            PairingDemoMode.Wireless,
            FrameworkPropertyMetadataOptions.AffectsRender,
            OnSpecParameterChanged));

    public static readonly DependencyProperty IsAnimatingProperty = DependencyProperty.Register(
        nameof(IsAnimating),
        typeof(bool),
        typeof(PairingDemoCanvas),
        new FrameworkPropertyMetadata(true, OnPlaybackPropertyChanged));

    public static readonly DependencyProperty FrozenTimeSecondsProperty = DependencyProperty.Register(
        nameof(FrozenTimeSeconds),
        typeof(double?),
        typeof(PairingDemoCanvas),
        new FrameworkPropertyMetadata(
            null,
            FrameworkPropertyMetadataOptions.AffectsRender,
            OnPlaybackPropertyChanged));

    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _frameTimer;

    public PairingControllerModel ControllerModel
    {
        get => (PairingControllerModel)GetValue(ControllerModelProperty);
        set => SetValue(ControllerModelProperty, value);
    }

    public PairingDemoMode DemoMode
    {
        get => (PairingDemoMode)GetValue(DemoModeProperty);
        set => SetValue(DemoModeProperty, value);
    }

    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        set => SetValue(IsAnimatingProperty, value);
    }

    /// <summary>
    /// Optional deterministic timestamp (seconds) that freezes playback at an exact frame
    /// for screenshot verification and visual regression checks.
    /// </summary>
    public double? FrozenTimeSeconds
    {
        get => (double?)GetValue(FrozenTimeSecondsProperty);
        set => SetValue(FrozenTimeSecondsProperty, value);
    }

    public PairingDemoCanvas()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;

        _frameTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(16),
            DispatcherPriority.Background,
            OnAnimationTick,
            Dispatcher);
        _frameTimer.Stop();

        Loaded += (_, _) => UpdatePlayback();
        Unloaded += (_, _) => StopPlayback();
        IsVisibleChanged += (_, _) => UpdatePlayback();
    }

    public void RestartAnimation()
    {
        _clock.Restart();
        InvalidateVisual();
    }

    private static void OnSpecParameterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PairingDemoCanvas canvas)
        {
            if (!canvas.FrozenTimeSeconds.HasValue)
            {
                canvas._clock.Restart();
            }
            canvas.InvalidateVisual();
        }
    }

    private static void OnPlaybackPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PairingDemoCanvas canvas)
        {
            canvas.UpdatePlayback();
            canvas.InvalidateVisual();
        }
    }

    private void UpdatePlayback()
    {
        bool shouldRun = IsLoaded && IsVisible && IsAnimating && !FrozenTimeSeconds.HasValue;
        if (shouldRun)
        {
            if (!_clock.IsRunning)
            {
                _clock.Start();
            }
            if (!_frameTimer.IsEnabled)
            {
                _frameTimer.Start();
            }
        }
        else
        {
            StopPlayback();
        }
    }

    private void StopPlayback()
    {
        if (_frameTimer.IsEnabled)
        {
            _frameTimer.Stop();
        }
        if (_clock.IsRunning)
        {
            _clock.Stop();
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (!IsVisible || !IsAnimating || FrozenTimeSeconds.HasValue)
        {
            StopPlayback();
            return;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 1.0 || h <= 1.0)
        {
            return;
        }

        PairingTimelineSpec spec = PairingAnimationCatalog.GetSpec(ControllerModel, DemoMode);
        double elapsed = FrozenTimeSeconds ?? _clock.Elapsed.TotalSeconds;
        PairingFrameState frame = PairingAnimationCatalog.Evaluate(spec, elapsed);

        double scale = Math.Min(w / PairingTimelineSpec.StageWidth, h / PairingTimelineSpec.StageHeight);
        double offsetX = (w - (PairingTimelineSpec.StageWidth * scale)) * 0.5;
        double offsetY = (h - (PairingTimelineSpec.StageHeight * scale)) * 0.5;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        drawingContext.PushTransform(new TranslateTransform(offsetX, offsetY));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        try
        {
            ControllerVectorGeometry.DrawPairingStageFrame(drawingContext, spec, frame, pixelsPerDip);
        }
        finally
        {
            drawingContext.Pop();
            drawingContext.Pop();
        }
    }
}
