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
}
