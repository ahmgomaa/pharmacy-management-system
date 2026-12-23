namespace Pharmacy.Domain.Rules;

/// <summary>
/// The two rules a prescription is checked against, in one place: whether the prescription may be dispensed at
/// all, and whether the cart fits what it prescribes. The server carried them in a controller, and the till now
/// needs the same answer with no server - two copies of this rule is how a till and a server end up disagreeing
/// about whether a customer may take the medicine.
/// </summary>
public static class PrescriptionRules
{
    /// <summary>What a prescription has to be before anything may be taken against it.</summary>
    public static PrescriptionRefusal? CheckState(string status, DateOnly validUntil, int refillsUsed,
        int refillsAllowed, DateOnly today)
    {
        if (status == "REJECTED")
        {
            return new PrescriptionRefusal("PRESCRIPTION_REJECTED",
                "This prescription was rejected and cannot be dispensed.");
        }

        if (status == "EXHAUSTED")
        {
            return new PrescriptionRefusal("PRESCRIPTION_EXHAUSTED",
                $"No refills left: {refillsUsed} of {refillsAllowed} refills used and everything on it was dispensed.");
        }

        if (status == "EXPIRED" || validUntil < today)
        {
            return new PrescriptionRefusal("PRESCRIPTION_EXPIRED", "This prescription is past its validity date.");
        }

        return null;
    }

    /// <summary>
    /// Every line has to be on the prescription, and no line may take a medicine past the quantity that is
    /// still prescribed. A medicine with no prescribed quantity is treated as having room for exactly what is
    /// being asked for now, which is what the dispense has always done.
    /// </summary>
    public static PrescriptionRefusal? CheckCart(IReadOnlyList<PrescriptionItem> items, IReadOnlyList<PrescriptionCartLine> lines)
    {
        var offPrescription = lines
            .Where(line => items.All(item => item.MedicineId != line.MedicineId))
            .Select(line => string.IsNullOrWhiteSpace(line.NameEn) ? line.MedicineId.ToString() : line.NameEn)
            .Distinct()
            .ToList();

        if (offPrescription.Count > 0)
        {
            return new PrescriptionRefusal("PRESCRIPTION_MISMATCH",
                "These items are not on this prescription: " + string.Join(", ", offPrescription) + ".");
        }

        foreach (var group in lines.GroupBy(line => line.MedicineId))
        {
            var item = items.First(candidate => candidate.MedicineId == group.Key);
            var wanted = group.Sum(line => line.Quantity);
            var prescribed = item.PrescribedQuantity ?? item.DispensedQuantity + wanted;
            if (item.DispensedQuantity + wanted > prescribed)
            {
                return new PrescriptionRefusal("OVER_DISPENSED",
                    $"{item.DispensedQuantity + wanted:0.###} units of one item are being taken against {prescribed:0.###} prescribed.");
            }
        }

        return null;
    }
}

/// <summary>A refusal the screen shows as itself: the code names the rule, the detail is the sentence.</summary>
public sealed record PrescriptionRefusal(string Code, string Detail);

/// <summary>One medicine on the prescription, with what has been taken from it so far.</summary>
public sealed record PrescriptionItem(Guid MedicineId, decimal? PrescribedQuantity, decimal DispensedQuantity);

/// <summary>One medicine in the cart, with the name the refusal should use when it is not on the prescription.</summary>
public sealed record PrescriptionCartLine(Guid MedicineId, decimal Quantity, string NameEn = "");
