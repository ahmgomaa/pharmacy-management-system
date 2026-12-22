namespace Pharmacy.Desktop.Core.Printing;

/// <summary>
/// The physical label, in millimetres, because that is the unit the label printer and the shelf take.
/// The screen works in device-independent pixels, so everything is converted at the edge.
/// </summary>
public sealed record LabelSpec(double WidthMm = 50, double HeightMm = 30)
{
    public const double MillimetresPerInch = 25.4;
    public const double DipsPerInch = 96;

    public double WidthDip => ToDip(WidthMm);
    public double HeightDip => ToDip(HeightMm);

    public static double ToDip(double millimetres) => millimetres * DipsPerInch / MillimetresPerInch;

    public string SizeLabel => WidthMm.ToString("0.#") + " × " + HeightMm.ToString("0.#") + " mm";
}
