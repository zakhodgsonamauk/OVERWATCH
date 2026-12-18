using System;
using System.IO;
using System.Text.RegularExpressions;
using Overwatch.Comms;
using Xunit;

// Game 2026-12-18: the HQ net (RadioNet.Hq = 5) overran a per-net array sized with a literal 5,
// throwing IndexOutOfRange every frame in RadioAudioPlayer.CanPlayNow and stalling all radio playback.
public class NetSlotTests
{
    [Fact]
    public void Every_net_fits_in_the_slot_count()
    {
        foreach (RadioNet net in Enum.GetValues(typeof(RadioNet)))
            Assert.InRange((int)net, 0, RadioNetPolicy.SlotCount - 1);
    }

    [Fact]
    public void Hq_net_has_a_slot()
    {
        var slots = new float[RadioNetPolicy.SlotCount];
        slots[(int)RadioNet.Hq] = 1f;   // threw with the old size 5
        Assert.Equal(1f, slots[(int)RadioNet.Hq]);
    }

    [Fact]
    public void Per_net_arrays_in_the_player_use_the_slot_count_not_a_literal()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "src", "Audio", "RadioAudioPlayer.cs"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        string src = File.ReadAllText(Path.Combine(dir, "src", "Audio", "RadioAudioPlayer.cs"));
        Assert.Contains("_netNextStart=new float[RadioNetPolicy.SlotCount]", src);
        Assert.DoesNotMatch(new Regex(@"_netNextStart\s*=\s*new float\[\d+\]"), src);
    }
}
