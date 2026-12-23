using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RebirthCommon.Info;
using RebirthCommon.Lists;
using RebirthCommon.Parsing;
using RebirthCommon.Parsing.Drums;
using RebirthCommon.Parsing.GamePad;
using RebirthCommon.Parsing.Guitar;
using RebirthCommon.Parsing.Tracks.Vocals;
using RebirthCommon.Parsing.Vocals;
using StageTourCustomSongs.Charts;
using ValueTupleMM = Il2CppSystem.ValueTuple<RebirthCommon.Parsing.Microseconds, RebirthCommon.Parsing.Microseconds>;

namespace StageTourCustomSongs.Game
{
    /// <summary>Turns a ProcessedChart into the game's RebirthCommon.Parsing.Chart object.</summary>
    internal static unsafe class GameChartBuilder
    {
        /// <param name="bassStem">The stem to mute when a bass player misses.</param>
        /// <param name="venue">False leaves out cameras and lighting, which difficulty ratings don't need.</param>
        public static Chart Build(ProcessedChart p, SongStem bassStem = SongStem.Bass, bool venue = true)
        {
            var chart = new Chart(p.Resolution);

            WriteSync(chart, p);
            WriteBeats(chart, p);
            WriteSections(chart, p);

            if (chart.Venue == null) chart._Venue_k__BackingField = new VenueTrack();
            if (venue && Plugin.GenerateCameraCuts.Value) WriteCameraCuts(chart.Venue, p);
            if (venue && Plugin.GenerateLighting.Value) WriteLighting(chart.Venue, p);
            if (chart.LeadVocals == null) chart._LeadVocals_k__BackingField = VocalsTrack.CreateLead();

            var guitar = chart.FiveFretGuitar ?? (chart._FiveFretGuitar_k__BackingField = new FiveFretTrack());
            var rhythm = chart.FiveFretRhythm ?? (chart._FiveFretRhythm_k__BackingField = new FiveFretTrack());
            var drums = chart.FourLaneDrums ?? (chart._FourLaneDrums_k__BackingField = new FourLaneDrumTrack());
            var pad4 = chart.FourLanePad ?? (chart._FourLanePad_k__BackingField = GamePadTrack.CreateFourLane());
            var pad5 = chart.FiveLanePad ?? (chart._FiveLanePad_k__BackingField = GamePadTrack.CreateFiveLane());

            if (p.Guitar != null) WriteFiveFret(guitar, p.Guitar, SongStem.Guitar);
            if (p.Rhythm != null) WriteFiveFret(rhythm, p.Rhythm, p.RhythmIsBass ? bassStem : SongStem.Rhythm);
            if (p.Drums != null) WriteDrums(drums, p.Drums);
            if (p.FourPad != null) WritePads(pad4, p.FourPad);
            if (p.FivePad != null) WritePads(pad5, p.FivePad);

            if (p.Vocals != null) WriteVocals(chart, p.Vocals);

            chart._endTime = Il2CppUtil.Us(p.EndUs);
            chart._noteEndTime = Il2CppUtil.Us(p.LastNoteUs);
            return chart;
        }

        // ------------------------------------------------------------------ sync / beats / sections

        private static void WriteSync(Chart chart, ProcessedChart p)
        {
            var sync = chart.SyncTrack ?? (chart._SyncTrack_k__BackingField = new SyncTrack(p.Resolution));

            var tempos = p.Tempos.Select(t => (t.tick, new Tempo
            {
                MicrosecondsPerQuarter = Il2CppUtil.Us(t.usPerQuarter),
                PositionInMicroseconds = Il2CppUtil.Us(t.us),
            })).ToList();
            sync.TempoMarkers.Clear();
            Il2CppUtil.AppendPairs(sync.TempoMarkers, tempos);

            var sigs = new List<(long, TimeSig)>();
            long measureTicks = 0;
            TimeSig prev = default;
            long prevTick = 0;
            for (int i = 0; i < p.TimeSigs.Count; i++)
            {
                var (tick, num, denExp) = p.TimeSigs[i];
                if (i > 0) measureTicks += prev.QuarterTickOffsetToMeasureTicks(tick - prevTick, p.Resolution);
                var ts = new TimeSig
                {
                    Numerator = (byte)num,
                    DenominatorExponent = (byte)denExp,
                    MidiClocksPerClick = 24,
                    Num32ndsPerMidiQuarter = 8,
                    PositionInMeasureTicks = measureTicks,
                };
                sigs.Add((tick, ts));
                prev = ts; prevTick = tick;
            }
            sync.TimeSigs.Clear();
            Il2CppUtil.AppendPairs(sync.TimeSigs, sigs);
        }

        private static void WriteBeats(Chart chart, ProcessedChart p)
        {
            var beats = chart.BeatMap ?? (chart._BeatMap_k__BackingField = new BeatMap());
            foreach (var (us, type) in p.Beats)
            {
                var pos = Il2CppUtil.Us(us);
                var bt = type switch { RawBeat.Measure => BeatlineType.Measure, RawBeat.Strong => BeatlineType.Strong, _ => BeatlineType.Weak };
                beats.Add(ref pos, ref bt);
            }
            beats.RefreshCaches();
        }

        private static void WriteSections(Chart chart, ProcessedChart p)
        {
            if (p.Sections.Count == 0) return;
            try
            {
                var list = chart.Sections ?? (chart._Sections_k__BackingField = new ManagedList<Il2CppSystem.ValueTuple<Microseconds, NonNullString>>());
                AppendTexts(list, p.Sections);
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Could not add practice sections: " + e.Message);
            }
        }

        private static void AppendTexts(ManagedList<Il2CppSystem.ValueTuple<Microseconds, NonNullString>> list, IReadOnlyList<(long us, string text)> items)
        {
            IntPtr tupleClass = Il2CppUtil.ClassOf<Il2CppSystem.ValueTuple<Microseconds, NonNullString>>();
            IntPtr nnsClass = Il2CppUtil.ClassOf<NonNullString>();
            int o1 = Il2CppUtil.FieldOffset(tupleClass, "Item1");
            int o2 = Il2CppUtil.FieldOffset(tupleClass, "Item2");
            int strOff = Il2CppUtil.FieldOffset(nnsClass, "_value");

            var boxes = new List<Il2CppObjectBase>();
            foreach (var (us, text) in items)
            {
                IntPtr box = IL2CPP.il2cpp_object_new(tupleClass);
                byte* data = (byte*)IL2CPP.il2cpp_object_unbox(box);
                *(long*)(data + o1) = us;
                IntPtr str = IL2CPP.ManagedStringToIl2Cpp(text);
                IL2CPP.il2cpp_gc_wbarrier_set_field(box, (IntPtr)(data + o2 + strOff), str);
                boxes.Add(new Il2CppSystem.ValueTuple<Microseconds, NonNullString>(box));
            }
            IntPtr arr = Il2CppUtil.ValueArray(tupleClass, boxes);
            var wrapped = new Il2CppReferenceArray<Il2CppSystem.ValueTuple<Microseconds, NonNullString>>(arr);
            list.AddRange(wrapped, 0, boxes.Count);
        }

        // ------------------------------------------------------------------ vocals

        /// <summary>
        /// Writes the lead part. The game counts the part as playable once any of these lists has something in it,
        /// so if one fails the whole track is replaced with an empty one.
        /// </summary>
        private static void WriteVocals(Chart chart, PVocals v)
        {
            try
            {
                var track = chart.LeadVocals;
                var part = track[0];

                // Two points per note. Bit 7 means the line carries on to the next point: always from a note's start to
                // its end, and from its end only when it slides into the next note. The other bits are the pitch.
                IntPtr point = Il2CppUtil.ClassOf<VocalSplinePoint>();
                int time = Il2CppUtil.FieldOffset(point, "Time"), raw = Il2CppUtil.FieldOffset(point, "RawValue");
                AppendStructs(part.NoteSpline, v.Notes.Count * 2, (e, i) =>
                {
                    var n = v.Notes[i / 2];
                    bool on = i % 2 == 0 || n.SlidesToNext;
                    *(long*)(e + time) = i % 2 == 0 ? n.StartUs : n.EndUs;
                    e[raw] = (byte)(n.Pitch | (on ? 0x80 : 0));
                });
                AppendTexts(part.Lyrics, v.Notes.Select(n => (n.StartUs, n.Lyric)).ToList());

                IntPtr phrase = Il2CppUtil.ClassOf<VocalPhrase>();
                int start = Il2CppUtil.FieldOffset(phrase, "StartTime"), end = Il2CppUtil.FieldOffset(phrase, "EndTime"), type = Il2CppUtil.FieldOffset(phrase, "PhraseType");
                AppendStructs(track.VocalPhrases_1, v.Phrases.Count, (e, i) =>
                {
                    *(long*)(e + start) = v.Phrases[i].StartUs;
                    *(long*)(e + end) = v.Phrases[i].EndUs;
                    e[type] = (byte)(v.Phrases[i].Power ? VocalPhraseType.PoweredVocal : VocalPhraseType.Vocal);
                });
                Il2CppUtil.AppendPairs(track.PowerPhrases, Ranges(v.Phrases.Where(x => x.Power).Select(x => (x.StartUs, x.EndUs)).ToList()));
                Il2CppUtil.AppendPairs(track.PowerWindows, Ranges(v.PowerWindows));

                // One key from the start. The game works out where it ends.
                int key = Il2CppUtil.FieldOffset(Il2CppUtil.ClassOf<KeySignatureChange>(), "KeySignature");
                AppendStructs(track.KeySignatureChanges, 1, (e, i) => e[key] = (byte)v.Key);

                int phrases = track.VocalPhrases_1.Count, points = part.NoteSpline.Count, lyrics = part.Lyrics.Count;
                if (phrases != v.Phrases.Count || points != v.Notes.Count * 2 || lyrics != v.Notes.Count)
                    throw new InvalidOperationException($"wrote {phrases} phrases, {points} points and {lyrics} lyrics for {v.Phrases.Count} phrases and {v.Notes.Count} notes");
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Could not add vocals: " + e.Message);
                chart._LeadVocals_k__BackingField = VocalsTrack.CreateLead();
            }
        }

        private delegate void WriteElement(byte* element, int index);

        private static void AppendStructs<T>(NativeList<T> list, int count, WriteElement write) where T : new()
        {
            int size = Il2CppUtil.ValueSize(Il2CppUtil.ClassOf<T>());
            byte* buffer = (byte*)NativeMemory.AllocZeroed((nuint)count, (nuint)size);
            try
            {
                for (int i = 0; i < count; i++) write(buffer + i * size, i);
                Il2CppUtil.AppendRaw(list, buffer, size, count);
            }
            finally { NativeMemory.Free(buffer); }
        }

        // ------------------------------------------------------------------ venue

        /// <summary>
        /// VenueCameraManager.ChartUpdate treats a cut without any camera names as "pick a random camera", using the
        /// current performer priority and avoidance and the time to the next cut. So each cut has a null string array.
        /// </summary>
        private static void WriteCameraCuts(VenueTrack venue, ProcessedChart p)
        {
            try
            {
                var cuts = VenueGenerator.Cuts(p);

                // The game reads these on every cut, so fill them before the cuts themselves.
                var focus = new List<(Microseconds, PerformerKindFlag)>();
                var avoid = new List<(Microseconds, PerformerKindFlag)>();
                for (int i = 0; i < cuts.Count; i++)
                {
                    if (i == 0 || cuts[i].focus != cuts[i - 1].focus)
                        focus.Add((Il2CppUtil.Us(cuts[i].us), (PerformerKindFlag)cuts[i].focus));
                    if (i == 0 || cuts[i].avoid != cuts[i - 1].avoid)
                        avoid.Add((Il2CppUtil.Us(cuts[i].us), (PerformerKindFlag)cuts[i].avoid));
                }
                Il2CppUtil.AppendPairs(venue.PerformerPriorities, focus);
                Il2CppUtil.AppendPairs(venue.PerformerAvoidances, avoid);

                WriteEvents(venue.CameraCuts, cuts.Select(c => c.us).ToList(), null);

                Plugin.Verbose($"{venue.CameraCuts.Count} camera cuts, {venue.PerformerPriorities.Count} focus changes, {venue.PerformerAvoidances.Count} avoidance changes");
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Could not add camera cuts: " + e.Message);
            }
        }

        private static void WriteLighting(VenueTrack venue, ProcessedChart p)
        {
            try
            {
                var (lighting, moods) = VenueGenerator.Lighting(p);
                WriteEvents(venue.Lighting, lighting.Select(l => l.us).ToList(), lighting.Select(l => l.palette).ToList());
                Il2CppUtil.AppendPairs(venue.Moods, moods.Select(m => (Il2CppUtil.Us(m.us), (Mood)m.mood)).ToList());

                Plugin.Verbose($"{venue.Lighting.Count} lighting changes, {venue.Moods.Count} mood changes");
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Could not add lighting: " + e.Message);
            }
        }

        /// <summary>
        /// Fills an empty ManagedList of (Microseconds, string[]). With no names every array is left null (camera cuts).
        /// Otherwise each event gets an array holding its one name (lighting, where the game fails on a null or empty one).
        /// </summary>
        private static void WriteEvents(Il2CppObjectBase target, List<long> times, List<string> names)
        {
            if (names != null && (names.Count != times.Count || names.Any(string.IsNullOrEmpty)))
                throw new ArgumentException("every lighting event needs a name");

            IntPtr list = IL2CPP.Il2CppObjectBaseToPtrNotNull(target);
            IntPtr listClass = IL2CPP.il2cpp_object_get_class(list);

            // Take the element type from the list itself; the interop has no reliable class for (Microseconds, string[]).
            IntPtr bufferField = IL2CPP.GetIl2CppField(listClass, "_buffer");
            IntPtr arrayClass = IL2CPP.il2cpp_class_from_type(IL2CPP.il2cpp_field_get_type(bufferField));
            IntPtr elemClass = IL2CPP.il2cpp_class_get_element_class(arrayClass);
            int size = Il2CppUtil.ValueSize(elemClass);
            int timeOffset = Il2CppUtil.FieldOffset(elemClass, "Item1");
            int namesOffset = Il2CppUtil.FieldOffset(elemClass, "Item2");
            if (!IL2CPP.il2cpp_class_is_valuetype(elemClass) || size != 16 || timeOffset != 0 || namesOffset != 8)
                throw new NotSupportedException("the game's venue event layout has changed");

            IntPtr array = IL2CPP.il2cpp_array_new(elemClass, (ulong)times.Count); // zeroed, so every name array is null
            // Attach the array before allocating anything else, so the game's GC can see it. Count is still zero.
            IL2CPP.il2cpp_gc_wbarrier_set_field(list, list + (int)IL2CPP.il2cpp_field_get_offset(bufferField), array);

            byte* data = (byte*)array + IntPtr.Size * 4;
            for (int i = 0; i < times.Count; i++)
            {
                byte* element = data + i * size;
                *(long*)(element + timeOffset) = times[i];
                if (names == null) continue;
                var strings = new Il2CppStringArray(new[] { names[i] });
                IL2CPP.il2cpp_gc_wbarrier_set_field(array, (IntPtr)(element + namesOffset), IL2CPP.Il2CppObjectBaseToPtrNotNull(strings));
                GC.KeepAlive(strings);
            }

            *(int*)(list + (int)IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(listClass, "<Count>k__BackingField"))) = times.Count;
            GC.KeepAlive(target);
        }

        // ------------------------------------------------------------------ guitar / bass

        private static void WriteFiveFret(FiveFretTrack track, PFiveFret part, SongStem stem)
        {
            for (int d = 0; d < 4; d++)
            {
                var diff = Difficulty(track, d);
                var notes = part.Diffs[d];
                int sustainTotal = notes.Sum(n => n.Sustains.Count);

                var noteColl = TimedCollection<GuitarNote>.Create(notes.Count);
                var susColl = TimedCollection<GuitarSustain>.Create(sustainTotal);
                long* nTicks = noteColl._Ticks_k__BackingField;
                Microseconds* nUs = noteColl._Microseconds_k__BackingField;
                GuitarNote* nEl = noteColl._Elements_k__BackingField;
                long* sTicks = susColl._Ticks_k__BackingField;
                Microseconds* sUs = susColl._Microseconds_k__BackingField;
                GuitarSustain* sEl = susColl._Elements_k__BackingField;

                int si = 0;
                for (int i = 0; i < notes.Count; i++)
                {
                    var n = notes[i];
                    nTicks[i] = n.Tick;
                    nUs[i] = Il2CppUtil.Us(n.Us);
                    nEl[i] = new GuitarNote
                    {
                        LaneMask = (GuitarLaneMask)n.Mask,
                        LaneCount = n.Count,
                        Style = (GuitarNoteStyle)n.Style,
                        SustainCount = (byte)n.Sustains.Count,
                        SustainIndex = n.Sustains.Count > 0 ? si : 0,
                    };
                    foreach (var s in n.Sustains)
                    {
                        sTicks[si] = s.EndTick;
                        sUs[si] = Il2CppUtil.Us(s.EndUs);
                        sEl[si] = new GuitarSustain { LaneMask = (GuitarLaneMask)s.Mask, LaneCount = s.Count };
                        si++;
                    }
                }
                diff._Notes_k__BackingField = noteColl;
                diff._Sustains_k__BackingField = susColl;
            }
            Il2CppUtil.AppendPairs(track.Powers, Ranges(part.Powers));
            Il2CppUtil.AppendPairs(track.Solos, Ranges(part.Solos));
            try
            {
                Il2CppUtil.AppendPairs(track.ActiveInstrumentEvents, new List<(Microseconds, SongStem)> { (Il2CppUtil.Us(0), stem) });
            }
            catch (Exception e) { Plugin.Verbose("ActiveInstrumentEvents: " + e.Message); }
        }

        private static SustainedDifficulty<GuitarNote, GuitarSustain> Difficulty(FiveFretTrack t, int d) =>
            d switch { 0 => t.Easy, 1 => t.Medium, 2 => t.Hard, _ => t.Expert };

        // ------------------------------------------------------------------ pads

        private static void WritePads(GamePadTrack track, PFiveFret part)
        {
            for (int d = 0; d < 4; d++)
            {
                var diff = d switch { 0 => track.Easy, 1 => track.Medium, 2 => track.Hard, _ => track.Expert };
                var notes = part.Diffs[d];
                int sustainTotal = notes.Sum(n => n.Sustains.Count);
                var noteColl = TimedCollection<PadNote>.Create(notes.Count);
                var susColl = TimedCollection<PadSustain>.Create(sustainTotal);
                long* nTicks = noteColl._Ticks_k__BackingField;
                Microseconds* nUs = noteColl._Microseconds_k__BackingField;
                PadNote* nEl = noteColl._Elements_k__BackingField;
                long* sTicks = susColl._Ticks_k__BackingField;
                Microseconds* sUs = susColl._Microseconds_k__BackingField;
                PadSustain* sEl = susColl._Elements_k__BackingField;
                int si = 0;
                for (int i = 0; i < notes.Count; i++)
                {
                    var n = notes[i];
                    nTicks[i] = n.Tick;
                    nUs[i] = Il2CppUtil.Us(n.Us);
                    nEl[i] = new PadNote
                    {
                        LaneMask = (PadLaneMask)n.Mask,
                        LaneCount = n.Count,
                        SustainCount = (byte)n.Sustains.Count,
                        SustainIndex = n.Sustains.Count > 0 ? si : 0,
                    };
                    foreach (var s in n.Sustains)
                    {
                        sTicks[si] = s.EndTick;
                        sUs[si] = Il2CppUtil.Us(s.EndUs);
                        sEl[si] = new PadSustain { LaneMask = (PadLaneMask)s.Mask };
                        si++;
                    }
                }
                diff._Notes_k__BackingField = noteColl;
                diff._Sustains_k__BackingField = susColl;
            }
            Il2CppUtil.AppendPairs(track.Powers, Ranges(part.Powers));
            Il2CppUtil.AppendPairs(track.Solos, Ranges(part.Solos));
        }

        // ------------------------------------------------------------------ drums

        private static void WriteDrums(FourLaneDrumTrack track, PDrums part)
        {
            track._Legacy_k__BackingField = part.Legacy;
            for (int d = 0; d < 4; d++)
            {
                var list = d switch { 0 => track.Easy, 1 => track.Medium, 2 => track.Hard, _ => track.Expert };
                var items = part.Diffs[d].Select(n => (
                    new ChartTime { Ticks = n.Tick, Microseconds = Il2CppUtil.Us(n.Us) },
                    new DrumNote { Lanes = (DrumLaneMask)n.Lanes, Dynamics = (DrumDynamicsMask)n.Dynamics, Flags = (DrumFlags)n.Flags })).ToList();
                Il2CppUtil.AppendPairs(list, items);
            }
            Il2CppUtil.AppendPairs(track.Powers, Ranges(part.Powers));
            Il2CppUtil.AppendPairs(track.Solos, Ranges(part.Solos));
            Il2CppUtil.AppendPairs(track.Activations, Ranges(part.Activations));
            Il2CppUtil.AppendPairs(track.SingleLanes, Ranges(part.SingleLanes));
            Il2CppUtil.AppendPairs(track.DoubleLanes, Ranges(part.DoubleLanes));
        }

        private static List<(Microseconds, Microseconds)> Ranges(List<(long, long)> r) =>
            r.Select(x => (Il2CppUtil.Us(x.Item1), Il2CppUtil.Us(x.Item2))).ToList();
    }
}
