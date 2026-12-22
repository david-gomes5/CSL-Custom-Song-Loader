using System;
using System.Collections.Generic;
using System.Linq;

namespace StageTourCustomSongs.Charts
{
    /// <summary>
    /// Makes venue events for charts that have none, paced like the official songs: camera cuts with performer
    /// priorities and avoidances, and lighting palettes and moods that follow the song's sections.
    /// The game still chooses the actual shot.
    /// </summary>
    public static class VenueGenerator
    {
        // RebirthCommon.Info.PerformerKindFlag values.
        public const byte Nobody = 0, Guitarist = 1, Bassist = 2, Drummer = 4, Vocalist = 8, Everyone = 15;

        // RebirthCommon Mood values.
        public const int Light = 0, Excited = 1, Neutral = 2, Powerful = 3, Serious = 4, Heavy = 5;

        private const long MinShotUs = 800_000;
        private const long MaxShotUs = 6_000_000;
        private const long ShortTargetUs = 1_600_000;       // most shots last between these two
        private const long LongTargetUs = 2_900_000;
        private const long HoldUntilAnchorUs = 3_500_000;   // this close to a section or solo, wait for it
        private const long MeasureSlackUs = 500_000;        // a measure line this close to the target beats a nearer beat

        private const long MinLightGapUs = 8_000_000;
        private const long LongSectionUs = 30_000_000;
        private const long NoSectionGapUs = 16_000_000;

        // First match wins.
        private static readonly (string[] keys, string[] palettes, int mood)[] Styles =
        {
            (new[] { "solo", "lead" }, new[] { "pop_chorus", "dissonant_1" }, Powerful),
            (new[] { "pre chorus", "pre-chorus", "prechorus", "build" }, new[] { "warm_1", "harmonious_2" }, Serious),
            (new[] { "chorus", "hook", "refrain" }, new[] { "neutral_chorus", "pop_chorus" }, Excited),
            (new[] { "verse" }, new[] { "pop_verse", "neutral_verse", "cool_2", "warm_1" }, Light),
            (new[] { "bridge", "break", "interlude" }, new[] { "dissonant_1", "cool_1" }, Serious),
            (new[] { "intro", "outro", "ending" }, new[] { "harmonious_1", "harmonious_2" }, Neutral),
            (new[] { "riff", "jam", "main" }, new[] { "neutral", "harmonious_2" }, Powerful),
        };
        private static readonly string[] OtherPalettes = { "neutral", "cool_1", "cool_2", "warm_1" };

        // ------------------------------------------------------------------ camera

        public static List<(long us, byte focus, byte avoid)> Cuts(ProcessedChart p)
        {
            var rng = new Random(Seed(p));
            var times = CutTimes(p, rng);
            var cuts = new List<(long us, byte focus, byte avoid)>(times.Count);

            var bag = new List<byte>();         // performers not yet favoured this round
            byte favoured = Nobody;
            int run = 0, soloShots = 0;
            bool rest = false;                  // leave a shot open after each favoured run
            foreach (long us in times)
            {
                byte solo = Soloists(p, us), focus = Nobody, avoid = Nobody;
                if (solo != Nobody)
                {
                    if (++soloShots % 3 != 0) focus = solo;
                    run = 0;
                }
                else
                {
                    soloShots = 0;
                    if (run > 0) { run--; focus = favoured; rest = run == 0; }
                    else if (rest) rest = false;
                    else if (rng.Next(3) == 0)
                    {
                        if (bag.Count == 0) bag.AddRange(new[] { Guitarist, Bassist, Drummer, Vocalist });
                        int i = rng.Next(bag.Count);
                        if (bag[i] == favoured) i = (i + 1) % bag.Count;
                        favoured = focus = bag[i];
                        bag.RemoveAt(i);
                        run = rng.Next(2);
                        rest = run == 0;
                    }
                }

                if (focus == Nobody && rng.Next(4) == 0)
                {
                    avoid = Avoided(rng);
                    if (rng.Next(4) == 0) avoid |= Avoided(rng);
                    avoid &= (byte)~solo;
                }
                cuts.Add((us, focus, avoid));
            }
            // Ends on the band as a whole, the crowd or the scenery.
            cuts[^1] = (cuts[^1].us, Nobody, Everyone);
            return cuts;
        }

        private static List<long> CutTimes(ProcessedChart p, Random rng)
        {
            var times = new List<long> { 0 };
            long end = Math.Min(p.EndUs, p.NoteEndUs), last = 0;

            // Section and solo starts always get a cut, so the shots before them are fitted around them.
            var anchors = p.Sections.Select(s => s.us)
                .Concat(SoloStarts(p.Guitar?.Solos)).Concat(SoloStarts(p.Rhythm?.Solos)).Concat(SoloStarts(p.Drums?.Solos))
                .Where(us => us <= end).OrderBy(us => us).ToList();
            var beats = p.Beats.Where(b => b.us > 0 && b.us <= end).OrderBy(b => b.us).ToList();
            int first = 0;

            void FillTo(long stop, bool isAnchor)
            {
                while (true)
                {
                    long left = stop - last;
                    if (isAnchor && left <= HoldUntilAnchorUs) return;

                    long target = ShortTargetUs + (long)(rng.NextDouble() * (LongTargetUs - ShortTargetUs));
                    long aim = last + target;
                    long lo = last + MinShotUs, hi = Math.Min(last + MaxShotUs, isAnchor ? stop - MinShotUs : stop);
                    long beat = -1, measure = -1;
                    while (first < beats.Count && beats[first].us < lo) first++;
                    for (int i = first; i < beats.Count && beats[i].us <= hi; i++)
                    {
                        long us = beats[i].us, off = Math.Abs(us - aim);
                        if (beat < 0 || off < Math.Abs(beat - aim)) beat = us;
                        if (beats[i].type == RawBeat.Measure && off <= MeasureSlackUs && (measure < 0 || off < Math.Abs(measure - aim))) measure = us;
                    }
                    long next = measure >= 0 ? measure : beat;
                    if (next < 0)
                    {
                        if (left <= MaxShotUs) return;
                        next = last + Math.Min(target, left - MinShotUs); // no usable beat: don't hold the shot too long
                    }
                    times.Add(last = next);
                }
            }

            foreach (long us in anchors)
            {
                if (us - last < MinShotUs) continue;
                FillTo(us, true);
                times.Add(last = us);
            }
            FillTo(end, false);
            return times;
        }

        private static IEnumerable<long> SoloStarts(List<(long, long)> solos) =>
            solos == null ? Enumerable.Empty<long>() : solos.Select(s => s.Item1);

        private static byte Soloists(ProcessedChart p, long us)
        {
            static bool In(List<(long start, long end)> solos, long t) => solos != null && solos.Any(s => t >= s.start && t < s.end);
            int f = Nobody;
            if (In(p.Guitar?.Solos, us)) f |= Guitarist;
            if (p.RhythmIsBass && In(p.Rhythm?.Solos, us)) f |= Bassist;
            if (In(p.Drums?.Solos, us)) f |= Drummer;
            return (byte)f;
        }

        // The drummer and singer are steered away from most often.
        private static byte Avoided(Random rng) =>
            rng.Next(10) switch { 0 => Guitarist, 1 => Bassist, < 6 => Drummer, _ => Vocalist };

        // ------------------------------------------------------------------ lighting and mood

        /// <summary>The two lists always change at the same moments.</summary>
        public static (List<(long us, string palette)> lighting, List<(long us, int mood)> moods) Lighting(ProcessedChart p)
        {
            // Its own generator, so changes to the camera logic don't reshuffle the lighting.
            var rng = new Random(Seed(p) ^ 0x5EED);
            bool metal = p.Genre != null && p.Genre.IndexOf("metal", StringComparison.OrdinalIgnoreCase) >= 0;
            var lighting = new List<(long us, string palette)>();
            var moods = new List<(long us, int mood)>();

            foreach (var (us, name) in LightingChanges(p))
            {
                var (palettes, mood) = Style(name);
                string showing = lighting.Count > 0 ? lighting[^1].palette : null;
                var choices = palettes.Where(x => x != showing).ToArray();
                if (choices.Length == 0) choices = palettes;
                lighting.Add((us, choices[rng.Next(choices.Length)]));
                moods.Add((us, metal && mood == Powerful ? Heavy : mood));
            }
            return (lighting, moods);
        }

        private static List<(long us, string name)> LightingChanges(ProcessedChart p)
        {
            var measures = p.Beats.Where(b => b.type == RawBeat.Measure && b.us > 0 && b.us < p.EndUs)
                .Select(b => b.us).OrderBy(us => us).ToList();
            var changes = new List<(long us, string name)> { (0, "") };

            if (p.Sections.Count == 0)
            {
                long last = 0;
                while (true)
                {
                    long aim = last + NoSectionGapUs;
                    long next = measures.Where(us => us >= last + MinLightGapUs).OrderBy(us => Math.Abs(us - aim)).FirstOrDefault();
                    if (next == 0) return changes;
                    changes.Add((last = next, ""));
                }
            }

            // A section starting almost at once also covers the change at 0.
            var spans = new List<(long us, string name)> { (0, "") };
            foreach (var s in p.Sections)
            {
                if (s.us >= p.EndUs) continue;
                if (s.us < MinLightGapUs) spans[0] = (0, s.name);
                else spans.Add(s);
            }
            changes[0] = spans[0];

            for (int i = 0; i < spans.Count; i++)
            {
                var (start, name) = spans[i];
                long stop = i + 1 < spans.Count ? spans[i + 1].us : p.EndUs;
                if (start - changes[^1].us >= MinLightGapUs) changes.Add((start, name));
                if (stop - start <= LongSectionUs) continue;

                long middle = start + (stop - start) / 2;
                long near = measures.Where(us => us - changes[^1].us >= MinLightGapUs && stop - us >= MinLightGapUs)
                    .OrderBy(us => Math.Abs(us - middle)).FirstOrDefault();
                if (near != 0) changes.Add((near, name));
            }
            return changes;
        }

        private static (string[] palettes, int mood) Style(string section)
        {
            foreach (var (keys, palettes, mood) in Styles)
                if (keys.Any(k => section.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)) return (palettes, mood);
            return (OtherPalettes, Neutral);
        }

        // Seeded by the song, so a song always looks the same.
        private static int Seed(ProcessedChart p) => unchecked((int)(p.NoteEndUs ^ (p.NoteEndUs >> 32)));
    }
}
