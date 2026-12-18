using System.IO.BACnet;
using BACprobe.Core.Discovery;
using BACprobe.Core.Mstp;

namespace BACprobe.Core.Tests;

/// <summary>
/// A serial port that can be "unplugged": afterwards it behaves like the library's <c>BacnetSerialPortTransport</c> does on a
/// removed USB adapter (every read returns -1 straight away, writes throw).
/// </summary>
internal sealed class UnpluggableSerial(IBacnetSerialTransport inner) : IBacnetSerialTransport
{
    public volatile bool Unplugged;
    public int Reads;

    public int BytesToRead => Unplugged ? 0 : inner.BytesToRead;
    public void Open() => inner.Open();
    public void Close() => inner.Close();
    public void Dispose() => inner.Dispose();

    public int Read(byte[] buffer, int offset, int length, int timeoutMs)
    {
        Interlocked.Increment(ref Reads);
        return Unplugged ? -1 : inner.Read(buffer, offset, length, timeoutMs);
    }

    public void Write(byte[] buffer, int offset, int length)
    {
        if (Unplugged) throw new IOException("The device does not recognize the command.");
        inner.Write(buffer, offset, length);
    }
}

/// <summary>A port that never has anything to read: every read times out.</summary>
internal sealed class SilentSerial : IBacnetSerialTransport
{
    public int BytesToRead => 0;
    public void Open() { }
    public void Close() { }
    public void Dispose() { }
    public void Write(byte[] buffer, int offset, int length) { }
    public int Read(byte[] buffer, int offset, int length, int timeoutMs) => -BacnetMstpProtocolTransport.ETIMEDOUT;
}

public class MstpSerialGuardTests
{
    [Fact]
    public void An_unplugged_port_is_reported_once_with_a_cause_and_a_next_step()
    {
        var port = new UnpluggableSerial(new SilentSerial());
        var guard = new MstpSerialGuard(port, "COM7");
        var lost = new List<string>();
        guard.Lost += lost.Add;
        var buf = new byte[8];

        Assert.Equal(-BacnetMstpProtocolTransport.ETIMEDOUT, guard.Read(buf, 0, 8, 10));
        port.Unplugged = true;
        for (var i = 1; i < MstpSerialGuard.FailuresInARow; i++) Assert.Equal(-1, guard.Read(buf, 0, 8, 10)); // a hiccup or two is allowed
        Assert.Throws<MstpLinkLostException>(() => guard.Read(buf, 0, 8, 10));  // then the library's thread is stopped
        Assert.Throws<MstpLinkLostException>(() => guard.Write(buf, 0, 8));
        Assert.Throws<MstpLinkLostException>(() => guard.Read(buf, 0, 8, 10));

        var text = Assert.Single(lost);
        Assert.Contains("COM7", text);
        Assert.Contains("Likely cause", text);
        Assert.Contains("Next step", text);
        Assert.True(guard.IsLost);
    }

    [Fact]
    public void A_failed_write_counts_as_lost_at_once()
    {
        var port = new UnpluggableSerial(new SilentSerial()) { Unplugged = true };
        var guard = new MstpSerialGuard(port, "COM7");
        string? lost = null;
        guard.Lost += m => lost = m;
        Assert.Throws<MstpLinkLostException>(() => guard.Write(new byte[8], 0, 8));
        Assert.Contains("does not recognize the command", lost);
    }

    [Fact]
    public void Leaving_the_trunk_is_not_an_unplugged_adapter()
    {
        var port = new UnpluggableSerial(new SilentSerial());
        var guard = new MstpSerialGuard(port, "COM7");
        var raised = false;
        guard.Lost += _ => raised = true;
        guard.Close();
        port.Unplugged = true; // a closed port reads as -1, like an unplugged one
        for (var i = 0; i < 10; i++) guard.Read(new byte[8], 0, 8, 10);
        Assert.False(raised);
    }

    [Fact]
    public void A_good_read_resets_the_count()
    {
        var port = new UnpluggableSerial(new SilentSerial());
        var guard = new MstpSerialGuard(port, "COM7");
        var raised = false;
        guard.Lost += _ => raised = true;
        for (var i = 0; i < 10; i++)
        {
            port.Unplugged = i % 2 == 0; // fails every other read, never three in a row
            guard.Read(new byte[8], 0, 8, 10);
        }
        Assert.False(raised);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Pulling_the_cable_while_joined_is_reported_and_stops_the_library_thread()
    {
        var (wireA, wireB) = LoopbackSerial.Pair();
        var plug = new UnpluggableSerial(wireA);
        var guard = new MstpSerialGuard(plug, "COM9");
        var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.Lost += m => lost.TrySetResult(m);

        using var bacprobeSide = new BacnetMstpProtocolTransport(guard, sourceAddress: 5, maxMaster: MstpJoinPlanner.MaxMasterFor(5, 1), maxInfoFrames: 1);
        using var deviceSide = new BacnetMstpProtocolTransport(wireB, sourceAddress: 1, maxMaster: 127, maxInfoFrames: 1);
        using var device = new BacnetClient(deviceSide, 3000, 1);
        device.OnWhoIs += (sender, _, _, _) => sender.Iam(1001, BacnetSegmentations.SEGMENTATION_NONE);
        device.Start();
        using var svc = DiscoveryService.ForTransport(bacprobeSide, timeoutMs: 3000, retries: 1);
        svc.Start();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        var found = false;
        while (!found && DateTime.UtcNow < deadline)
            found = (await svc.WhoIsAsync(-1, -1, TimeSpan.FromSeconds(2))).Any(d => d.InstanceId == 1001);
        Assert.True(found, "the ring never formed");

        plug.Unplugged = true;
        var message = await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("COM9", message);

        // The library's thread has stopped, rather than spinning on a dead port.
        var stopped = DateTime.UtcNow.AddSeconds(5);
        while (bacprobeSide.IsRunning && DateTime.UtcNow < stopped) await Task.Delay(50);
        Assert.False(bacprobeSide.IsRunning);
        var reads = plug.Reads;
        await Task.Delay(300);
        Assert.Equal(reads, plug.Reads);
    }

    private static byte[] Frame(MstpFrameType type, byte to, byte from) => MstpCrc.Encode((byte)type, to, from, []);

    private static byte[] ReadAll(IBacnetSerialTransport port, int timeoutMs = 50)
    {
        var got = new List<byte>();
        var buf = new byte[64];
        int n;
        while ((n = port.Read(buf, 0, buf.Length, timeoutMs)) > 0) got.AddRange(buf.AsSpan(0, n).ToArray());
        return [.. got];
    }

    [Fact]
    public void An_echo_of_our_own_frame_is_removed()
    {
        var (mine, theirs) = LoopbackSerial.Pair(echoOnA: true);
        var guard = new MstpSerialGuard(mine, "COM7");
        var token = Frame(MstpFrameType.Token, 2, 5);
        guard.Write(token, 0, token.Length);
        var reply = Frame(MstpFrameType.Token, 5, 2);
        theirs.Write(reply, 0, reply.Length);

        var noticed = 0;
        guard.EchoNoticed += () => noticed++;
        Assert.Equal(reply, ReadAll(guard));
        Assert.Equal(1, guard.EchoesRemoved);
        Assert.Equal(1, noticed);
        Assert.Equal(token, ReadAll(theirs)); // the other end still got it
    }

    [Fact]
    public void Two_frames_sent_before_reading_both_come_back_and_are_both_removed()
    {
        // The library sends a frame that needs no reply and then passes the token, all before it reads again.
        var (mine, theirs) = LoopbackSerial.Pair(echoOnA: true);
        var guard = new MstpSerialGuard(mine, "COM7");
        var data = MstpCrc.Encode((byte)MstpFrameType.BacnetDataNotExpectingReply, 255, 5, [1, 0, 0x10, 0x00]);
        var token = Frame(MstpFrameType.Token, 2, 5);
        guard.Write(data, 0, data.Length);
        guard.Write(token, 0, token.Length);
        var reply = Frame(MstpFrameType.Token, 5, 2);
        theirs.Write(reply, 0, reply.Length);

        Assert.Equal(reply, ReadAll(guard));
        Assert.Equal(2, guard.EchoesRemoved);
    }

    [Fact]
    public void Without_an_echo_a_frame_that_starts_like_ours_arrives_whole()
    {
        // No echo: the next bytes are another node's frame, which starts 55 FF 00 like our token. Nothing may be lost.
        var (mine, theirs) = LoopbackSerial.Pair();
        var guard = new MstpSerialGuard(mine, "COM7");
        var token = Frame(MstpFrameType.Token, 2, 5);
        guard.Write(token, 0, token.Length);
        var other = Frame(MstpFrameType.Token, 3, 2);
        theirs.Write(other, 0, other.Length);

        Assert.Equal(other, ReadAll(guard));
        Assert.Equal(0, guard.EchoesRemoved);
    }

    [Fact]
    public void Bytes_held_back_as_a_possible_echo_are_passed_on_when_the_rest_never_comes()
    {
        var (mine, theirs) = LoopbackSerial.Pair();
        var guard = new MstpSerialGuard(mine, "COM7");
        var token = Frame(MstpFrameType.Token, 2, 5);
        guard.Write(token, 0, token.Length);
        theirs.Write([0x55, 0xFF], 0, 2); // the start of a frame, then silence

        Assert.Equal([0x55, 0xFF], ReadAll(guard));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task A_ring_forms_through_an_adapter_that_echoes()
    {
        // Without the guard this ring never forms: the library takes its own echoed token and polls for frames from others.
        var (wireA, wireB) = LoopbackSerial.Pair(echoOnA: true);
        var guard = new MstpSerialGuard(wireA, "COM9");
        using var bacprobeSide = new BacnetMstpProtocolTransport(guard, sourceAddress: 5, maxMaster: MstpJoinPlanner.MaxMasterFor(5, 1), maxInfoFrames: 1);
        using var deviceSide = new BacnetMstpProtocolTransport(wireB, sourceAddress: 1, maxMaster: 127, maxInfoFrames: 1);
        using var device = new BacnetClient(deviceSide, 3000, 1);
        device.OnWhoIs += (sender, _, _, _) => sender.Iam(1001, BacnetSegmentations.SEGMENTATION_NONE);
        device.Start();
        using var svc = DiscoveryService.ForTransport(bacprobeSide, timeoutMs: 3000, retries: 1);
        svc.Start();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        var found = false;
        while (!found && DateTime.UtcNow < deadline)
            found = (await svc.WhoIsAsync(-1, -1, TimeSpan.FromSeconds(2))).Any(d => d.InstanceId == 1001);
        Assert.True(found);
        Assert.True(guard.EchoesRemoved > 0);
    }
}
