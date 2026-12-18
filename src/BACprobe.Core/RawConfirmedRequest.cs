using System.IO.BACnet;
using System.IO.BACnet.Serialize;
using System.Runtime.CompilerServices;

namespace BACprobe.Core;

/// <summary>
/// Sends a confirmed request whose service data BACprobe encoded itself, through the library's own request tracking (invoke id,
/// retries, segmented answers, errors), and returns the answer's service data as received. Used where the library's encoder or
/// decoder would change bytes that must go back to the device exactly (alarm time stamps).
/// </summary>
public static class RawConfirmedRequest
{
    // The library hands out invoke ids from this counter for every request it sends. Taking ours from the same counter keeps them
    // unique among the requests in flight, so answers are never matched to the wrong one (they are matched by invoke id alone).
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invokeId")]
    private static extern ref int InvokeIdCounter(BacnetClient client);

    /// <summary>The next invoke id, from the library's own counter.</summary>
    public static byte NextInvokeId(BacnetClient client) => (byte)Interlocked.Increment(ref InvokeIdCounter(client));

    /// <summary>
    /// Send <paramref name="serviceData"/> as <paramref name="service"/> and wait for the answer: the complex ack's service data,
    /// or an empty array for a simple ack. A refusal throws as the library's own methods do ("Error from device: ...",
    /// "Reject from device ...", "Abort from device ..."); no answer after every retry throws <see cref="TimeoutException"/>.
    /// </summary>
    public static async Task<byte[]> SendAsync(BacnetClient client, BacnetAddress address, BacnetConfirmedServices service,
        byte[] serviceData, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); // nothing goes on the wire once the caller has given up
        var invokeId = NextInvokeId(client);
        var transport = client.Transport;
        var buffer = client.GetEncodeBuffer(transport.HeaderLength);
        NPDU.Encode(buffer, BacnetNpduControls.PriorityNormalMessage | BacnetNpduControls.ExpectingReply, address.RoutedSource, address.RoutedDestination);
        var pdu = client.MaxSegments != BacnetMaxSegments.MAX_SEG0
            ? BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST | BacnetPduTypes.SEGMENTED_RESPONSE_ACCEPTED
            : BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST;
        APDU.EncodeConfirmedServiceRequest(buffer, pdu, service, client.MaxSegments, transport.MaxAdpuLength, invokeId);
        buffer.Add(serviceData, serviceData.Length);

        using var result = new BacnetAsyncResult(client, address, invokeId, buffer.buffer, buffer.offset - transport.HeaderLength,
            waitForTransmit: true, client.TransmitTimeout);
        result.Resend();
        var retries = Math.Max(1, client.Retries);
        for (var attempt = 0; attempt < retries; attempt++)
        {
            if (await result.GetResultOrTimeout(client.Timeout, ct).ConfigureAwait(false))
            {
                if (result.Error is { } error) throw error;
                return result.Result ?? [];
            }
            if (attempt < retries - 1)
            {
                ct.ThrowIfCancellationRequested();
                result.Resend();
            }
        }
        throw new TimeoutException($"Failed to send {service} to {address}: no answer after {retries} tries.");
    }
}
