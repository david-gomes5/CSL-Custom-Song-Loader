using System;
using HarmonyLib;
using RebirthClient.Common;
using RebirthClient.Common.Loading;
using RebirthClient.Common.Playlists;
using RebirthClient.Common.Song;
using RebirthClient.Menu;
using RebirthClient.Menu.DifficultySelect;
using RebirthClient.Menu.MusicLibrary;
using RebirthCommon.Song;
using StageTourCustomSongs.Game;
using StageTourCustomSongs.Library;
using MusicLibraryPage = RebirthClient.Menu.MusicLibrary.MusicLibrary;

namespace StageTourCustomSongs
{
    /// <summary>
    /// Keeps custom songs out of online rooms, because the other players don't have them. <see cref="SongListFilter"/>
    /// hides them while SocialManager.IsInRoom is true, and the checks here stop one that was picked some other way.
    /// </summary>
    internal static unsafe class OnlineRooms
    {
        private static readonly RoomGate Gate = new(ReadRoomState, message => Plugin.L.LogWarning(
            "Could not tell whether you are in an online room, so custom songs are NOT being hidden. " +
            "Don't pick custom songs in online rooms. Reason: " + message));

        private static string _selectionBeforeRoom;
        private static bool _enabled;

        /// <summary>True while custom songs must not be shown or played because of an online room.</summary>
        internal static bool Hiding => _enabled && Gate.InRoom;

        public static void Apply(Harmony h)
        {
            if (!Plugin.HideInOnlineRooms.Value)
            {
                Plugin.L.LogWarning("Custom songs are not hidden in online rooms (Safety.HideInOnlineRooms is off). Don't pick them there.");
                return;
            }
            _enabled = true;

            bool ok = SongListFilter.Installed;
            ok &= Patch(h, typeof(GlobalVariables), "Update", postfix: nameof(Update_Postfix));
            ok &= Patch(h, typeof(SongListItem), "OnSubmit", prefix: nameof(Submit_Prefix));
            ok &= Patch(h, typeof(MusicLibraryPage), "BuildMultiplayerPlaylist", postfix: nameof(BuildPlaylist_Postfix));
            ok &= Patch(h, typeof(DifficultySelect), "StartGame", prefix: nameof(StartGame_Prefix));

            if (ok) Plugin.L.LogInfo("Custom songs will be hidden in online rooms");
            else Plugin.L.LogWarning("Custom songs may still show up in online rooms, because part of the block could not be installed. Don't pick them there.");
        }

        private static bool Patch(Harmony h, Type type, string method, string prefix = null, string postfix = null)
        {
            try
            {
                var target = AccessTools.Method(type, method) ?? throw new MissingMethodException("method not found, the game may have updated");
                h.Patch(target,
                    prefix: prefix != null ? new HarmonyMethod(typeof(OnlineRooms), prefix) : null,
                    postfix: postfix != null ? new HarmonyMethod(typeof(OnlineRooms), postfix) : null);
                Plugin.Verbose($"Patched {type.Name}.{method}");
                return true;
            }
            catch (Exception e)
            {
                Plugin.L.LogError($"Online room block: failed to patch {type.Name}.{method}: {e.Message}");
                return false;
            }
        }

        // ------------------------------------------------------------------ room state

        /// <summary>This is the check the game itself uses everywhere. It is true for hosts and guests, in private and open parties.</summary>
        private static bool ReadRoomState()
        {
            var social = GlobalVariables.Social;
            return social != null && social.IsInRoom; // no SocialManager yet means the game is still starting
        }

        private static void Update_Postfix()
        {
            var change = Gate.Poll();
            if (change == RoomGate.Change.None) return;
            try
            {
                if (change == RoomGate.Change.Joined)
                {
                    Plugin.L.LogInfo("Joined an online room: custom songs are hidden until you leave.");
                    var selected = MusicLibraryPage._selectedSongId;
                    _selectionBeforeRoom = SongLibrary.IsCustom(selected) ? selected : null;
                }
                else
                {
                    bool shown = Plugin.ShowCustomSongs.Value;
                    Plugin.L.LogInfo(shown ? "Left the online room: custom songs are back."
                        : "Left the online room: custom songs stay hidden, because they are switched off in the settings.");
                    if (shown && _selectionBeforeRoom != null) MusicLibraryPage._selectedSongId = _selectionBeforeRoom;
                    _selectionBeforeRoom = null;
                }
                SongListFilter.RefreshOpenLibrary();
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Could not refresh the song library after a room change. Reopen it to update the list: " + e.Message);
            }
        }

        // ------------------------------------------------------------------ safety net

        /// <summary>For a row that was already on screen, or a playlist, which has its own list of songs.</summary>
        private static bool Submit_Prefix(SongListItem __instance, ref bool __result)
        {
            try
            {
                if (!IsBlocked(__instance._entry)) return true;
                LogBlocked(__instance._entry, "it was not selected");
                __result = false;
                return false;
            }
            catch (Exception e) { Plugin.L.LogWarning("Online room check failed when a song was picked: " + e.Message); return true; }
        }

        /// <summary>The party's setlist is built from every player's pick, including picks sent by other players.</summary>
        private static void BuildPlaylist_Postfix(Playlist __result)
        {
            try
            {
                if (__result == null || !Hiding) return;
                for (int i = __result.Count - 1; i >= 0; i--)
                {
                    var song = __result[i];
                    if (!SongLibrary.IsCustom(song?.Id)) continue;
                    __result.Remove(i);
                    LogBlocked(song, "it was removed from the party's setlist");
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("Could not check the party's setlist for custom songs: " + e.Message); }
        }

        /// <summary>
        /// Covers a room that was created after the song was picked, for example by inviting a friend from the
        /// difficulty screen. Without a song, StartGame goes back a page by itself, before it tells the room anything.
        /// </summary>
        private static void StartGame_Prefix(DifficultySelect __instance)
        {
            try
            {
                // The game ignores StartGame in these two cases, so there is nothing to stop.
                if (__instance._partyBecameEmpty || !Hiding || !GlobalVariables.Social.IsHost) return;
                var menu = __instance._menuStateManager;
                if (menu == null) return;

                // GameplayParameters is a struct inside MenuStateManager. The wrapper would hand out a copy of it.
                IntPtr selectionClass = Il2CppUtil.ClassOf<SongSelection>();
                byte* selection = (byte*)menu.Pointer + IntPtr.Size * 2
                    + Il2CppUtil.FieldOffset(Il2CppUtil.ClassOf<MenuStateManager>(), "GameplayParameters")
                    + Il2CppUtil.FieldOffset(Il2CppUtil.ClassOf<GameplayParameters>(), "SongSelection");
                var single = (IntPtr*)(selection + Il2CppUtil.FieldOffset(selectionClass, "_singleSong"));
                var playlist = (IntPtr*)(selection + Il2CppUtil.FieldOffset(selectionClass, "<Playlist>k__BackingField"));
                int index = *(int*)(selection + Il2CppUtil.FieldOffset(selectionClass, "<PlaylistIndex>k__BackingField"));

                SongEntry song = *single != IntPtr.Zero ? new SongEntry(*single)
                    : *playlist != IntPtr.Zero ? new Playlist(*playlist)[index] : null;
                if (!IsBlocked(song)) return;

                *single = IntPtr.Zero;
                *playlist = IntPtr.Zero;
                LogBlocked(song, "it was not started");
            }
            catch (Exception e) { Plugin.L.LogWarning("Online room check failed when starting a song: " + e.Message); }
        }

        /// <summary>
        /// Last resort, for a song another player's game told this one to load. The caller returns no chart, which
        /// the game treats as a failed load: it logs an error and goes back to the menu.
        /// </summary>
        public static bool BlockChart(SongEntry song)
        {
            if (!IsBlocked(song)) return false;
            LogBlocked(song, "its chart was not loaded");
            return true;
        }

        private static bool IsBlocked(SongEntry song) => song != null && SongLibrary.IsCustom(song.Id) && Hiding;

        private static void LogBlocked(SongEntry song, string result) =>
            Plugin.L.LogWarning($"[{SongLibrary.Get(song.Id)?.Title}] custom songs can't be played in an online room, so {result}.");
    }
}
