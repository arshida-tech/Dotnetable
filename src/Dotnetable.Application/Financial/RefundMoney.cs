namespace Dotnetable.Application.Financial;

/// <summary>
/// Splits a gross refund into net and VAT using the order's own tax ratio.
/// The penalty is the gross that stays with the merchant, so it is not part of this split.
/// </summary>
public static class RefundMoney
{
    public static (decimal Net, decimal Tax) Split(decimal gross, decimal orderGross, decimal orderTax)
    {
        if (gross <= 0)
            return (0, 0);
        if (orderGross <= 0 || orderTax <= 0)
            return (decimal.Round(gross, 4, MidpointRounding.AwayFromZero), 0);

        var tax = decimal.Round(gross * orderTax / orderGross, 4, MidpointRounding.AwayFromZero);
        if (tax > orderTax)
            tax = orderTax;
        if (tax > gross)
            tax = gross;
        if (tax < 0)
            tax = 0;
        return (gross - tax, tax);
    }
}
