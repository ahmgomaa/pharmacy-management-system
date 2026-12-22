using System.Globalization;

namespace Pharmacy.Desktop.Core.Printing;

/// <summary>One field's place on the label, in the 3800 x 1040 design space the reference uses.</summary>
public sealed record LabelFieldBox(LabelField Field, double X, double Y, double Width, double Height);

/// <summary>What is wrong with a stored layout, in words the person who edited it can act on.</summary>
public sealed record LabelLayoutCheck(bool IsValid, IReadOnlyList<string> Problems)
{
    public string Message => IsValid ? string.Empty : string.Join(" ", Problems);
}

/// <summary>
/// The label layout the terminal stores, so a field can be moved without a code change. The numbers are
/// the reference's own grid; the checks here are the ones that decide whether an edited layout may print.
/// </summary>
public static class LabelLayoutSettings
{
    public static IReadOnlyList<LabelFieldBox> Defaults => BarcodeLabelLayout.ReferenceBoxes;

    public static LabelLayoutCheck Validate(IReadOnlyList<LabelFieldBox>? fields)
    {
        var problems = new List<string>();
        if (fields is null || fields.Count == 0)
        {
            return new LabelLayoutCheck(false, ["The label layout is empty."]);
        }

        var present = fields.Select(field => field.Field).Distinct().ToList();
        foreach (var expected in BarcodeLabelLayout.ReferenceBoxes.Select(box => box.Field))
        {
            if (!present.Contains(expected))
            {
                problems.Add(Name(expected) + " has no box on the label.");
            }
        }

        foreach (var field in fields)
        {
            if (field.Width <= 0 || field.Height <= 0)
            {
                problems.Add(Name(field.Field) + " has no size.");
                continue;
            }

            if (field.X < 0 || field.Y < 0 || field.X + field.Width > BarcodeLabelLayout.DesignWidth ||
                field.Y + field.Height > BarcodeLabelLayout.DesignHeight)
            {
                problems.Add(Name(field.Field) + " runs off the label.");
            }
        }

        var ordered = fields.Where(field => field.Width > 0 && field.Height > 0).ToList();
        for (var first = 0; first < ordered.Count; first++)
        {
            for (var second = first + 1; second < ordered.Count; second++)
            {
                var a = ordered[first];
                var b = ordered[second];
                if (a.Field == b.Field)
                {
                    problems.Add(Name(a.Field) + " is on the label twice.");
                    continue;
                }

                if (Overlaps(a, b))
                {
                    problems.Add(Name(a.Field) + " overlaps " + Name(b.Field) + ".");
                }
            }
        }

        return new LabelLayoutCheck(problems.Count == 0, problems);
    }

    public static bool Overlaps(LabelFieldBox a, LabelFieldBox b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    /// <summary>The field's name as the settings screen shows it.</summary>
    public static string Name(LabelField field) => field switch
    {
        LabelField.CompanyName => "Company name",
        LabelField.Phone => "Phone",
        LabelField.Barcode => "Barcode",
        LabelField.ItemCode => "Item code",
        LabelField.ExpireDate => "Expire date",
        LabelField.Price => "Price",
        LabelField.ItemName => "Item name",
        _ => field.ToString()
    };

    /// <summary>A box as four numbers, for the settings file and for the screen's four fields.</summary>
    public static string Describe(LabelFieldBox box) => string.Format(CultureInfo.InvariantCulture,
        "{0}: X {1:0} Y {2:0} W {3:0} H {4:0}", Name(box.Field), box.X, box.Y, box.Width, box.Height);
}
