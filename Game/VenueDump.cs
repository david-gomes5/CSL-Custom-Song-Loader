using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using RebirthCommon.Lists;
using RebirthCommon.Parsing;
using RebirthCommon.Song;

namespace StageTourCustomSongs.Game
{
    /// <summary>Debug: logs how an official chart stores its venue events (a short sample plus value counts).</summary>
    internal static unsafe class VenueDump
    {
        private const int SampleSize = 30;

        public static void Dump(SongEntry song, Chart c)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== Venue dump: {song?.Id} end={Il2CppUtil.Us(c._endTime)} noteEnd={Il2CppUtil.Us(c._noteEndTime)} ===");
            var v = c.Venue;
            if (v == null) sb.AppendLine("venue: null");
            else
            {
                Section(sb, "CameraCuts", () => Strings(v.CameraCuts));
                Section(sb, "Lighting", () => Strings(v.Lighting));
                Section(sb, "VenueTriggers", () => Strings(v.VenueTriggers));
                Section(sb, "PerformerPriorities", () => Bytes(v.PerformerPriorities));
                Section(sb, "PerformerAvoidances", () => Bytes(v.PerformerAvoidances));
                Section(sb, "Spotlights", () => Bytes(v.Spotlights));
                Section(sb, "SingAlongs", () => Bytes(v.SingAlongs));
                Section(sb, "Moods", () => Bytes(v.Moods));
            }
            Plugin.L.LogInfo(sb.ToString());
        }

        private static void Section(StringBuilder sb, string name, Func<List<(long us, string value)>> read)
        {
            try
            {
                var items = read();
                if (items == null) { sb.AppendLine($"{name}: null"); return; }
                sb.AppendLine($"{name}: count={items.Count}");
                if (items.Count == 0) return;
                sb.AppendLine("  sample: " + string.Join(" | ", items.Take(SampleSize).Select(i => $"{i.us}:{i.value}")));
                sb.AppendLine("  last: " + $"{items[^1].us}:{items[^1].value}");
                sb.AppendLine("  values: " + string.Join(", ", items.GroupBy(i => i.value).OrderByDescending(g => g.Count()).Take(40).Select(g => $"{g.Key} x{g.Count()}")));
                var gaps = items.Zip(items.Skip(1), (a, b) => (b.us - a.us) / 1000).OrderBy(g => g).ToList();
                if (gaps.Count > 0) sb.AppendLine($"  gap ms: min={gaps[0]} median={gaps[gaps.Count / 2]} max={gaps[^1]}");
            }
            catch (Exception e) { sb.AppendLine($"{name}: could not read ({e.Message})"); }
        }

        /// <summary>Reads (time, flags) pairs. Performer enums are one byte followed by padding; every value used fits in it.</summary>
        private static List<(long, string)> Bytes<TW>(NativeList<TW> list) where TW : new()
        {
            if (list == null) return null;
            int off = Il2CppUtil.FieldOffset(Il2CppUtil.ClassOf<TW>(), "Item2");
            var result = new List<(long, string)>();
            for (int i = 0; i < list.Count; i++)
            {
                byte* e = Il2CppUtil.ListElement(list, i, out _);
                result.Add((*(long*)e, e[off].ToString()));
            }
            return result;
        }

        /// <summary>Reads (time, string[]) pairs straight from the list's backing array.</summary>
        private static List<(long, string)> Strings<TW>(ManagedList<TW> list) where TW : Il2CppObjectBase
        {
            if (list == null) return null;
            int objectHeader = IntPtr.Size * 2, arrayHeader = IntPtr.Size * 4;
            IntPtr obj = IL2CPP.Il2CppObjectBaseToPtrNotNull(list);
            IntPtr buffer = *(IntPtr*)(obj + objectHeader + Il2CppUtil.FieldOffset(IL2CPP.il2cpp_object_get_class(obj), "_buffer"));
            var result = new List<(long, string)>();
            if (buffer == IntPtr.Zero) return result;

            IntPtr klass = Il2CppUtil.ClassOf<TW>();
            int size = Il2CppUtil.ValueSize(klass), o1 = Il2CppUtil.FieldOffset(klass, "Item1"), o2 = Il2CppUtil.FieldOffset(klass, "Item2");
            int count = Math.Min(list.Count, (int)IL2CPP.il2cpp_array_length(buffer));
            for (int i = 0; i < count; i++)
            {
                byte* e = (byte*)buffer + arrayHeader + i * size;
                IntPtr strings = *(IntPtr*)(e + o2);
                string text = "null";
                if (strings != IntPtr.Zero)
                {
                    int n = (int)IL2CPP.il2cpp_array_length(strings);
                    var parts = new string[n];
                    for (int s = 0; s < n; s++) parts[s] = IL2CPP.Il2CppStringToManaged(*(IntPtr*)((byte*)strings + arrayHeader + s * IntPtr.Size)) ?? "null";
                    text = "[" + string.Join(";", parts) + "]";
                }
                result.Add((*(long*)(e + o1), text));
            }
            return result;
        }
    }
}
