using System;
using System.Runtime.InteropServices;

namespace Game_Clipping
{
    // The "clip saved" sound, made in code (no sound files). Several styles to pick from in Settings.
    public static class SaveSound
    {
        public static readonly string[] Styles = { "Chime", "Pop", "Shutter", "Rise" };

        private const int Rate = 44100;
        private static GCHandle pinned;   // the sound being played, fixed in memory until the next one

        public static void Play() => Play(ClipperState.Settings.SaveSoundStyle, ClipperState.Settings.SaveSoundVolume);

        public static void Play(string style, int volumePercent)
        {
            try
            {
                float[] mix = style switch
                {
                    "Pop" => Pop(),
                    "Shutter" => Shutter(),
                    "Rise" => Rise(),
                    _ => Chime(),
                };
                byte[] wav = ToWav(mix, Math.Clamp(volumePercent, 0, 100) / 100f);

                PlaySound(IntPtr.Zero, IntPtr.Zero, 0);           // stop the previous one before freeing it
                if (pinned.IsAllocated) pinned.Free();
                pinned = GCHandle.Alloc(wav, GCHandleType.Pinned);
                PlaySound(pinned.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
            catch { }
        }

        // ---------- The sounds ----------

        // Two soft bell notes that overlap, with a little room echo
        private static float[] Chime()
        {
            var buf = new float[Seconds(0.9)];
            Bell(buf, 0.00, 1318.5, 0.55);   // E6
            Bell(buf, 0.11, 1975.5, 0.45);   // B6
            Echo(buf, 0.045, 0.22);
            return buf;
        }

        // A quick rounded "bloop" (pitch slides up)
        private static float[] Pop()
        {
            var buf = new float[Seconds(0.25)];
            double phase = 0;
            for (int i = 0; i < Seconds(0.12); i++)
            {
                double t = (double)i / Rate;
                double freq = 520 + 900 * Math.Min(1, t / 0.06);      // 520 → 1420 Hz
                phase += 2 * Math.PI * freq / Rate;
                double env = Attack(i, 0.003) * Math.Exp(-t / 0.035);
                buf[i] += (float)(Math.Sin(phase) * env * 0.8);
            }
            Echo(buf, 0.03, 0.15);
            return buf;
        }

        // A camera-style double click (filtered noise)
        private static float[] Shutter()
        {
            var buf = new float[Seconds(0.25)];
            var rng = new Random(7);   // same "random" every time, so the sound never changes
            void Click(double at, double length, double tone, double amp)
            {
                int start = Seconds(at);
                double lp = 0;
                for (int i = 0; i < Seconds(length) && start + i < buf.Length; i++)
                {
                    double t = (double)i / Rate;
                    double noise = rng.NextDouble() * 2 - 1;
                    lp += tone * (noise - lp);   // simple low-pass: softer, less hiss
                    buf[start + i] += (float)(lp * Attack(i, 0.001) * Math.Exp(-t / (length / 4)) * amp);
                }
            }
            Click(0.000, 0.030, 0.55, 1.4);
            Click(0.065, 0.045, 0.35, 1.2);
            return buf;
        }

        // Three quick rising marimba-ish notes
        private static float[] Rise()
        {
            var buf = new float[Seconds(0.7)];
            double[] notes = { 1046.5, 1318.5, 1568.0 };   // C6 E6 G6
            for (int n = 0; n < notes.Length; n++)
                Mallet(buf, n * 0.075, notes[n], 0.5);
            Echo(buf, 0.05, 0.18);
            return buf;
        }

        // ---------- Building blocks ----------

        // Bell: the note plus a few quieter overtones, fading slowly
        private static void Bell(float[] buf, double at, double freq, double amp)
        {
            (double ratio, double level, double decay)[] partials = { (1.0, 1.0, 0.30), (2.0, 0.30, 0.16), (3.01, 0.10, 0.09), (4.2, 0.05, 0.05) };
            int start = Seconds(at);
            for (int i = 0; start + i < buf.Length; i++)
            {
                double t = (double)i / Rate, s = 0;
                foreach (var (ratio, level, decay) in partials)
                    s += Math.Sin(2 * Math.PI * freq * ratio * t) * level * Math.Exp(-t / decay);
                buf[start + i] += (float)(s * Attack(i, 0.004) * amp);
            }
        }

        // Mallet (marimba-like): note + a quick bright "tock" at 4x, short decay
        private static void Mallet(float[] buf, double at, double freq, double amp)
        {
            int start = Seconds(at);
            for (int i = 0; i < Seconds(0.35) && start + i < buf.Length; i++)
            {
                double t = (double)i / Rate;
                double s = Math.Sin(2 * Math.PI * freq * t) * Math.Exp(-t / 0.09)
                         + Math.Sin(2 * Math.PI * freq * 4 * t) * 0.25 * Math.Exp(-t / 0.015);
                buf[start + i] += (float)(s * Attack(i, 0.002) * amp);
            }
        }

        // Small room: a few fading copies of the sound
        private static void Echo(float[] buf, double delaySeconds, double feedback)
        {
            int d = Seconds(delaySeconds);
            for (int i = d; i < buf.Length; i++) buf[i] += buf[i - d] * (float)feedback;
        }

        private static double Attack(int sample, double seconds) => Math.Min(1, sample / (Rate * seconds));
        private static int Seconds(double s) => (int)(s * Rate);

        // 16-bit mono WAV in memory, with a soft limit so it never crackles
        private static byte[] ToWav(float[] mix, float volume)
        {
            float peak = 0;
            foreach (var v in mix) peak = Math.Max(peak, Math.Abs(v));
            float scale = (peak > 0 ? 0.9f / peak : 1) * volume * 0.6f;   // 0.6: not too loud at 100%

            int dataBytes = mix.Length * 2;
            var bytes = new byte[44 + dataBytes];
            void Str(int at, string s) { for (int k = 0; k < 4; k++) bytes[at + k] = (byte)s[k]; }
            void I32(int at, int v) => BitConverter.GetBytes(v).CopyTo(bytes, at);
            void I16(int at, short v) => BitConverter.GetBytes(v).CopyTo(bytes, at);
            Str(0, "RIFF"); I32(4, 36 + dataBytes); Str(8, "WAVE");
            Str(12, "fmt "); I32(16, 16); I16(20, 1); I16(22, 1); I32(24, Rate); I32(28, Rate * 2); I16(32, 2); I16(34, 16);
            Str(36, "data"); I32(40, dataBytes);
            for (int i = 0; i < mix.Length; i++)
            {
                float s = MathF.Tanh(mix[i] * scale * 1.2f);   // gentle limiter
                BitConverter.GetBytes((short)(s * short.MaxValue)).CopyTo(bytes, 44 + i * 2);
            }
            return bytes;
        }

        private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;
        [DllImport("winmm.dll")] private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
    }
}
