using System;
using System.IO;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace StageTourCustomSongs
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BasePlugin
    {
        public const string Guid = "community.stagetour.customsongs";
        public const string Name = "Stage Tour Custom Songs";
        public const string Version = "0.1.0";

        internal static ManualLogSource L;
        internal static int MainThreadId;

        internal static ConfigEntry<string> SongsFolder;
        internal static ConfigEntry<bool> ShowCustomSongs;
        internal static ConfigEntry<bool> BlockOnlineUpload;
        internal static ConfigEntry<bool> BlockAnalytics;
        internal static ConfigEntry<bool> DisableStatSaving;
        internal static ConfigEntry<bool> HideInOnlineRooms;
        internal static ConfigEntry<bool> GeneratePadCharts;
        internal static ConfigEntry<bool> GenerateCameraCuts;
        internal static ConfigEntry<bool> GenerateLighting;
        internal static ConfigEntry<bool> ComputeRatings;
        internal static ConfigEntry<float> MixCacheLimitGB;
        internal static ConfigEntry<bool> VerboseLogging;
        internal static ConfigEntry<bool> DumpOfficialChart;

        internal static ConfigEntry<string> ExtraSongFolders;
        internal static readonly System.Collections.Generic.List<string> AllSongFolders = new();
        internal static string ResolvedSongsFolder;
        internal static string CacheFolder;

        public override void Load()
        {
            L = Log;
            MainThreadId = Thread.CurrentThread.ManagedThreadId;

            SongsFolder = Config.Bind("General", "SongsFolder", "CustomSongs",
                "Folder scanned for custom songs. Relative paths are relative to the game folder (next to StageTour.exe). " +
                "Each song is a folder containing song.ini, notes.mid or notes.chart, and .ogg/.mp3/.wav/.flac stems.");
            ExtraSongFolders = Config.Bind("General", "ExtraSongFolders", "",
                "More folders to load songs from, separated by ; (for example an existing Clone Hero or YARG library: " +
                "C:\\Games\\Clone Hero\\Songs;D:\\Songs). Sub-folders are scanned too. Leave empty to only use SongsFolder.");
            ShowCustomSongs = Config.Bind("General", "ShowCustomSongs", true,
                "Show custom songs in the song list. Turn off to see only the official songs. The game's general settings have a switch for this, " +
                "which works without a restart.");
            BlockOnlineUpload = Config.Bind("Safety", "BlockOnlineUpload", true,
                "Do not start the online performance/score upload when playing a custom song. Strongly recommended.");
            BlockAnalytics = Config.Bind("Safety", "BlockAnalytics", true,
                "Do not send the game's gameplay analytics report after playing a custom song. Official songs are not affected.");
            DisableStatSaving = Config.Bind("Safety", "DisableStatSaving", true,
                "Mark the band as 'stat saving disabled' while playing a custom song, so it is not recorded in your profile stats.");
            HideInOnlineRooms = Config.Bind("Safety", "HideInOnlineRooms", true,
                "Hide custom songs while you are in an online room, because the other players don't have them. They come back when you leave. " +
                "Solo and local multiplayer are not affected.");
            GeneratePadCharts = Config.Bind("Charts", "GeneratePadCharts", true,
                "Generate 4-lane and 5-lane pad charts from the guitar part (or bass if there is no guitar).");
            GenerateCameraCuts = Config.Bind("Charts", "GenerateCameraCuts", true,
                "Cut between venue cameras on beats, sections and solos. Custom charts have no camera data, so without this the camera barely changes.");
            GenerateLighting = Config.Bind("Charts", "GenerateLighting", true,
                "Change the venue lighting and the performers' moods to follow the song's sections.");
            ComputeRatings = Config.Bind("Charts", "ComputeDifficultyRatings", true,
                "Build every chart once at startup to compute the game's difficulty ratings. Turn off to speed up startup with huge libraries.");
            MixCacheLimitGB = Config.Bind("Audio", "MixCacheLimitGB", 5f,
                "Largest size in GB of the cache for stems mixed from several files, such as drums_1 to drums_4. " +
                "The least recently used mixes are deleted first and rebuilt when needed. 0 means no limit.");
            VerboseLogging = Config.Bind("Debug", "VerboseLogging", false, "Log extra detail while scanning and loading songs.");
            DumpOfficialChart = Config.Bind("Debug", "DumpOfficialChart", false,
                "Log the first notes of the next OFFICIAL song you play. Used to verify the chart format; leave off normally.");

            string gameDir = Paths.GameRootPath;
            ResolvedSongsFolder = Path.IsPathRooted(SongsFolder.Value) ? SongsFolder.Value : Path.Combine(gameDir, SongsFolder.Value);
            CacheFolder = Path.Combine(Paths.CachePath, "StageTourCustomSongs");
            try
            {
                Directory.CreateDirectory(ResolvedSongsFolder);
                Directory.CreateDirectory(CacheFolder);
            }
            catch (Exception e) { L.LogError($"Could not create folders: {e.Message}"); }

            Audio.StemMixer.TrimCache();

            AllSongFolders.Add(ResolvedSongsFolder);
            foreach (var raw in (ExtraSongFolders.Value ?? "").Split(new[] { ';', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Trim().Trim('"');
                if (p.Length == 0) continue;
                p = Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(gameDir, p));
                if (AllSongFolders.Exists(x => string.Equals(Path.GetFullPath(x).TrimEnd('\\', '/'), p.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))) continue;
                if (!Directory.Exists(p)) { L.LogWarning($"Extra song folder not found: {p}"); continue; }
                AllSongFolders.Add(p);
            }

            L.LogInfo($"{Name} {Version} - song folders: {string.Join("; ", AllSongFolders)}");

            try
            {
                var harmony = new Harmony(Guid);
                Patches.Apply(harmony);
                NativeHooks.Apply();
                SongListFilter.Apply(harmony);
                OnlineRooms.Apply(harmony);
                SettingsRow.Apply(harmony);
            }
            catch (Exception e)
            {
                L.LogError("Failed to apply patches: " + e);
            }
        }

        internal static void Verbose(string msg)
        {
            if (VerboseLogging != null && VerboseLogging.Value) L.LogInfo(msg);
        }

        internal static bool OnMainThread => Thread.CurrentThread.ManagedThreadId == MainThreadId;
    }
}
