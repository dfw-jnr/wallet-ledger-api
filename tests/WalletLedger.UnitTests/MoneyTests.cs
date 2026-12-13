using WalletLedger.Domain;

namespace WalletLedger.UnitTests;

public class MoneyTests
{
    private static readonly Currency Eur = Currency.Get("EUR");

    [Theory]
    [InlineData("12.34", 1234)]
    [InlineData("0.01", 1)]
    [InlineData("100", 10000)]
    [InlineData("12.30", 1230)]
    public void Converts_decimal_to_minor_units(string input, long expected)
    {
        var result = Money.FromDecimal(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture), Eur);
        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.Minor);
    }

    [Fact]
    public void Rejects_more_decimals_than_the_currency_allows_instead_of_rounding()
    {
        Assert.Equal("invalid_amount", Money.FromDecimal(1.005m, Eur).Error!.Code);
        Assert.Equal("invalid_amount", Money.FromDecimal(1.5m, Currency.Get("JPY")).Error!.Code);
        Assert.True(Money.FromDecimal(1.005m, Currency.Get("BHD")).IsSuccess);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Positive_rejects_zero_and_negative(decimal amount) =>
        Assert.Equal("invalid_amount", Money.Positive(amount, Eur).Error!.Code);

    [Fact]
    public void Round_trips_and_formats()
    {
        var money = Money.FromDecimal(1234.5m, Eur).Value;
        Assert.Equal(1234.50m, money.ToDecimal());
        Assert.Equal("1234.50 EUR", money.ToString());
        Assert.Equal(-123450, money.Negate().Minor);
    }

    [Fact]
    public void Currency_lookup_is_case_insensitive_and_strict()
    {
        Assert.True(Currency.TryGet("eur", out var eur));
        Assert.Equal("EUR", eur.Code);
        Assert.False(Currency.TryGet("XYZ", out _));
        Assert.False(Currency.TryGet(null, out _));
        Assert.Throws<ArgumentException>(() => Currency.Get("XYZ"));
    }
}