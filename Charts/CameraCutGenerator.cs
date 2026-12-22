using System;
using System.Collections.Generic;
using System.Linq;

namespace StageTourCustomSongs.Charts
{
    /// <summary>
    /// Times camera cuts for charts that have none. Cuts land on measure lines, section starts and solo starts.
    /// The game chooses the actual shot; this only decides when to cut and which performer to favour.
    /// </summary>
    public static class CameraCutGenerator
    {
        // RebirthCommon.Info.PerformerKindFlag values. None lets the game mix every kind of shot.
        public const byte Anyone = 0, Guitarist = 1, Bassist = 2, Drummer = 4;

        private const long MinShotUs = 2_000_000;       // never cut faster than this
        private const long ShortTargetUs = 3_500_000;   // normal shots last between these two,
        private const long LongTargetUs = 7_000_000;    // rounded up to the next measure
        private const long MeasureGraceUs = 3_000_000;  // very long measures: cut on a beat after this much extra

        public static List<(long us, byte focus)> Generate(ProcessedChart p)
        {
            var cuts = new List<(long us, byte focus)> { (0, Anyone) };
            long end = Math.Max(p.EndUs, p.NoteEndUs) - MinShotUs;
            if (end <= 0) return cuts;

            // Section and solo starts are always worth a cut, so nearby measure lines give way to them.
            var strong = new SortedSet<long>(p.Sections.Select(s => s.us)
                .Concat(SoloStarts(p.Guitar?.Solos)).Concat(SoloStarts(p.Rhythm?.Solos)).Concat(SoloStarts(p.Drums?.Solos))
                .Where(us => us > 0 && us < end));
            var beats = p.Beats.Where(b => b.us > 0 && b.us < end).ToList();

            var points = strong.Select(us => (us, kind: 0))
                .Concat(beats.Select(b => (b.us, kind: b.type == RawBeat.Measure ? 1 : 2)))
                .OrderBy(x => x.us).ThenBy(x => x.kind);

            // Seeded by the song, so a song always cuts in the same places.
            var rng = new Random(unchecked((int)(p.NoteEndUs ^ (p.NoteEndUs >> 32))));
            long NextTarget() => ShortTargetUs + (long)(rng.NextDouble() * (LongTargetUs - ShortTargetUs));

            long last = 0, target = NextTarget();
            int soloShots = 0;
            foreach (var (us, kind) in points)
            {
                long shot = us - last;
                if (shot < MinShotUs) continue;
                if (kind == 1 && shot < target) continue;
                if (kind == 2 && shot < target + MeasureGraceUs) continue;
                if (kind != 0 && strong.GetViewBetween(us, us + MinShotUs - 1).Count > 0) continue;

                byte focus = Focus(p, us);
                soloShots = focus == Anyone ? 0 : soloShots + 1;
                if (soloShots > 0 && soloShots % 3 == 0) focus = Anyone; // breaks up long solos
                cuts.Add((us, focus));
                last = us;
                target = NextTarget();
            }
            return cuts;
        }

        private static IEnumerable<long> SoloStarts(List<(long, long)> solos) =>
            solos == null ? Enumerable.Empty<long>() : solos.Select(s => s.Item1);

        private static byte Focus(ProcessedChart p, long us)
        {
            static bool In(List<(long start, long end)> solos, long t) => solos != null && solos.Any(s => t >= s.start && t < s.end);
            int f = Anyone;
            if (In(p.Guitar?.Solos, us)) f |= Guitarist;
            if (p.RhythmIsBass && In(p.Rhythm?.Solos, us)) f |= Bassist;
            if (In(p.Drums?.Solos, us)) f |= Drummer;
            return (byte)f;
        }
    }
}
