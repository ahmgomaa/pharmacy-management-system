using System.Windows;
using System.Windows.Documents;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.Desktop.Printing;

/// <summary>One page per label, each page the size of the label, which is what a label printer takes.</summary>
public static class BarcodeLabelDocument
{
    public static FixedDocument Build(IReadOnlyList<BarcodeLabel> labels, LabelSpec spec)
    {
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = new Size(spec.WidthDip, spec.HeightDip);

        foreach (var label in labels)
        {
            var page = new FixedPage
            {
                Width = spec.WidthDip,
                Height = spec.HeightDip
            };

            var visual = new LabelVisual { Label = label, Spec = spec, Width = spec.WidthDip, Height = spec.HeightDip };
            FixedPage.SetLeft(visual, 0);
            FixedPage.SetTop(visual, 0);
            page.Children.Add(visual);

            document.Pages.Add(new PageContent { Child = page });
        }

        return document;
    }
}
