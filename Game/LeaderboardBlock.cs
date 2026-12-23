using System;
using HarmonyLib;
using RebirthClient;
using RebirthClient.Menu.MusicLibrary;
using RebirthCommon.Song;
using StageTourCustomSongs.Library;
using UnityEngine;

namespace StageTourCustomSongs.Game
{
    /// <summary>
    /// The game asks its server for scores whenever a song is shown in the library. Custom songs can't have any, so
    /// for them these patches skip the request and show the game's own "no leaderboard" message.
    /// </summary>
    internal static class LeaderboardBlock
    {
        private static bool _warned;

        public static void Apply(Harmony h)
        {
            Patch(h, typeof(Leaderboard), nameof(Leaderboard.PopulateLeaderboard), nameof(Leaderboard_Prefix));
            Patch(h, typeof(TopTenLeaderboard), nameof(TopTenLeaderboard.PopulateTopTenLeaderboard), nameof(TopTen_Prefix));
        }

        private static void Patch(Harmony h, Type type, string method, string prefix)
        {
            try
            {
                var target = AccessTools.Method(type, method) ?? throw new MissingMethodException(type.Name, method);
                h.Patch(target, prefix: new HarmonyMethod(typeof(LeaderboardBlock), prefix));
                Plugin.Verbose($"Patched {type.Name}.{method}");
            }
            catch (Exception e)
            {
                Plugin.L.LogError($"Could not block {type.Name} requests for custom songs: {e.Message}");
            }
        }

        private static bool Blocks(SongEntry song)
        {
            try { return Plugin.BlockLeaderboards.Value && song != null && SongLibrary.IsCustom(song.Id); }
            catch (Exception e) { Warn(e); return false; }
        }

        private static bool Leaderboard_Prefix(Leaderboard __instance)
        {
            if (!Blocks(__instance._songEntry)) return true;
            try
            {
                __instance._cancellationTokenSource?.Cancel(); // the previous song's request may still be running
                __instance._fetchedSongEntry = __instance._songEntry;
                __instance._leaderboardEntries?.Clear();
                Show(__instance._playerLeaderboardEntry?.gameObject, false);
                Show(__instance._playerNotLoggedInText, false);
                Show(__instance._failedText, false);
                Show(__instance._noEntriesText, false);
                Show(__instance._playerNoEntryText, false);
                Show(__instance._noLeaderboardText, true);
                var nav = __instance.NavGroup;
                if (nav != null) nav.Refresh();
            }
            catch (Exception e) { Warn(e); }
            return false; // even if the panel couldn't be tidied, don't send the request
        }

        private static bool TopTen_Prefix(TopTenLeaderboard __instance)
        {
            if (!Blocks(__instance._songEntry)) return true;
            try
            {
                __instance._topTenCancellationTokenSource?.Cancel();
                __instance.ResetEntryStyles();
                __instance.HideTopTenEntryData();
                Show(__instance._playerNotLoggedInText, false);
                Show(__instance._failedText, false);
                Show(__instance._noEntriesText, false);
                Show(__instance._playerNoEntryText, false);
                Show(__instance._noLeaderboardText, true);
            }
            catch (Exception e) { Warn(e); }
            return false;
        }

        private static void Show(GameObject o, bool show)
        {
            if (o != null) o.SetActive(show);
        }

        private static void Warn(Exception e)
        {
            if (_warned) return;
            _warned = true;
            Plugin.L.LogWarning("Leaderboard block: " + e.Message);
        }
    }
}
