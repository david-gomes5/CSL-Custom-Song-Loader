using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using StageTourCustomSongs.Library;

namespace StageTourCustomSongs.Audio
{
    /// <summary>
    /// The game's song event has one programmer instrument per stem, so stems split over several files
    /// (drums_1..4.ogg, vocals_1/2.ogg, ...) are decoded with FMOD and mixed into one cached WAV.
    /// </summary>
    internal static unsafe class StemMixer
    {
        private const uint MODE_LOOP_OFF = 0x1, MODE_2D = 0x8, MODE_CREATESAMPLE = 0x100, MODE_ACCURATETIME = 0x4000;
        private const uint TIMEUNIT_PCMBYTES = 0x4;
        private const int FMT_PCM8 = 1, FMT_PCM16 = 2, FMT_PCM24 = 3, FMT_PCM32 = 4, FMT_PCMFLOAT = 5;
        private const int MixVersion = 2; // raise this when mixes should be rebuilt
        private static readonly object Lock = new();
        private static readonly Regex AnyMix = new(@"^custom_[0-9a-f]{16}_[a-z]+(_[0-9a-f]{8})?\.wav(\.tmp)?$");
        private static readonly Regex CurrentMix = new(@"^custom_[0-9a-f]{16}_[a-z]+_[0-9a-f]{8}\.wav$");

        public static string GetOrCreateMix(CustomSong song, Stem stem, List<string> files)
        {
            // The name changes with the source files or the mixing method, so an outdated mix is never reused.
            var source = MixVersion + "|" + string.Join("|", files.Select(f => $"{Path.GetFileName(f)}:{new FileInfo(f).Length}:{File.GetLastWriteTimeUtc(f).Ticks}"));
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(source))).Substring(0, 8);
            var target = Path.Combine(Plugin.CacheFolder, $"{song.Id}_{stem}_{hash}.wav".ToLowerInvariant());
            lock (Lock)
            {
                if (File.Exists(target))
                {
                    try { File.SetLastWriteTimeUtc(target, DateTime.UtcNow); } catch { } // marks it as recently used
                    return target;
                }
                try
                {
                    Plugin.L.LogInfo($"[{song.Title}] mixing {files.Count} {stem} files into one track (first play only)...");
                    Mix(files, target);
                    TrimCache(target);
                    return target;
                }
                catch (Exception e)
                {
                    Plugin.L.LogWarning($"[{song.Title}] could not mix {stem} files ({e.Message}); using {Path.GetFileName(files[0])} only");
                    foreach (var f in new[] { target, target + ".tmp" })
                        try { if (File.Exists(f)) File.Delete(f); } catch { }
                    return files[0];
                }
            }
        }

        /// <summary>
        /// Deletes this mod's outdated or unfinished mixes, then the least recently used ones over the size limit.
        /// Mixes are rebuilt when needed, and files that are playing can't be deleted.
        /// </summary>
        public static void TrimCache(string keep = null)
        {
            try
            {
                lock (Lock)
                {
                    long limit = (long)(Math.Max(0, Plugin.MixCacheLimitGB.Value) * (1L << 30)), total = 0, freed = 0;
                    int deleted = 0;
                    foreach (var f in new DirectoryInfo(Plugin.CacheFolder).GetFiles("custom_*").OrderByDescending(f => f.LastWriteTimeUtc))
                    {
                        if (!AnyMix.IsMatch(f.Name)) continue; // not ours
                        bool current = CurrentMix.IsMatch(f.Name);
                        if (current) total += f.Length;
                        if (current && (limit == 0 || total <= limit || f.FullName == keep)) continue;
                        try { long size = f.Length; f.Delete(); freed += size; deleted++; if (current) total -= size; }
                        catch { } // in use; try again next time
                    }
                    if (deleted > 0) Plugin.L.LogInfo($"Removed {deleted} old mixed file(s) from the cache ({freed >> 20} MB)");
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("Could not tidy the mix cache: " + e.Message); }
        }

        private static void Mix(List<string> files, string target)
        {
            IntPtr core = CustomAudio.CoreSystem();
            float[] mix = null;
            int rate = 0;
            long frames = 0;

            foreach (var f in files)
            {
                var (pcm, fileRate) = DecodeStereo(core, f);
                if (rate == 0) rate = fileRate;
                if (fileRate != rate) pcm = Resample(pcm, fileRate, rate);
                if (mix == null || pcm.Length > mix.Length) Array.Resize(ref mix, pcm.Length);
                for (int i = 0; i < pcm.Length; i++) mix[i] += pcm[i];
                frames = Math.Max(frames, pcm.Length / 2);
            }
            if (mix == null) throw new InvalidDataException("nothing decoded");

            PeakLimiter.Apply(mix, rate);

            var tmp = target + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(fs))
            {
                int dataBytes = mix.Length * 2;
                w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
                w.Write(36 + dataBytes);
                w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E', (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
                w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
                w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
                w.Write(dataBytes);
                var buf = new byte[65536];
                int bi = 0;
                for (int i = 0; i < mix.Length; i++)
                {
                    short v = (short)Math.Clamp((int)(mix[i] * 32767f), short.MinValue, short.MaxValue);
                    buf[bi++] = (byte)v; buf[bi++] = (byte)(v >> 8);
                    if (bi == buf.Length) { w.Write(buf, 0, bi); bi = 0; }
                }
                w.Write(buf, 0, bi);
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
        }

        /// <summary>Decodes a file with FMOD into interleaved stereo float samples.</summary>
        /// <remarks>
        /// The game's fmodstudio.dll doesn't export FMOD_Sound_ReadData. FMOD decodes the file into an
        /// in-memory PCM sample instead, and FMOD_Sound_Lock hands us a pointer to its samples.
        /// </remarks>
        private static (float[] pcm, int rate) DecodeStereo(IntPtr core, string path)
        {
            int r = CustomAudio.Native.FMOD_System_CreateSound(core, CustomAudio.Utf8Path(path), MODE_LOOP_OFF | MODE_2D | MODE_CREATESAMPLE | MODE_ACCURATETIME, IntPtr.Zero, out var snd);
            if (r != 0) throw new IOException($"FMOD could not open {Path.GetFileName(path)} (error {r})");
            try
            {
                CustomAudio.Native.FMOD_Sound_GetFormat(snd, out _, out int format, out int channels, out int bits);
                CustomAudio.Native.FMOD_Sound_GetDefaults(snd, out float freq, out _);
                int bytesPerSample = Math.Max(1, bits / 8);
                if (channels < 1) channels = 1;

                r = CustomAudio.Native.FMOD_Sound_GetLength(snd, out uint byteLength, TIMEUNIT_PCMBYTES);
                if (r != 0) throw new IOException($"FMOD could not get the length of {Path.GetFileName(path)} (error {r})");
                r = CustomAudio.Native.FMOD_Sound_Lock(snd, 0, byteLength, out var ptr1, out var ptr2, out uint len1, out uint len2);
                if (r != 0) throw new IOException($"FMOD could not read {Path.GetFileName(path)} (error {r})");
                try
                {
                    long frames = ((long)len1 + len2) / bytesPerSample / channels;
                    var output = new float[Math.Max(2, frames * 2)];
                    long o = 0;
                    foreach (var (ptr, len) in new[] { (ptr1, len1), (ptr2, len2) })
                    {
                        if (ptr == IntPtr.Zero || len == 0) continue;
                        var bp = (byte*)ptr;
                        long samples = len / bytesPerSample;
                        for (long i = 0; i + channels - 1 < samples && o + 2 <= output.Length; i += channels)
                        {
                            float l = Sample(bp, i, format), rr = channels > 1 ? Sample(bp, i + 1, format) : l;
                            output[o++] = l; output[o++] = rr;
                        }
                    }
                    if (o != output.Length) Array.Resize(ref output, (int)o);
                    return (output, (int)Math.Round(freq));
                }
                finally { CustomAudio.Native.FMOD_Sound_Unlock(snd, ptr1, ptr2, len1, len2); }
            }
            finally { CustomAudio.Native.FMOD_Sound_Release(snd); }
        }

        private static float Sample(byte* p, long index, int format)
        {
            switch (format)
            {
                case FMT_PCM8: return (p[index] - 128) / 128f;
                case FMT_PCM16: return ((short*)p)[index] / 32768f;
                case FMT_PCM24:
                    {
                        byte* s = p + index * 3;
                        int v = (s[0] | (s[1] << 8) | (s[2] << 16)) << 8 >> 8;
                        return v / 8388608f;
                    }
                case FMT_PCM32: return ((int*)p)[index] / 2147483648f;
                case FMT_PCMFLOAT: return ((float*)p)[index];
                default: throw new NotSupportedException("unsupported sample format " + format);
            }
        }

        private static float[] Resample(float[] stereo, int from, int to)
        {
            long inFrames = stereo.Length / 2;
            long outFrames = inFrames * to / from;
            var result = new float[outFrames * 2];
            double step = (double)from / to;
            for (long i = 0; i < outFrames; i++)
            {
                double pos = i * step;
                long i0 = (long)pos;
                long i1 = Math.Min(inFrames - 1, i0 + 1);
                float t = (float)(pos - i0);
                result[i * 2] = stereo[i0 * 2] * (1 - t) + stereo[i1 * 2] * t;
                result[i * 2 + 1] = stereo[i0 * 2 + 1] * (1 - t) + stereo[i1 * 2 + 1] * t;
            }
            return result;
        }
    }
}
