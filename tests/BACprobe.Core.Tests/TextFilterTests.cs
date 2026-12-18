using BACprobe.Core.Search;

namespace BACprobe.Core.Tests;

public class TextFilterTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("\"\"")]
    [InlineData(" - _ ")]
    public void Blank_query_matches_everything(string? query)
    {
        var f = TextFilter.Parse(query);
        Assert.True(f.IsEmpty);
        Assert.True(f.Matches("anything"));
        Assert.True(f.Matches());
    }

    [Fact]
    public void Every_word_must_match_somewhere()
    {
        var f = TextFilter.Parse("zone temp");
        Assert.True(f.Matches("Zone Temp"));
        Assert.True(f.Matches("Zone Temperature Sensor"));
        Assert.False(f.Matches("Zone Setpoint"));
    }

    [Fact]
    public void Words_can_match_different_fields()
    {
        var f = TextFilter.Parse("ahu 1001");
        Assert.True(f.Matches("1001", "AHU-1", "10.0.0.5:47808"));
        Assert.False(f.Matches("1002", "AHU-1"));
    }

    [Fact]
    public void Case_and_dashes_and_underscores_are_ignored()
    {
        Assert.True(TextFilter.Parse("ZONE-TEMP").Matches("zone_temp"));
        Assert.True(TextFilter.Parse("zone_temp").Matches("Zone Temp"));
        Assert.True(TextFilter.Parse("Vav").Matches("VAV-2-14"));
    }

    [Fact]
    public void A_quoted_phrase_must_appear_as_written_in_one_field()
    {
        var f = TextFilter.Parse("\"supply fan\"");
        Assert.True(f.Matches("AHU supply fan status"));
        Assert.False(f.Matches("supply air fan"));
        Assert.False(f.Matches("supply", "fan")); // never across two fields
    }

    [Fact]
    public void Null_and_empty_fields_are_skipped()
    {
        var f = TextFilter.Parse("trane");
        Assert.True(f.Matches(null, "", "Trane"));
        Assert.False(f.Matches(null, ""));
    }

    [Fact]
    public void Addresses_and_object_ids_match_as_typed()
    {
        Assert.True(TextFilter.Parse("192.168.1.20").Matches("192.168.1.20:47808"));
        Assert.True(TextFilter.Parse("av 3").Matches("AV 3"));
        Assert.True(TextFilter.Parse("ai:1").Matches("ai:1"));
        // The CLI's and Copy object ID's "av:3" finds the list's "AV 3", and the other way round.
        Assert.True(TextFilter.Parse("av:3").Matches("AV 3", "Zone Setpoint"));
        Assert.True(TextFilter.Parse("AV 3").Matches("av:3"));
        Assert.True(TextFilter.Parse("192.168.1.20:47808").Matches("192.168.1.20:47808"));
        Assert.False(TextFilter.Parse("av:3").Matches("AI 3"));
    }

    [Fact]
    public void Line_breaks_are_spaces()
    {
        // A phrase pasted with a line break in it still filters (it used to be dropped, which matched everything).
        var f = TextFilter.Parse("\"zone\ntemp\"");
        Assert.False(f.IsEmpty);
        Assert.True(f.Matches("Zone Temp"));
        Assert.False(f.Matches("Zone Setpoint"));
        // A field with a line break in it is still one field to a phrase, and never joins with the next field.
        Assert.True(TextFilter.Parse("\"line one line two\"").Matches("Line one\nline two"));
        Assert.False(TextFilter.Parse("\"temp zone\"").Matches("Zone Temp", "Zone 3"));
    }

    [Fact]
    public void Is_filters_are_plain_text_here()
    {
        // The object list's Show box does fault/alarm/override; here "is:fault" is only text.
        Assert.False(TextFilter.Parse("is:fault").Matches("Zone Temp", "Fault: open loop"));
        Assert.True(TextFilter.Parse("fault").Matches("Zone Temp", "Fault: open loop"));
    }

    [Fact]
    public void Same_words_are_the_same_filter()
    {
        Assert.True(TextFilter.Parse("Zone  temp ").SameAs(TextFilter.Parse("zone temp")));
        Assert.True(TextFilter.Parse("zone zone").SameAs(TextFilter.Parse("zone")));
        Assert.False(TextFilter.Parse("zone").SameAs(TextFilter.Parse("zone t")));
        Assert.True(TextFilter.Parse("").SameAs(TextFilter.Empty));
    }

    [Fact]
    public void Count_is_shown_only_while_filtering()
    {
        Assert.Equal("", TextFilter.CountText(40, 40, filtering: false));
        Assert.Equal("3 of 40", TextFilter.CountText(3, 40, filtering: true));
        Assert.Equal("0 of 40", TextFilter.CountText(0, 40, filtering: true));
    }

    [Fact]
    public void No_matches_only_when_the_text_hides_every_row()
    {
        Assert.True(TextFilter.NoMatches(0, 40, textFiltering: true));
        Assert.False(TextFilter.NoMatches(0, 0, textFiltering: true));   // an empty list is not "no matches"
        Assert.False(TextFilter.NoMatches(0, 40, textFiltering: false)); // only another filter (Show) hides them
        Assert.False(TextFilter.NoMatches(2, 40, textFiltering: true));
    }
}
