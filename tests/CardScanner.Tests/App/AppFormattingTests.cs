using CardScanner.App.Services;
using CardScanner.Core;

namespace CardScanner.Tests.App;

public sealed class AppFormattingTests
{
    [Theory]
    [InlineData("1,50", "1.50")]
    [InlineData("1.5", "1.5")]
    [InlineData("€ 2", "2")]
    [InlineData(" 0,02 ", "0.02")]
    public void Prices_are_read_with_comma_or_dot(string text, string expected)
    {
        Assert.True(Formatting.TryParsePrice(text, out var price));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), price);
    }

    [Theory]
    [InlineData("1,25", "1.25")]
    [InlineData("1.25", "1.25")]
    [InlineData("0,02", "0.02")]
    [InlineData("12", "12")]
    public void Price_input_accepts_comma_and_dot_regardless_of_locale(string text, string expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        foreach (var culture in new[] { "nl-NL", "en-US", "de-DE" })
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
            try
            {
                Assert.True(Formatting.TryParsePrice(text, out var price), culture);
                Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), price);
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }
    }

    [Theory]
    [InlineData(26.81, 1.34, true)]   // meer dan 20× de trend
    [InlineData(26.80, 1.34, false)]  // precies 20×
    [InlineData(150, 1.50, true)]     // 150 getypt i.p.v. 1,50
    [InlineData(150, null, false)]    // geen trend: niets te vergelijken
    [InlineData(5, 0.0, false)]
    public void Implausible_price_is_more_than_20_times_the_trend(double price, double? trend, bool expected) =>
        Assert.Equal(expected, Formatting.IsImplausiblePrice((decimal)price, (decimal?)trend));

    [Theory]
    [InlineData("1", 1)]
    [InlineData(" 12 ", 12)]
    [InlineData("999", 999)]
    public void Quantities_from_1_to_999_are_valid(string text, int expected)
    {
        Assert.True(Formatting.TryParseQuantity(text, out var quantity));
        Assert.Equal(expected, quantity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1000")]
    [InlineData("-1")]
    [InlineData("1,5")]
    [InlineData("twee")]
    public void Invalid_quantities_are_rejected(string text) => Assert.False(Formatting.TryParseQuantity(text, out _));
    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1,234")]
    [InlineData("1.000,50")]
    public void Invalid_prices_are_rejected(string text) => Assert.False(Formatting.TryParsePrice(text, out _));

    [Fact]
    public void Dutch_labels()
    {
        Assert.Equal("€ 1,23", Formatting.Money(1.23m));
        Assert.Equal("–", Formatting.Money(null));
        Assert.Equal("NM – Near Mint", Formatting.ConditionLabel(Condition.NM));
        Assert.Equal("Nederlands", Formatting.LanguageLabel(Language.Dutch));
        Assert.Equal("Mislukt", Formatting.StatusLabel(QueueStatus.Failed));
        Assert.Equal("Neo Genesis #69", Formatting.SetLine("Neo Genesis", null, "69"));
        Assert.Equal("", Formatting.SetLine(null, null, null));
        Assert.All(Enum.GetValues<Language>(), l => Assert.NotEqual(l.ToString(), Formatting.LanguageLabel(l)));
    }

    [Theory]
    [InlineData("http://server:5090", "http://server:5090")]
    [InlineData(" http://server:5090/ ", "http://server:5090")]
    [InlineData("192.168.1.10:5090", "http://192.168.1.10:5090")]
    [InlineData("https://cards.lan", "https://cards.lan")]
    public void Server_urls_are_normalized(string input, string expected)
    {
        Assert.True(ServerUrls.TryNormalize(input, out var url, out var error));
        Assert.Null(error);
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://server")]
    [InlineData("http://")]
    public void Invalid_server_urls_get_a_dutch_message(string input)
    {
        Assert.False(ServerUrls.TryNormalize(input, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }
}

public sealed class AppPhotoSizingTests
{
    [Theory]
    [InlineData(4000, 3000, 1600, 1200)]
    [InlineData(3000, 4000, 1200, 1600)]
    [InlineData(1200, 900, 1200, 900)]   // kleiner: niet vergroten
    [InlineData(1600, 1600, 1600, 1600)]
    [InlineData(4032, 1, 1600, 1)]
    public void Long_side_is_limited_to_1600(int w, int h, int ew, int eh) =>
        Assert.Equal((ew, eh), PhotoSizing.Fit(w, h));

    [Theory]
    [InlineData(4000, 3000, 2)]  // 2000 ≥ 1600, 1000 niet
    [InlineData(8000, 6000, 4)]
    [InlineData(1600, 1200, 1)]
    [InlineData(3199, 100, 1)]
    public void Sample_size_keeps_at_least_the_target(int w, int h, int expected) =>
        Assert.Equal(expected, PhotoSizing.SampleSize(w, h));

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(0, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(3, 180, false)]
    [InlineData(4, 180, true)]
    [InlineData(5, 90, true)]
    [InlineData(6, 90, false)]
    [InlineData(7, 270, true)]
    [InlineData(8, 270, false)]
    public void Exif_orientation_maps_to_rotation_and_flip(int orientation, int rotate, bool flip) =>
        Assert.Equal((rotate, flip), PhotoSizing.ExifTransform(orientation));
}
