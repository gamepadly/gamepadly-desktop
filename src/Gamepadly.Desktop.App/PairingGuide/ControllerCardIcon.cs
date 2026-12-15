using System.Windows;
using System.Windows.Media;
using Gamepadly.Desktop.Core.PairingGuide;

namespace Gamepadly.Desktop.App.PairingGuide;

/// <summary>
/// Crisp monochrome hardware silhouette thumbnail rendered inside each controller selector card.
/// Shares the exact 240x160 vector coordinate system with Gamepadly's homepage HeroControllerTrio.
/// </summary>
public sealed class ControllerCardIcon : FrameworkElement
{
    public static readonly DependencyProperty ControllerModelProperty = DependencyProperty.Register(
        nameof(ControllerModel),
        typeof(PairingControllerModel),
        typeof(ControllerCardIcon),
        new FrameworkPropertyMetadata(
            PairingControllerModel.Switch2Pro,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public PairingControllerModel ControllerModel
    {
        get => (PairingControllerModel)GetValue(ControllerModelProperty);
        set => SetValue(ControllerModelProperty, value);
    }

    public ControllerCardIcon()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 1.0 || h <= 1.0)
        {
            return;
        }

        double scale = Math.Min(w / ControllerVectorGeometry.CardIconWidth, h / ControllerVectorGeometry.CardIconHeight);
        double offsetX = (w - (ControllerVectorGeometry.CardIconWidth * scale)) * 0.5;
        double offsetY = (h - (ControllerVectorGeometry.CardIconHeight * scale)) * 0.5;

        drawingContext.PushTransform(new TranslateTransform(offsetX, offsetY));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        try
        {
            ControllerVectorGeometry.DrawCardIcon(drawingContext, ControllerModel);
        }
        finally
        {
            drawingContext.Pop();
            drawingContext.Pop();
        }
    }
}
