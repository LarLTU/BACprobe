using BACprobe.Core.Writing;
using Xunit;

namespace BACprobe.Core.Tests;

public class DeviceNumberConfirmationTests
{
    private static DeviceNumberDecision D(bool confirmGiven = false, string? value = null, bool yes = false, bool redirected = false) =>
        DeviceNumberConfirmation.Decide("5001", confirmGiven, value, yes, redirected);

    [Fact]
    public void A_matching_confirm_device_goes_ahead_with_or_without_yes_and_without_a_keyboard()
    {
        Assert.Equal(DeviceNumberCheck.GoAhead, D(true, "5001").Check);
        Assert.Equal(DeviceNumberCheck.GoAhead, D(true, " 5001 ", yes: true, redirected: true).Check);
    }

    [Fact]
    public void Yes_alone_is_refused()
    {
        var d = D(yes: true);
        Assert.Equal(DeviceNumberCheck.Refused, d.Check);
        Assert.Contains("--confirm-device 5001", d.Message);
        Assert.Contains("Likely cause", d.Message);
        Assert.Contains("Next step", d.Message);
    }

    [Theory]
    [InlineData("5002")]
    [InlineData("05001")] // not the same text: a typed confirmation is exact
    [InlineData("50011")]
    public void A_different_number_is_refused_even_with_yes(string given)
    {
        var d = D(true, given, yes: true);
        Assert.Equal(DeviceNumberCheck.Refused, d.Check);
        Assert.Contains("does not match device 5001", d.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_confirm_device_says_the_number_is_missing(string? given)
    {
        var d = D(true, given);
        Assert.Equal(DeviceNumberCheck.Refused, d.Check);
        Assert.Contains("needs the device number after it", d.Message);
    }

    [Fact]
    public void With_no_keyboard_it_is_refused_otherwise_the_number_is_asked_for()
    {
        Assert.Equal(DeviceNumberCheck.Refused, D(redirected: true).Check);
        Assert.Equal(DeviceNumberCheck.AskAtPrompt, D().Check);
        Assert.True(DeviceNumberConfirmation.Typed(" 5001\r", "5001"));
        Assert.False(DeviceNumberConfirmation.Typed("y", "5001"));
        Assert.False(DeviceNumberConfirmation.Typed(null, "5001"));
    }
}
