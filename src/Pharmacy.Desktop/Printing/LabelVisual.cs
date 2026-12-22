using System.Windows;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.Desktop.Printing;

/// <summary>One label drawn at its real size; a view box scales it up for the preview.</summary>
public sealed class LabelVisual : FrameworkElement
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(BarcodeLabel), typeof(LabelVisual),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SpecProperty = DependencyProperty.Register(
        nameof(Spec), typeof(LabelSpec), typeof(LabelVisual),
        new FrameworkPropertyMetadata(new LabelSpec(), FrameworkPropertyMetadataOptions.AffectsRender));

    public BarcodeLabel? Label
    {
        get => (BarcodeLabel?)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public LabelSpec Spec
    {
        get => (LabelSpec)GetValue(SpecProperty);
        set => SetValue(SpecProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var spec = Spec;
        return new Size(spec.WidthDip, spec.HeightDip);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Label is { } label)
        {
            LabelDrawing.Draw(drawingContext, label, Spec);
        }
    }
}
