using System.Net;
using System.Net.Sockets;

namespace BACprobe.Core.Tests;

public class BackgroundErrorsTests
{
    private static SocketException Aborted() => new((int)SocketError.OperationAborted);

    [Fact]
    public void A_receive_aborted_by_closing_the_socket_is_noise()
    {
        // The shape the finalizer hands over: the task's AggregateException around the aborted receive.
        Assert.True(BackgroundErrors.IsClosedSocketNoise(new AggregateException(Aborted())));
        Assert.True(BackgroundErrors.IsClosedSocketNoise(new AggregateException(Aborted(), Aborted())));
        Assert.True(BackgroundErrors.IsClosedSocketNoise(new AggregateException(new AggregateException(Aborted()))));
        Assert.True(BackgroundErrors.IsClosedSocketNoise(Aborted()));
    }

    [Fact]
    public void Anything_else_still_counts_as_a_bug()
    {
        Assert.False(BackgroundErrors.IsClosedSocketNoise(null));
        Assert.False(BackgroundErrors.IsClosedSocketNoise(new AggregateException()));
        Assert.False(BackgroundErrors.IsClosedSocketNoise(new AggregateException(new SocketException((int)SocketError.ConnectionReset))));
        Assert.False(BackgroundErrors.IsClosedSocketNoise(new AggregateException(new SocketException((int)SocketError.AccessDenied))));
        Assert.False(BackgroundErrors.IsClosedSocketNoise(new AggregateException(new ObjectDisposedException("UdpClient"))));
        Assert.False(BackgroundErrors.IsClosedSocketNoise(new AggregateException(new InvalidOperationException("bug"))));
        // One real error among the aborted receives must not be hidden by them.
        Assert.False(BackgroundErrors.IsClosedSocketNoise(new AggregateException(Aborted(), new FormatException("bug"))));
    }

    [Fact]
    public async Task The_real_error_from_closing_a_socket_under_a_receive_is_matched()
    {
        // What the library's transport does on every rescan: a receive is pending when the socket is closed.
        // Loopback, port picked by Windows: nothing leaves the PC.
        var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var receive = udp.ReceiveAsync();
        udp.Close();

        var ex = await Record.ExceptionAsync(() => receive);

        Assert.NotNull(ex);
        Assert.True(BackgroundErrors.IsClosedSocketNoise(new AggregateException(ex!)), ex!.ToString());
    }
}
