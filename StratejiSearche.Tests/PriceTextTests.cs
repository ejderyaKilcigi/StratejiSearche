using System.Globalization;
using StratejiSearche.Core;

namespace StratejiSearche.Tests;

public class PriceTextTests
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    [Theory]
    [InlineData("40.016,21", 40016.21)]
    [InlineData("40016,21", 40016.21)]
    [InlineData("40,016.21", 40016.21)]
    [InlineData("40016.21", 40016.21)]
    [InlineData("1.234.567", 1234567)]
    [InlineData("40.016", 40016)]          // tr-TR: nokta binlik ayırıcı
    [InlineData("0,000123", 0.000123)]
    [InlineData("0.5", 0.5)]
    [InlineData(" 99 882,98 ", 99882.98)]
    [InlineData("1,5", 1.5)]
    public void Parses_turkish_and_english_formats(string text, double expected)
    {
        Assert.True(PriceText.TryParse(text, out var v, Tr));
        Assert.Equal(expected, v, 9);
    }

    [Fact]
    public void Single_dot_with_three_decimals_is_decimal_in_english_culture()
    {
        Assert.True(PriceText.TryParse("40.016", out var v, En));
        Assert.Equal(40.016, v, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("12a")]
    public void Rejects_garbage(string text) => Assert.False(PriceText.TryParse(text, out _, Tr));

    [Theory]
    [InlineData(40016.2104)]
    [InlineData(99882.98)]
    [InlineData(1.23456)]
    [InlineData(0.00012345)]
    public void Formatted_value_reads_back_in_both_cultures(double v)
    {
        foreach (var c in new[] { Tr, En })
        {
            string s = PriceText.Format(v, c);
            Assert.DoesNotContain(c.NumberFormat.NumberGroupSeparator, s.Replace(c.NumberFormat.NumberDecimalSeparator, ""));
            Assert.True(PriceText.TryParse(s, out var back, c));
            Assert.Equal(v, back, v >= 1000 ? 2 : v >= 1 ? 4 : 8);
        }
    }

    [Fact]
    public void Suggested_grid_range_round_trips_through_the_text_box()
    {
        // "Aralığı veriden öner" ile yazılan değer, "Test Et" ile aynen okunmalı (hata buydu)
        Assert.Equal("40016,21", PriceText.Format(40016.2104, Tr));
        Assert.True(PriceText.TryParse(PriceText.Format(40016.2104, Tr), out var v, Tr));
        Assert.Equal(40016.21, v, 6);
    }
}
