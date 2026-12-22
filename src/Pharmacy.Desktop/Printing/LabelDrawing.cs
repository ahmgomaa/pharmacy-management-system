using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.Desktop.Printing;

/// <summary>
/// Puts one label on paper: the bars as rectangles and each field's text clipped to its own box, so
/// nothing can reach into the field beside it. The preview and the printer both come through here,
/// so what is on screen is what leaves the printer.
/// </summary>
public static class LabelDrawing
{
    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11));
    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static void Draw(DrawingContext context, BarcodeLabel label, LabelSpec spec)
    {
        var layout = BarcodeLabelLayout.Build(label, spec);
        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, spec.WidthDip, spec.HeightDip));

        var barTop = LabelSpec.ToDip(layout.BarTopMm);
        var barHeight = LabelSpec.ToDip(layout.BarHeightMm);
        foreach (var bar in layout.Bars)
        {
            context.DrawRectangle(Ink, null, new Rect(LabelSpec.ToDip(bar.XMm), barTop,
                LabelSpec.ToDip(bar.WidthMm), barHeight));
        }

        foreach (var text in layout.Texts)
        {
            if (string.IsNullOrEmpty(text.Text))
            {
                continue;
            }

            var box = new Rect(LabelSpec.ToDip(text.XMm), LabelSpec.ToDip(text.YMm),
                LabelSpec.ToDip(text.WidthMm), LabelSpec.ToDip(text.HeightMm));

            var formatted = new FormattedText(text.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                text.Bold ? Bold : Regular, LabelSpec.ToDip(text.FontSizeMm), Ink, 1.0)
            {
                MaxTextWidth = box.Width,
                MaxTextHeight = box.Height,
                TextAlignment = text.Align switch
                {
                    LabelAlign.Left => TextAlignment.Left,
                    LabelAlign.Right => TextAlignment.Right,
                    _ => TextAlignment.Center
                },
                Trimming = TextTrimming.None
            };

            context.PushClip(new RectangleGeometry(box));
            var top = box.Y + Math.Max(0, (box.Height - formatted.Height) / 2);
            context.DrawText(formatted, new Point(box.X, top));
            context.Pop();
        }
    }
}
