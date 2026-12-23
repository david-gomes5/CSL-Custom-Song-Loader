using System;
using System.Collections.Generic;
using System.Linq;

namespace StageTourCustomSongs.Charts
{
    public sealed class PVocalNote
    {
        public long StartUs, EndUs;
        public int Pitch;         // MIDI pitch, or 0 for a spoken note
        public bool SlidesToNext; // the pitch line carries on into the next note
        /// <summary>Empty only on a note reached by a slide. The game hands lyrics out in order, so other notes need some text.</summary>
        public string Lyric = "";
    }

    public sealed class PVocalPhrase
    {
        public long StartUs, EndUs;
        public bool Power;
        public int FirstNote, NoteCount;
    }

    public sealed class PVocals
    {
        public readonly List<PVocalNote> Notes = new();
        public readonly List<PVocalPhrase> Phrases = new();
        public readonly List<(long, long)> PowerWindows = new();
        public int Key; // 0..11 major from C, 12..23 minor from C
        public float Rating, Density, Peak, PitchRating;
        public long EndUs => Notes[^1].EndUs;
    }

    /// <summary>
    /// Turns a PART VOCALS track into the layout the game's vocal engine needs:
    /// every phrase holds at least one note, every note starts inside a phrase, nothing overlaps,
    /// and there is one lyric per note in the same order.
    /// </summary>
    public static class VocalProcessor
    {
        public const int MinPitch = 36, MaxPitch = 84, Spoken = 0;
        /// <summary>Shown for a syllable without text.</summary>
        public const string NoText = " ";

        private const long MinNoteUs = 30_000;
        private const long MinSlideUs = 30_000;        // a slide needs some length, the game divides by it
        private const long MaxSlideUs = 1_000_000;     // over a longer rest, "+" is a new note, not a slide
        private const long SpokenUs = 600_000;         // longest guess for a spoken word without a note
        private const long MinSpokenUs = 60_000;
        private const long PhraseGapUs = 600_000;      // splits phrases in charts without phrase markers
        private const long MinWindowUs = 380_000, MaxWindowUs = 6_000_000;
        private const int PowerEvery = 4;              // phrases, as in official songs
        private const long MinPowerSpacingUs = 10_000_000;

        private sealed class Item
        {
            public long Start, End;
            public int Pitch;
            public string Text = "";
            public bool Continues; // "+": belongs to the syllable before it
            public bool Hyphen;    // "+-": and the word goes on after it
            public bool Guessed;   // a lyric that had no note
            public int Phrase;
        }

        internal static PVocals Process(RawVocals raw, TempoMap tm)
        {
            if (raw == null) return null;
            var markers = Markers(raw.Phrases);
            var items = Items(raw, markers, tm);
            if (items.Count == 0) return null;

            var v = new PVocals();
            AssignPhrases(items, markers, tm);
            BuildNotes(v, items);
            BuildPhrases(v, items, raw, tm);
            if (!v.Phrases.Any(p => p.Power)) AddPower(v);
            BuildPowerWindows(v);
            v.Key = EstimateKey(v.Notes);
            Rate(v);
            Check(v);
            return v;
        }

        // ------------------------------------------------------------------ notes and lyrics

        /// <summary>Sorted markers without overlaps. Some charts mark each phrase twice, once per player (105 and 106).</summary>
        private static List<TickRange> Markers(List<TickRange> phrases)
        {
            var result = new List<TickRange>();
            foreach (var p in phrases.OrderBy(p => p.Start).ThenBy(p => p.End))
            {
                if (result.Count > 0 && p.Start < result[^1].End)
                    result[^1] = new TickRange(result[^1].Start, Math.Max(result[^1].End, p.End));
                else result.Add(p);
            }
            return result;
        }

        private static int MarkerAt(List<TickRange> markers, long tick)
        {
            int lo = 0, hi = markers.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (tick < markers[mid].Start) hi = mid - 1;
                else if (tick >= markers[mid].End) lo = mid + 1;
                else return mid;
            }
            return -1;
        }

        private static List<Item> Items(RawVocals raw, List<TickRange> markers, TempoMap tm)
        {
            // One note at a time: of two that start together, the longer one.
            var notes = raw.Notes.GroupBy(n => n.Tick).Select(g => g.OrderByDescending(n => n.Length).First()).OrderBy(n => n.Tick).ToList();
            var lyrics = raw.Lyrics.GroupBy(l => l.tick).ToDictionary(g => g.Key, g => g.Select(l => l.text).ToList());

            var items = new List<Item>();
            foreach (var n in notes)
            {
                var item = new Item { Start = tm.ToUs(n.Tick), End = tm.ToUs(n.Tick + n.Length), Pitch = n.Pitch };
                if (lyrics.Remove(n.Tick, out var texts)) ReadLyrics(item, texts);
                items.Add(item);
            }

            // Lyrics without a note are spoken words whose length the chart doesn't give (common in Guitar Hero conversions).
            Item word = null;
            int next = 0;
            foreach (var (tick, texts) in lyrics.OrderBy(l => l.Key))
            {
                int marker = MarkerAt(markers, tick);
                if (marker < 0) continue;
                long us = tm.ToUs(tick);
                while (next < notes.Count && notes[next].Tick <= tick) { next++; word = null; }
                if (next > 0 && notes[next - 1].Tick + notes[next - 1].Length > tick) continue;

                var item = new Item { Start = us, Guessed = true };
                ReadLyrics(item, texts);
                item.Pitch = Spoken;
                long limit = tm.ToUs(markers[marker].End);
                if (word != null) word.End = Math.Min(word.End, item.Continues ? long.MaxValue : us);
                if (item.Continues)
                {
                    if (word == null)
                    {
                        // The slide between two sung notes, already covered by the next note's own "+".
                        if (next > 0) items[next - 1].Hyphen |= item.Hyphen;
                        continue;
                    }
                    word.End = Math.Min(us + SpokenUs, limit);
                    word.Hyphen |= item.Hyphen;
                    continue;
                }
                if (item.Text.Length == 0 || IsBreath(item.Text)) continue;
                item.End = Math.Min(us + SpokenUs, limit);
                items.Add(word = item);
            }
            items = items.OrderBy(i => i.Start).ToList();
            for (int i = items.Count - 2; i >= 0; i--)
                if (items[i].Pitch == Spoken && items[i + 1].Start - items[i].Start < MinSpokenUs) items.RemoveAt(i);
            return items;
        }

        /// <summary>"Hhh!": a gasp written out in the lyrics, which nobody should have to sing.</summary>
        internal static bool IsBreath(string text)
        {
            var letters = text.Where(char.IsLetterOrDigit).ToList();
            return letters.Count >= 2 && letters.All(c => c == 'h' || c == 'H');
        }

        private static void ReadLyrics(Item item, List<string> texts)
        {
            foreach (var text in texts)
            {
                var t = text.Trim();
                if (t.StartsWith("+"))
                {
                    item.Continues = true;
                    item.Hyphen |= t.EndsWith("-") || t.EndsWith("=");
                }
                else if (item.Text.Length == 0)
                {
                    item.Text = CleanLyric(t, out bool spoken);
                    if (spoken) item.Pitch = Spoken;
                }
            }
            if (item.Text.Length > 0) item.Continues = false;
        }

        private static string Join(string s) => s.EndsWith("-") || s.EndsWith("=") || s.Trim().Length == 0 ? s : s + "-";

        /// <summary>
        /// Removes the markers other games put on lyrics. The game itself handles "-", "=" and "§" (joined words).
        /// Spoken markers are "#", "^" and "*"; "$" hides a harmony lyric, "%" is a range shift and "/" a line break.
        /// </summary>
        internal static string CleanLyric(string s, out bool spoken)
        {
            spoken = false;
            string join = "";
            int end = s.Length;
            for (; end > 0; end--)
            {
                char c = s[end - 1];
                if (c == '#' || c == '^' || c == '*') spoken = true;
                else if (c == '-' || c == '=') join = c.ToString();
                else if (c != '%' && c != '/' && c != '$' && !char.IsWhiteSpace(c)) break;
            }
            // "_" is a space in other games and an apostrophe here; "<" would start a formatting tag.
            var text = s.Substring(0, end).TrimStart('$').Replace('_', ' ').Replace('‿', '§').Replace("<", "").Replace(">", "").Trim();
            return text.Length == 0 ? "" : text + join;
        }

        // ------------------------------------------------------------------ phrases

        private static void AssignPhrases(List<Item> items, List<TickRange> markers, TempoMap tm)
        {
            if (markers.Count == 0)
            {
                for (int i = 1; i < items.Count; i++)
                    items[i].Phrase = items[i - 1].Phrase + (items[i].Start - items[i - 1].End >= PhraseGapUs ? 1 : 0);
                return;
            }
            var spans = markers.Select(m => (start: tm.ToUs(m.Start), end: tm.ToUs(m.End))).ToList();
            int at = 0;
            foreach (var item in items)
            {
                while (at + 1 < spans.Count && item.Start >= spans[at + 1].start) at++;
                // A note between two phrases goes to the closer one.
                bool toNext = item.Start >= spans[at].end && at + 1 < spans.Count
                              && spans[at + 1].start - item.Start < item.Start - spans[at].end;
                item.Phrase = toNext ? at + 1 : at;
            }
        }

        private static void BuildNotes(PVocals v, List<Item> items)
        {
            Item prev = null;
            PVocalNote head = null; // the note carrying the current syllable
            var kept = new List<Item>();
            foreach (var item in items)
            {
                bool samePhrase = prev != null && prev.Phrase == item.Phrase;
                bool continues = item.Continues && samePhrase && item.Start - prev.End <= MaxSlideUs;
                if (continues && prev.Pitch == Spoken && prev.Guessed) continues = false;
                if (continues && prev.Pitch == Spoken)
                {
                    if (item.Hyphen) head.Lyric = Join(head.Lyric);
                    // A spoken word has no pitch to slide from, it just lasts longer.
                    prev.End = v.Notes[^1].EndUs = Math.Max(prev.End, item.End);
                    continue;
                }

                var note = new PVocalNote { StartUs = item.Start, EndUs = Math.Max(item.End, item.Start + MinNoteUs), Pitch = item.Pitch };
                if (continues) v.Notes[^1].SlidesToNext = true;
                else
                {
                    note.Lyric = item.Text.Length > 0 ? item.Text : NoText;
                    head = note;
                }
                if (item.Hyphen) head.Lyric = Join(head.Lyric);
                v.Notes.Add(note);
                kept.Add(item);
                prev = item;
            }

            for (int i = 0; i + 1 < v.Notes.Count; i++)
            {
                var n = v.Notes[i];
                long space = v.Notes[i + 1].StartUs - n.StartUs;
                long gap = Math.Min(n.SlidesToNext ? MinSlideUs : 1_000, space / 3);
                n.EndUs = Math.Min(n.EndUs, v.Notes[i + 1].StartUs - gap);
            }
            items.Clear();
            items.AddRange(kept);
        }

        private static void BuildPhrases(PVocals v, List<Item> items, RawVocals raw, TempoMap tm)
        {
            var power = raw.StarPower.Select(r => (start: tm.ToUs(r.Start), end: tm.ToUs(r.End))).ToList();
            for (int i = 0; i < items.Count;)
            {
                int first = i;
                while (i < items.Count && items[i].Phrase == items[first].Phrase) i++;
                var last = v.Notes[i - 1];
                if (last.Lyric.Length > 1 && last.Lyric.EndsWith("-")) last.Lyric = last.Lyric.Substring(0, last.Lyric.Length - 1);
                var notes = v.Notes.GetRange(first, i - first);
                v.Phrases.Add(new PVocalPhrase
                {
                    StartUs = notes[0].StartUs,
                    EndUs = last.EndUs,
                    FirstNote = first,
                    NoteCount = notes.Count,
                    Power = power.Any(p => notes.Any(n => n.StartUs >= p.start && n.StartUs < p.end)),
                });
            }
        }

        /// <summary>
        /// Many Guitar Hero charts have no stage power for the singer. Official songs give it for about every fourth
        /// phrase, 12 seconds or more apart, so this does the same. The last phrase is left out: it would come too late to use.
        /// </summary>
        private static void AddPower(PVocals v)
        {
            long last = long.MinValue / 2;
            for (int i = PowerEvery - 1, since = PowerEvery; i + 1 < v.Phrases.Count; i++, since++)
            {
                if (since < PowerEvery || v.Phrases[i].StartUs - last < MinPowerSpacingUs) continue;
                v.Phrases[i].Power = true;
                last = v.Phrases[i].StartUs;
                since = 0;
            }
        }

        /// <summary>
        /// Stage power is activated by singing in a gap between phrases. It takes two power phrases to fill half the
        /// meter, so gaps before that are left out. A window fills the whole gap, or
        /// the last seconds of a very long one. The game trims these windows and drops the ones that are too short.
        /// </summary>
        private static void BuildPowerWindows(PVocals v)
        {
            int powers = 0;
            for (int i = 0; i + 1 < v.Phrases.Count; i++)
            {
                if (v.Phrases[i].Power) powers++;
                long start = v.Phrases[i].EndUs, end = v.Phrases[i + 1].StartUs;
                if (powers >= 2 && end - start >= MinWindowUs) v.PowerWindows.Add((Math.Max(start, end - MaxWindowUs), end));
            }
        }

        // ------------------------------------------------------------------ key

        // Krumhansl-Kessler key profiles.
        private static readonly double[] Major = { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 };
        private static readonly double[] Minor = { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };

        private static int EstimateKey(List<PVocalNote> notes)
        {
            var time = new double[12];
            foreach (var n in notes) if (n.Pitch != Spoken) time[n.Pitch % 12] += n.EndUs - n.StartUs;
            double Fit(double[] profile, int tonic)
            {
                double mt = time.Average(), mp = profile.Average(), tp = 0, pp = 0;
                for (int i = 0; i < 12; i++)
                {
                    double p = profile[i] - mp;
                    tp += (time[(i + tonic) % 12] - mt) * p;
                    pp += p * p;
                }
                return tp / Math.Sqrt(pp);
            }
            return Enumerable.Range(0, 24).OrderByDescending(k => Fit(k < 12 ? Major : Minor, k % 12)).First();
        }

        // ------------------------------------------------------------------ rating

        /// <summary>
        /// The game has no vocal rating code (VocalsIntensityRadar.Process returns zeros), so this estimates one.
        /// The weights are MarcDufresne's fit to the ratings of the official songs.
        /// </summary>
        private static void Rate(PVocals v)
        {
            double span = Math.Max(1, (v.EndUs - v.Notes[0].StartUs) / 1e6);
            double phraseTime = Math.Max(1, v.Phrases.Sum(p => (p.EndUs - p.StartUs) / 1e6));
            int syllables = v.Notes.Count(n => n.Lyric.Length > 0);
            var pitches = v.Notes.Where(n => n.Pitch != Spoken).Select(n => n.Pitch).ToList();
            double movement = 0;
            for (int i = 1; i < pitches.Count; i++) movement += Math.Abs(pitches[i] - pitches[i - 1]);
            movement /= span;
            int range = pitches.Count > 0 ? pitches.Max() - pitches.Min() : 0;

            v.Density = HalfSteps(0.914 * movement - 0.944 * (syllables / phraseTime) + 6.315);
            v.Peak = HalfSteps(0.709 * Busiest(v.Notes, 8) + 0.601 * movement + 1.824);
            v.PitchRating = HalfSteps(0.101 * range + 0.422 * Busiest(v.Notes, 4) + 2.738);
            v.Rating = Math.Max(v.Density, Math.Max(v.Peak, v.PitchRating));
        }

        /// <summary>Notes per second in the busiest stretch of the given length.</summary>
        private static double Busiest(List<PVocalNote> notes, int seconds)
        {
            int best = 0;
            for (int i = 0, j = 0; i < notes.Count; i++)
            {
                while (notes[i].StartUs - notes[j].StartUs > seconds * 1_000_000L) j++;
                best = Math.Max(best, i - j + 1);
            }
            return (double)best / seconds;
        }

        private static float HalfSteps(double x) => (float)(Math.Round(Math.Clamp(x, 1, 15) * 2) / 2);

        // ------------------------------------------------------------------ safety

        /// <summary>
        /// The game indexes phrases and lyrics without checking them, so a chart that breaks its rules would fail
        /// in the middle of loading. Better to leave the vocals out.
        /// </summary>
        internal static void Check(PVocals v)
        {
            static void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
            Need(v.Notes.Count > 0 && v.Phrases.Count > 0, "no notes");
            for (int i = 0; i < v.Notes.Count; i++)
            {
                var n = v.Notes[i];
                Need(n.StartUs >= 0 && n.EndUs > n.StartUs, "a note has no length");
                Need(n.Pitch == Spoken || (n.Pitch >= MinPitch && n.Pitch <= MaxPitch), "a note is out of range");
                bool reached = i > 0 && v.Notes[i - 1].SlidesToNext;
                Need(string.IsNullOrEmpty(n.Lyric) == reached, "a lyric is missing");
                if (i + 1 < v.Notes.Count) Need(v.Notes[i + 1].StartUs > n.EndUs, "notes overlap");
                if (n.SlidesToNext) Need(i + 1 < v.Notes.Count && n.Pitch != Spoken && v.Notes[i + 1].Pitch != Spoken, "a slide has no end");
            }
            int note = 0;
            for (int i = 0; i < v.Phrases.Count; i++)
            {
                var p = v.Phrases[i];
                Need(p.FirstNote == note && p.NoteCount > 0, "a phrase is empty");
                note += p.NoteCount;
                Need(note <= v.Notes.Count, "a phrase has too many notes");
                Need(p.StartUs <= v.Notes[p.FirstNote].StartUs && p.EndUs >= v.Notes[note - 1].EndUs, "a note is outside its phrase");
                Need(!v.Notes[note - 1].SlidesToNext, "a slide crosses phrases");
                if (i > 0) Need(p.StartUs > v.Phrases[i - 1].EndUs, "phrases overlap");
            }
            Need(note == v.Notes.Count, "a note has no phrase");
        }
    }
}
