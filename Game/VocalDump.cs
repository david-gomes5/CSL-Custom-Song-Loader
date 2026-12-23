using System;
using System.IO;
using System.Text;
using BepInEx;
using Il2CppInterop.Runtime;
using RebirthCommon.Lists;
using RebirthCommon.Parsing;
using RebirthCommon.Parsing.Vocals;
using RebirthCommon.Song;

namespace StageTourCustomSongs.Game
{
    /// <summary>
    /// Debug: writes the lead vocals of each song that is played to BepInEx/vocal_dumps, official and custom alike,
    /// so the converted charts can be compared with the game's own. Based on MarcDufresne's dump.
    /// </summary>
    internal static unsafe class VocalDump
    {
        public static void Dump(SongEntry song, Chart chart)
        {
            var track = chart.LeadVocals;
            if (track == null || track.IsEmpty()) return;

            var sb = new StringBuilder();
            sb.AppendLine($"# {song.Id}, {track.TrackCount} part(s), tuning {track.TuningInMidiCents}, last note {Il2CppUtil.Us(chart._noteEndTime)}, end {Il2CppUtil.Us(chart._endTime)}");
            Part(sb, "rating", () =>
            {
                sb.AppendLine(Rating(song) is VocalsIntensityRadar r
                    ? $"rating {r.Rating} density {r.Density} peak {r.Peak} pitch {r.Pitch} breath {r.Breath} talkie {r.Talkie} position {r.PeakPosition}"
                    : "rating none");
            });
            for (int p = 0; p < track.TrackCount; p++)
            {
                var part = track[p];
                Part(sb, "points", () => Times(sb, $"points{p}", part.NoteSpline, 1, e => $"{(e[8] & 0x7F)}{((e[8] & 0x80) != 0 ? " on" : "")}"));
                Part(sb, "lyrics", () =>
                {
                    var lyrics = part.Lyrics;
                    sb.AppendLine($"lyrics{p} {lyrics.Count}");
                    byte* data = (byte*)lyrics._buffer.Pointer + IntPtr.Size * 4;
                    for (int i = 0; i < lyrics.Count; i++)
                        sb.AppendLine($"  {*(long*)(data + i * 16)} '{IL2CPP.Il2CppStringToManaged(*(IntPtr*)(data + i * 16 + 8))}'");
                });
            }
            Part(sb, "phrases", () => Times(sb, "phrases", track.VocalPhrases_1, 2, e => $"type {e[16]}"));
            Part(sb, "phrases2", () => Times(sb, "phrases2", track.VocalPhrases_2, 2, e => $"type {e[16]}"));
            Part(sb, "keys", () => Times(sb, "keys", track.KeySignatureChanges, 2, e => $"key {e[16]}"));
            Part(sb, "power phrases", () => Times(sb, "powerPhrases", track.PowerPhrases, 2));
            Part(sb, "power windows", () => Times(sb, "powerWindows", track.PowerWindows, 2));
            Part(sb, "range shifts", () => Times(sb, "rangeShifts", track.RangeShifts, 2));
            Part(sb, "lyric shifts", () => Times(sb, "lyricShifts", track.LyricShifts, 1));
            Part(sb, "percussion", () => Times(sb, "percussion", track.PlayablePercussion, 1));
            Part(sb, "sound-only percussion", () => Times(sb, "soundPercussion", track.SoundOnlyPercussion, 1));

            var folder = Path.Combine(Paths.BepInExRootPath, "vocal_dumps");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, string.Concat(song.Id.Split(Path.GetInvalidFileNameChars())) + ".txt");
            File.WriteAllText(file, sb.ToString());
            Plugin.L.LogInfo("Vocal dump written: " + file);
        }

        /// <summary>
        /// The vocal rating, read straight from memory. The generated Nullable property can't be used: IL2CPP boxes a
        /// Nullable as the value inside it, and the wrapper then reads the wrong bytes.
        /// </summary>
        private static VocalsIntensityRadar? Rating(SongEntry song)
        {
            var info = song.Difficulties;
            IntPtr nullable = Il2CppUtil.ClassOf<Il2CppSystem.Nullable<VocalsIntensityRadar>>();
            byte* data = (byte*)IL2CPP.il2cpp_object_unbox(info.Pointer) + Il2CppUtil.FieldOffset(Il2CppUtil.ClassOf<DifficultyInfo>(), "Vocals");
            if (!*(bool*)(data + Il2CppUtil.FieldOffset(nullable, "hasValue"))) return null;
            return *(VocalsIntensityRadar*)(data + Il2CppUtil.FieldOffset(nullable, "value"));
        }

        /// <summary>Writes the vocal ratings of all the given songs to BepInEx/vocal_dumps/ratings.tsv.</summary>
        public static void DumpRatings(Il2CppSystem.Collections.Generic.List<SongEntry> songs)
        {
            var sb = new StringBuilder("id\trating\tdensity\tpeak\tpitch\tbreath\ttalkie\n");
            int rated = 0;
            for (int i = 0; i < songs.Count; i++)
            {
                if (Rating(songs[i]) is VocalsIntensityRadar r)
                {
                    rated++;
                    sb.Append(FormattableString.Invariant($"{songs[i].Id}\t{r.Rating}\t{r.Density}\t{r.Peak}\t{r.Pitch}\t{r.Breath}\t{r.Talkie}\n"));
                }
                else sb.Append($"{songs[i].Id}\tnone\n");
            }
            var folder = Path.Combine(Paths.BepInExRootPath, "vocal_dumps");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "ratings.tsv"), sb.ToString());
            Plugin.L.LogInfo($"Vocal ratings written: {rated} of {songs.Count} songs have one");
        }

        private delegate string Describe(byte* element);

        private static void Part(StringBuilder sb, string name, Action write)
        {
            try { write(); }
            catch (Exception e) { sb.AppendLine($"{name} failed: {e.Message}"); }
        }

        private static void Times<T>(StringBuilder sb, string name, NativeList<T> list, int times, Describe rest = null) where T : new()
        {
            sb.AppendLine($"{name} {list.Count}");
            for (int i = 0; i < list.Count; i++)
            {
                byte* e = Il2CppUtil.ListElement(list, i, out _);
                sb.AppendLine($"  {*(long*)e}{(times > 1 ? " " + *(long*)(e + 8) : "")} {rest?.Invoke(e)}");
            }
        }
    }
}
