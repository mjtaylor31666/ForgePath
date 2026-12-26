namespace ForgePath;

/// <summary>Pure validation shared by the listing-row handoff and tests.</summary>
public static class MarketPurchaseChecks
{
    public static bool WithinLimits(MarketOffer offer, uint expectedItem, int shortage, int maxExtra, long budget, int maxUnitPrice) =>
        expectedItem != 0 && offer.ItemId == expectedItem && offer.ListingId != 0 &&
        shortage > 0 && offer.Quantity is > 0 and <= 999 && offer.UnitPrice > 0 &&
        offer.Quantity <= (long)shortage + Math.Clamp(maxExtra, 0, 99) &&
        offer.Cost <= budget && maxUnitPrice > 0 && offer.Cost <= (long)maxUnitPrice * offer.Quantity;

    // Native rows contain formatted decimal integers. No confusing a partial
    // text match (e.g. 10 vs 100), a malformed value, or a different stack.
    private static bool Amount(string text, long expected)
    {
        var digits = new System.Text.StringBuilder();
        foreach (char c in text.Trim())
        {
            if (c is >= '0' and <= '9') digits.Append(c);
            else if (c != ',' && c != '.' && c != '\u0027' && !char.IsWhiteSpace(c)) return false;
        }
        return long.TryParse(digits.ToString(), out var n) && n == expected;
    }

    public static bool RowMatches(string unit, string quantity, string total, string withFee, MarketOffer offer)
    {
        long subtotal = (long)offer.UnitPrice * offer.Quantity;
        return Amount(unit, offer.UnitPrice) && Amount(quantity, offer.Quantity) &&
            (string.IsNullOrWhiteSpace(total) || Amount(total, subtotal)) &&
            (string.IsNullOrWhiteSpace(withFee) || Amount(withFee, subtotal + offer.Tax) || Amount(withFee, offer.Cost));
    }

    public static bool IsPurchasePrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        return prompt.Contains("purchase", StringComparison.OrdinalIgnoreCase) ||
            (prompt.Contains("buy", StringComparison.OrdinalIgnoreCase) && prompt.Contains("gil", StringComparison.OrdinalIgnoreCase));
    }
}
