using System.IO.BACnet;
using BACprobe.Core;
using BACprobe.Core.Writing;

// The library throws plain System.Exception for these, so the tests must too.
#pragma warning disable CA2201

namespace BACprobe.Core.Tests;

/// <summary>The library's exact wording (BACnet 4.0.0 source) for "no answer" versus "the device said no".</summary>
public class BacnetFailureTests
{
    [Theory]
    // ReadPropertyAsync: a plain Exception with no "timeout" in it. This one used to slip through.
    [InlineData("Failed to read property PROP_PRESENT_VALUE of OBJECT_ANALOG_INPUT:1 from 192.168.1.5:47808")]
    // The params-array ReadPropertyMultipleAsync overload: also a plain Exception.
    [InlineData("Failed to read multiple properties of OBJECT_DEVICE:1001 from 192.168.1.5:47808")]
    [InlineData("Wait Timeout")]  // Begin/End and synchronous methods
    [InlineData("Write Timeout")] // the transport could not send (an MS/TP master that never got the token)
    public void Library_no_answer_messages_are_timeouts(string message)
    {
        Assert.True(BacnetFailure.IsTimeout(new Exception(message)));
        Assert.True(BacnetFailure.IsTimeoutMessage(message));
    }

    [Fact]
    public void Every_TimeoutException_is_a_timeout_whatever_its_text()
    {
        Assert.True(BacnetFailure.IsTimeout(new TimeoutException("Failed to write property PROP_PRESENT_VALUE of OBJECT_ANALOG_VALUE:1 on 10.0.0.2:47808")));
        Assert.True(BacnetFailure.IsTimeout(new TimeoutException("The device stopped answering (Wait Timeout).")));
    }

    [Theory]
    // A device (or a router in front of one) answering with a timeout code is still an answer: it is not silence.
    [InlineData("Error from device: ERROR_CLASS_COMMUNICATION - ERROR_CODE_TIMEOUT")]
    [InlineData("Abort from device, reason: TSM_TIMEOUT")]
    [InlineData("Abort from device, reason: APPLICATION_EXCEEDED_REPLY_TIME")]
    [InlineData("Reject from device, reason: UNRECOGNIZED_SERVICE")]
    [InlineData("Error from device: ERROR_CLASS_PROPERTY - ERROR_CODE_UNKNOWN_PROPERTY")]
    [InlineData("Write Exception: An existing connection was forcibly closed")]
    public void Device_answers_and_local_errors_are_not_timeouts(string message)
    {
        Assert.False(BacnetFailure.IsTimeout(new Exception(message)));
        Assert.False(BacnetFailure.IsTimeoutMessage(message));
    }

    [Fact]
    public void A_single_wrapped_exception_is_judged_by_what_it_wraps()
    {
        Assert.True(BacnetFailure.IsTimeout(new AggregateException(new Exception("Wait Timeout"))));
        Assert.False(BacnetFailure.IsTimeout(new AggregateException(new Exception("Error from device: ERROR_CLASS_OBJECT - ERROR_CODE_UNKNOWN_OBJECT"))));
    }

    [Fact]
    public void A_write_that_timed_out_says_so_even_though_the_message_does_not_contain_timeout()
    {
        var device = new BACprobe.Core.Discovery.DiscoveredDevice { InstanceId = 1, Address = new BacnetAddress(BacnetAddressTypes.IP, "10.0.0.2:47808"), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999 };
        var request = new WriteRequest(device, "AHU-1", new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, 1), "Zone Setpoint",
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, 72f), "72", 8);
        var ex = new TimeoutException("Failed to write property PROP_PRESENT_VALUE of OBJECT_ANALOG_VALUE:1 on 10.0.0.2:47808");
        var c = WriteExplainer.ExplainFailure(request, ex.Message, null, WriteErrors.IsTimeout(ex));
        Assert.Contains("did not answer", c.Headline);
        Assert.Contains("did not answer", WriteErrors.Explain(ex).Summary);
    }
}
