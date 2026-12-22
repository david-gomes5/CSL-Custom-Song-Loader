using System;
using System.Collections.Generic;
using System.Linq;

namespace StageTourCustomSongs.Library
{
    /// <summary>Finds the official genre combination closest to a custom song's genre.</summary>
    public static class GenreMatcher
    {
        /// <summary>
        /// Picks the combination sharing the most words with <paramref name="wanted"/>, then the one with the fewest
        /// other genres, then the most common. If the main genre isn't named ("Alternative"), the usual one is preferred,
        /// so it becomes Rock / Alt and not Metal / Alt. Without a match it returns the most common combination.
        /// </summary>
        public static string[] Pick(string wanted, IReadOnlyList<string[]> official)
        {
            var words = Words(wanted);
            var usual = official.GroupBy(g => g.FirstOrDefault()).OrderByDescending(g => g.Count()).First().Key;
            return official.GroupBy(g => string.Join("\u0001", g))
                .Select(g =>
                {
                    int shared = 0, other = 0;
                    foreach (var genre in g.First())
                    {
                        var w = Words(genre);
                        if (w.Count > 0 && w.IsSubsetOf(words)) shared += w.Count; else other++;
                    }
                    var main = g.First().FirstOrDefault();
                    bool likely = shared == 0 || main == usual || Words(main).Overlaps(words);
                    return (genres: g.First(), likely, shared, other: shared > 0 ? other : 0, count: g.Count());
                })
                .OrderByDescending(x => x.shared).ThenByDescending(x => x.likely).ThenBy(x => x.other).ThenByDescending(x => x.count)
                .First().genres;
        }

        private static HashSet<string> Words(string genre) =>
            (genre ?? "").ToLowerInvariant().Split(new[] { ' ', '/', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w switch { "alternative" => "alt", "progressive" => "prog", "hip-hop" => "hop", _ => w }).ToHashSet();
    }
}
