using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Common;
using RebirthClient.Menu.MusicLibrary;
using RebirthCommon.Song;
using StageTourCustomSongs.Library;
using MusicLibraryPage = RebirthClient.Menu.MusicLibrary.MusicLibrary;

namespace StageTourCustomSongs
{
    /// <summary>
    /// Hides custom songs from the song library, either because the player switched them off or because of an online
    /// room. The songs stay in the game's list, so its sorting is untouched and they can come back at any time. They
    /// only fail the library's own filter check, exactly as if a filter had excluded them.
    /// </summary>
    internal static unsafe class SongListFilter
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate byte SatisfiesFiltersFn(IntPtr self, IntPtr methodInfo);

        private static SatisfiesFiltersFn _filterHook;
        private static SatisfiesFiltersFn _filterOriginal;
        private static INativeDetour _filterDetour;

        // SongLibrary keeps these entries alive and the game's GC doesn't move objects, so the addresses stay valid.
        private static readonly ConcurrentDictionary<IntPtr, byte> CustomEntries = new();

        private static MusicLibraryPage _library;

        /// <summary>False if any part could not be installed, so custom songs may show up when they should be hidden.</summary>
        internal static bool Installed { get; private set; }

        private static bool Hidden => !Plugin.ShowCustomSongs.Value || OnlineRooms.Hiding;

        public static void Register(SongEntry entry) => CustomEntries[entry.Pointer] = 0;

        public static void Apply(Harmony h)
        {
            bool ok = HookFilter();
            ok &= Patch(h, typeof(SearchContext), "set_Argument", nameof(Search_Postfix));
            ok &= Patch(h, typeof(MusicLibraryPage), "OnEnable", nameof(LibraryOpened_Postfix));
            Installed = ok;

            string state = Plugin.ShowCustomSongs.Value ? "on" : "off";
            if (ok) Plugin.L.LogInfo($"Custom songs are switched {state} (General.ShowCustomSongs)");
            else Plugin.L.LogWarning("Custom songs may still show up when they are switched off, because part of the song list filter could not be installed.");
        }

        /// <summary>Called on the main thread by the switch in the settings menu.</summary>
        public static void SetShown(bool shown)
        {
            if (Plugin.ShowCustomSongs.Value == shown) return;
            Plugin.ShowCustomSongs.Value = shown; // saved to the config file at once
            Plugin.L.LogInfo(shown ? "Custom songs switched on: they are back in the song list."
                : "Custom songs switched off: the song list shows only official songs.");
            try
            {
                // The library opens at the last selected song. With none, it opens as it does after starting the game.
                if (!shown && SongLibrary.IsCustom(MusicLibraryPage._selectedSongId)) MusicLibraryPage._selectedSongId = null;
                RefreshOpenLibrary();
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("Could not refresh the song library after switching custom songs. Reopen it to update the list: " + e.Message);
            }
        }

        private static bool Patch(Harmony h, Type type, string method, string postfix)
        {
            try
            {
                var target = AccessTools.Method(type, method) ?? throw new MissingMethodException("method not found, the game may have updated");
                h.Patch(target, postfix: new HarmonyMethod(typeof(SongListFilter), postfix));
                Plugin.Verbose($"Patched {type.Name}.{method}");
                return true;
            }
            catch (Exception e)
            {
                Plugin.L.LogError($"Song list filter: failed to patch {type.Name}.{method}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// SongEntry.SatisfiesFilters decides which songs, sections and filter buttons the library shows. It runs for
        /// every song on each refresh, so this is a raw detour that only compares pointers for official songs.
        /// </summary>
        private static bool HookFilter()
        {
            try
            {
                var method = typeof(SongEntry).GetMethod("SatisfiesFilters") ?? throw new MissingMethodException("SongEntry.SatisfiesFilters not found");
                var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
                var fn = *(IntPtr*)(IntPtr)field.GetValue(null);
                if (fn == IntPtr.Zero) throw new InvalidOperationException("method pointer is null");
                _filterHook = SatisfiesFilters;
                _filterDetour = INativeDetour.CreateAndApply(fn, _filterHook, out _filterOriginal);
                return true;
            }
            catch (Exception e)
            {
                Plugin.L.LogError("Song list filter: could not hook the song library's filter: " + e.Message);
                return false;
            }
        }

        private static byte SatisfiesFilters(IntPtr self, IntPtr methodInfo) =>
            CustomEntries.ContainsKey(self) && Hidden ? (byte)0 : _filterOriginal(self, methodInfo);

        /// <summary>Search looks through every song and ignores the filters, so its results need their own pass.</summary>
        private static void Search_Postfix(SearchContext __instance)
        {
            try
            {
                if (!Hidden) return;
                var results = __instance._searchResults;
                for (int i = results.Count - 1; i >= 0; i--)
                    if (SongLibrary.IsCustom(results[i]?.Id)) results.RemoveAt(i);
            }
            catch (Exception e) { Plugin.L.LogWarning("Could not remove custom songs from the search results: " + e.Message); }
        }

        private static void LibraryOpened_Postfix(MusicLibraryPage __instance) => _library = __instance;

        internal static void RefreshOpenLibrary()
        {
            if (_library == null || !_library.isActiveAndEnabled) return; // opening it builds a fresh list anyway
            var search = _library._songList._searching?.Argument;
            if (string.IsNullOrEmpty(search)) _library.RefreshSongList();
            else _library.Search(search);
        }
    }
}
