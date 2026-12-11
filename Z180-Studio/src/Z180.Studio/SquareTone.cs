using System.Runtime.InteropServices;
using Z180.Core.Graphics;

namespace Z180.Studio;

/// <summary>
/// SOUND frames and VDP tones: a MIDI note or a frequency as a square wave, played from memory with winmm (asynchronous; a new note stops the
/// one before). ms 0 = until the next SOUND (looped), note 0 = silence. The HHB-Z180 handheld plays the same note
/// with the Gameduino's synthesizer.
/// </summary>
public sealed class SquareTone : IDisposable
{
    private const int Rate = 22050, MaxMs = 10000;
    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004, SND_LOOP = 0x0008;

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);

    private IntPtr _playing;       // the WAV in unmanaged memory: winmm reads it while it plays

    public void Play(int note, int ms)
    {
        if (note <= 0 || note > 127) PlayHz(0, 0);
        else PlayHz(GfxProtocol.NoteHz(note), ms);
    }

    /// <summary>A square wave of <paramref name="hz"/> (0: silence) for <paramref name="ms"/> (0: until the next tone).</summary>
    public void PlayHz(double hz, int ms)
    {
        PlaySound(IntPtr.Zero, IntPtr.Zero, 0);       // stops the note before
        Free();
        if (hz < 20 || hz > Rate / 2) return;
        int period = Math.Max(2, (int)Math.Round(Rate / hz));
        bool loop = ms == 0;
        // looped: about 0.25 s of whole periods; else the duration
        int samples = loop ? Math.Max(1, Rate / 4 / period) * period : Math.Max(1, Math.Min(ms, MaxMs) * Rate / 1000);
        byte[] wav = Wav(samples, i => i % period < period / 2 ? (byte)(128 + 28) : (byte)(128 - 28));
        _playing = Marshal.AllocHGlobal(wav.Length);
        Marshal.Copy(wav, 0, _playing, wav.Length);
        PlaySound(_playing, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT | (loop ? SND_LOOP : 0));
    }

    /// <summary>8-bit mono PCM as a WAV file.</summary>
    private static byte[] Wav(int samples, Func<int, byte> sample)
    {
        var w = new byte[44 + samples];
        void Put(int at, string s) { for (int i = 0; i < 4; i++) w[at + i] = (byte)s[i]; }
        void Int(int at, int v) => BitConverter.GetBytes(v).CopyTo(w, at);
        void Short(int at, short v) => BitConverter.GetBytes(v).CopyTo(w, at);
        Put(0, "RIFF"); Int(4, 36 + samples); Put(8, "WAVE");
        Put(12, "fmt "); Int(16, 16); Short(20, 1); Short(22, 1); Int(24, Rate); Int(28, Rate); Short(32, 1); Short(34, 8);
        Put(36, "data"); Int(40, samples);
        for (int i = 0; i < samples; i++) w[44 + i] = sample(i);
        return w;
    }

    private void Free()
    {
        if (_playing == IntPtr.Zero) return;
        Marshal.FreeHGlobal(_playing);
        _playing = IntPtr.Zero;
    }

    public void Dispose()
    {
        PlaySound(IntPtr.Zero, IntPtr.Zero, 0);
        Free();
    }
}
