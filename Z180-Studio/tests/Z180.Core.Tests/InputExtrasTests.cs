using System.Text;
using Z180.Core.Graphics;

namespace Z180.Core.Tests;

/// <summary>Paddle, dial, LED and sound (Studio 1.9, the HHB-Z180 handheld): frames, MOUSE bits, reporting rule.</summary>
public class InputExtrasTests
{
    [Fact]
    public void Mouse_parameter_is_a_set_of_inputs()
    {
        var d = new GfxDisplay();
        d.Execute(new byte[] { GfxProtocol.Mouse, 2 });
        Assert.True(d.ButtonMode);
        Assert.False(d.MouseRequested || d.PaddleMode || d.DialMode);
        d.Execute(new byte[] { GfxProtocol.Mouse, 2 | 4 | 1 });
        Assert.True(d.ButtonMode && d.PaddleMode && d.MouseRequested);
        Assert.False(d.DialMode);
        Assert.True(d.TakeMouseRequest());                     // the click goes, buttons and paddle stay
        Assert.False(d.MouseRequested);
        Assert.True(d.ButtonMode && d.PaddleMode);
        d.Execute(new byte[] { GfxProtocol.Mouse, 8 });
        Assert.True(d.DialMode);
        Assert.False(d.ButtonMode);
    }

    [Fact]
    public void Led_and_sound_frames_draw_nothing()
    {
        var d = new GfxDisplay();
        var sounds = new List<(int, int)>();
        d.Sound += (n, ms) => sounds.Add((n, ms));
        int version = d.Version;
        Assert.True(d.Execute(new byte[] { GfxProtocol.Led, 3 }));
        Assert.Equal(3, d.LedState);
        Assert.True(d.Execute(new byte[] { GfxProtocol.Sound, 69, 0x2C, 0x01 }));
        Assert.Equal((69, 300), sounds.Single());
        Assert.Equal(version, d.Version);
        Assert.Equal(0, d.FramesExecuted);
        d.Execute(new byte[] { GfxProtocol.Mouse, 0 });          // inputs off: LED off
        Assert.Equal(0, d.LedState);
        Assert.Equal(440, GfxProtocol.NoteHz(69), 6);
    }

    [Fact]
    public void Decoder_takes_led_and_sound_as_frames()
    {
        var dec = new GfxDecoder();
        var frames = new List<byte[]>();
        dec.Frame += frames.Add;
        byte[] text = dec.Feed(new byte[] { 0x08, 2, 0x1D, 1, 0x08, 4, 0x1E, 60, 100, 0, (byte)'A' });
        Assert.Equal("A", Encoding.ASCII.GetString(text));
        Assert.Equal(2, frames.Count);
        Assert.False(GfxProtocol.IsValid(GfxProtocol.Led, 3));
        Assert.False(GfxProtocol.IsValid(GfxProtocol.Sound, 2));
    }

    [Fact]
    public void Reporter_sends_at_once_on_change_and_every_half_second()
    {
        var r = new InputReporter { Paddle = 0x80, Dial = 300 };
        Assert.Null(r.Next(false, false, 0));
        Assert.Equal("\u000E80", Encoding.ASCII.GetString(r.Next(true, true, 0)!));       // asked for: at once
        Assert.Equal("\u000F2C", Encoding.ASCII.GetString(r.Next(true, true, 1)!));       // 300 modulo 256
        Assert.Null(r.Next(true, true, 5));
        r.Paddle = 0x81;
        Assert.Null(r.Next(true, true, 10));                                                // at most every 20 ms
        Assert.Equal("\u000E81", Encoding.ASCII.GetString(r.Next(true, true, 25)!));
        Assert.Null(r.Next(true, true, 100));
        Assert.Equal("\u000F2C", Encoding.ASCII.GetString(r.Next(true, true, 501)!));     // repeated
        Assert.Equal("\u000E81", Encoding.ASCII.GetString(r.Next(true, true, 525)!));
        Assert.Null(r.Next(false, false, 600));                                             // no request: nothing
        Assert.Equal("\u000E81", Encoding.ASCII.GetString(r.Next(true, false, 601)!));    // asked again: at once
    }
}
