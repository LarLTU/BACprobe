namespace BACprobe.Core.Mstp;

/// <summary>
/// A made-up MS/TP capture for trying the monitor without hardware (the MS/TP counterpart of <c>bacprobe simulate</c>).
/// Masters 1, 2, 3, 5 and 7 pass the token round; MAC 7 is dead (never takes it), MAC 5 has a bad connection (its
/// transmissions often arrive damaged), and a little noise is thrown in. MAC 5, the highest master, polls for new masters
/// up to MAC 8 and wraps back to 0: its Max_Master is 8.
/// </summary>
public static class MstpSampleCapture
{
    public static byte[] Build(int laps = 40, int seed = 7)
    {
        var rng = new Random(seed);
        var bytes = new List<byte>();
        byte[] Token(byte from, byte to) => MstpCrc.Encode((byte)MstpFrameType.Token, to, from, []);

        // The highest master (5) polls up to its Max_Master of 8, then wraps to 0. Nobody answers.
        foreach (byte mac in new byte[] { 6, 7, 8, 0 })
            bytes.AddRange(MstpCrc.Encode((byte)MstpFrameType.PollForMaster, mac, 5, []));

        for (var i = 0; i < laps; i++)
        {
            bytes.AddRange(Token(1, 2));
            bytes.AddRange(MstpCrc.Encode((byte)MstpFrameType.BacnetDataExpectingReply, 3, 2, [0x01, 0x04, 0x00, 0x05, 0x01, 0x0C]));
            bytes.AddRange(MstpCrc.Encode((byte)MstpFrameType.BacnetDataNotExpectingReply, 2, 3, [0x01, 0x00, 0x30, 0x01, 0x3E, 0x44]));
            bytes.AddRange(Token(2, 3));
            bytes.AddRange(Token(3, 7));   // MAC 7 never answers...
            bytes.AddRange(Token(3, 1));   // ...so MAC 3 gives up and passes it on
            bytes.AddRange(Token(1, 5));   // MAC 5 has a bad drop: two turns in three, what it sends arrives damaged
            var fromFive = Token(5, 1);
            if (i % 3 != 0) fromFive[3] ^= 0x08;
            bytes.AddRange(fromFive);
            if (rng.Next(12) == 0)         // a burst of line noise now and then
                bytes.AddRange(Enumerable.Range(0, rng.Next(2, 6)).Select(_ => (byte)rng.Next(256)));
            if (rng.Next(25) == 0)         // and the odd damaged frame
            {
                var bad = Token(1, 2);
                bad[3] ^= 0x08;
                bytes.AddRange(bad);
            }
        }
        return [.. bytes];
    }
}
