using System.IO;
using System.Media;

namespace MaydayModManager;

internal static class UiSound
{
    internal enum Cue { Hover, Press, Click, On, Off }

    private static readonly Lazy<SoundPlayer[]> Players = new(() =>
    [
        Synthesize(0.95, 0.11), Synthesize(0.88, 0.16), Synthesize(1.0, 0.28),
        Synthesize(1.18, 0.27), Synthesize(0.90, 0.27)
    ]);
    private static long lastHover;
    internal static bool Enabled { get; set; } = true;

    internal static void Play(Cue cue)
    {
        if (!Enabled) return;
        if (cue == Cue.Hover)
        {
            long now = Environment.TickCount64;
            if (now - lastHover < 65) return;
            lastHover = now;
        }

        try { Players.Value[(int)cue].Play(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException) { }
    }

    private static SoundPlayer Synthesize(double pitch, double volume)
    {
        const int sampleRate = 22050;
        const int sampleCount = 480;
        var wave = new MemoryStream(44 + sampleCount * 2);
        using var writer = new BinaryWriter(wave, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + sampleCount * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(sampleCount * 2);
        double filtered = 0;
        for (int index = 0; index < sampleCount; index++)
        {
            double time = (double)index / sampleRate;
            double phase = 2 * Math.PI * pitch * (580 - 4400 * time) * time;
            double envelope = Math.Min(1, index / 17.0) * Math.Exp(-250 * time) * (1 - (double)index / sampleCount);
            double tone = Math.Sin(phase) + 0.25 * Math.Sin(phase * 1.83);
            filtered += 0.27 * (tone * envelope - filtered);
            writer.Write((short)(short.MaxValue * volume * filtered));
        }
        wave.Position = 0;
        return new SoundPlayer(wave);
    }
}
