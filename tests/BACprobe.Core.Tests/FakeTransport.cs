using System.Collections.Concurrent;
using System.IO.BACnet;
using System.IO.BACnet.Serialize;

namespace BACprobe.Core.Tests;

/// <summary>
/// An in-memory BACnet transport: records what the client sends and lets a test play the devices' answers, so client-side logic
/// (discovery, COV sessions) can be tested without UDP or a simulator.
/// </summary>
internal sealed class FakeTransport : IBacnetTransport
{
    public sealed record Sent(BacnetPduTypes Pdu, byte Service, byte InvokeId, byte[] Apdu, int ServiceOffset, BacnetAddress To)
    {
        /// <summary>The network and MAC the NPDU names (DNET/DADR), for a message meant for a device behind a router; null otherwise.</summary>
        public BacnetAddress? NpduDestination { get; init; }
    }

    public readonly ConcurrentQueue<Sent> Outbox = new();

    /// <summary>Called for each packet the client sends; answer with <see cref="Deliver"/> (from another thread is fine).</summary>
    public Action<Sent>? OnSend { get; set; }

    public byte MaxInfoFrames { get; set; } = 1;
    public int HeaderLength => 0;
    public int MaxBufferLength => 1500;
    public BacnetAddressTypes Type => BacnetAddressTypes.IP;
    public BacnetMaxAdpu MaxAdpuLength => BacnetMaxAdpu.MAX_APDU1476;
    public event MessageRecievedHandler? MessageRecieved;

    public void Start() { }
    public BacnetAddress GetBroadcastAddress() => new(BacnetAddressTypes.IP, "255.255.255.255:47808");
    public bool WaitForAllTransmits(int timeout) => true;
    public void Dispose() { }

    public int Send(byte[] buffer, int offset, int dataLength, BacnetAddress address, bool waitForTransmission, int timeout)
    {
        var npdu = NPDU.Decode(buffer, offset, out var function, out var destination, out _, out _, out _, out _);
        if ((function & BacnetNpduControls.NetworkLayerMessage) == 0 && npdu > 0)
        {
            var apdu = buffer.AsSpan(offset + npdu, dataLength - npdu).ToArray();
            var pdu = (BacnetPduTypes)(apdu[0] & 0xF0);
            var sent = pdu switch
            {
                BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST => new Sent(pdu, apdu[1], 0, apdu, 2, address),
                BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST => new Sent(pdu, apdu[3], apdu[2], apdu, 4, address),
                _ => new Sent(pdu, 0, apdu.Length > 1 ? apdu[1] : (byte)0, apdu, apdu.Length, address),
            };
            sent = sent with { NpduDestination = destination };
            Outbox.Enqueue(sent);
            OnSend?.Invoke(sent);
        }
        return dataLength;
    }

    /// <summary>Hand the client a message (NPDU and APDU) as if <paramref name="from"/> sent it.</summary>
    public void Deliver(byte[] message, BacnetAddress from) =>
        MessageRecieved?.Invoke(this, message, 0, message.Length, new BacnetAddress(from.type, from.net, from.adr));

    public static BacnetAddress Ip(string endpoint) => new(BacnetAddressTypes.IP, endpoint);

    public static byte[] IAm(uint device, ushort vendor = 999)
    {
        var b = new EncodeBuffer();
        NPDU.Encode(b, BacnetNpduControls.PriorityNormalMessage, null, null);
        APDU.EncodeUnconfirmedServiceRequest(b, BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST, BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_I_AM);
        Services.EncodeIamBroadcast(b, device, 1476, BacnetSegmentations.SEGMENTATION_BOTH, vendor);
        return b.buffer.AsSpan(0, b.offset).ToArray();
    }

    /// <summary>A ReadProperty answer carrying <paramref name="values"/>.</summary>
    public static byte[] ReadPropertyAck(Sent request, IEnumerable<BacnetValue> values)
    {
        Services.DecodeReadProperty(request.Apdu, request.ServiceOffset, request.Apdu.Length - request.ServiceOffset, out var objectId, out var property);
        var b = new EncodeBuffer();
        NPDU.Encode(b, BacnetNpduControls.PriorityNormalMessage, null, null);
        APDU.EncodeComplexAck(b, BacnetPduTypes.PDU_TYPE_COMPLEX_ACK, BacnetConfirmedServices.SERVICE_CONFIRMED_READ_PROPERTY, request.InvokeId);
        Services.EncodeReadPropertyAcknowledge(b, objectId, property.propertyIdentifier, property.propertyArrayIndex, values);
        return b.buffer.AsSpan(0, b.offset).ToArray();
    }

    /// <summary>A complex ack carrying <paramref name="serviceData"/> exactly as given (bytes a test wrote by hand).</summary>
    public static byte[] ComplexAck(BacnetConfirmedServices service, byte invokeId, byte[] serviceData)
    {
        var b = new EncodeBuffer();
        NPDU.Encode(b, BacnetNpduControls.PriorityNormalMessage, null, null);
        APDU.EncodeComplexAck(b, BacnetPduTypes.PDU_TYPE_COMPLEX_ACK, service, invokeId);
        b.Add(serviceData, serviceData.Length);
        return b.buffer.AsSpan(0, b.offset).ToArray();
    }

    /// <summary>The device refusing <paramref name="request"/> with an Error PDU.</summary>
    public static byte[] Error(Sent request, BacnetErrorClasses errorClass = BacnetErrorClasses.ERROR_CLASS_PROPERTY,
        BacnetErrorCodes errorCode = BacnetErrorCodes.ERROR_CODE_UNKNOWN_PROPERTY)
    {
        var b = new EncodeBuffer();
        NPDU.Encode(b, BacnetNpduControls.PriorityNormalMessage, null, null);
        APDU.EncodeError(b, BacnetPduTypes.PDU_TYPE_ERROR, (BacnetConfirmedServices)request.Service, request.InvokeId);
        Services.EncodeError(b, errorClass, errorCode);
        return b.buffer.AsSpan(0, b.offset).ToArray();
    }

    public static byte[] SimpleAck(BacnetConfirmedServices service, byte invokeId)
    {
        var b = new EncodeBuffer();
        NPDU.Encode(b, BacnetNpduControls.PriorityNormalMessage, null, null);
        APDU.EncodeSimpleAck(b, BacnetPduTypes.PDU_TYPE_SIMPLE_ACK, service, invokeId);
        return b.buffer.AsSpan(0, b.offset).ToArray();
    }
}
