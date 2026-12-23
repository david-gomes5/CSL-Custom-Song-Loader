using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RebirthClient.Common.Song;
using RebirthCommon.Song;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Covers;
using StageTourCustomSongs.Game;
using UnityEngine;

namespace StageTourCustomSongs.Library
{
    /// <summary>Holds all loaded custom songs and injects them into the game's song list.</summary>
    internal static class SongLibrary
    {
        private static readonly ConcurrentDictionary<string, CustomSong> Songs = new();
        private static readonly ConcurrentDictionary<string, SongNode> Nodes = new();
        private static readonly ConcurrentDictionary<string, Texture2D> Art = new();
        private static readonly HashSet<string> ArtFailed = new();
        private static readonly CoverQueue Covers = new(PrepareCover);
        private static bool _coverShown;
        private static readonly List<SongEntry> KeepAlive = new();
        private static bool _injected;

        public static bool IsCustom(string id) => id != null && Songs.ContainsKey(id);

        public static CustomSong Get(string id) => id != null && Songs.TryGetValue(id, out var s) ? s : null;

        /// <summary>Called from SongContainer.LoadManifest (song cache build, background thread).</summary>
        public static void InjectInto(
            Il2CppSystem.Collections.Generic.List<SongEntry> songs,
            Il2CppSystem.Collections.Generic.SortedDictionary<string, Il2CppSystem.Collections.Generic.List<string>> genres)
        {
            if (_injected) return;
            _injected = true;

            var sw = Stopwatch.StartNew();
            GameSongFactory.MeasureUnits(songs);

            var folders = new List<(string dir, string root)>();
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var root in Plugin.AllSongFolders)
            {
                if (!Directory.Exists(root)) { Plugin.L.LogInfo($"Song folder does not exist, skipping: {root}"); continue; }
                int before = folders.Count;
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(root, "*", options).Prepend(root))
                        if (CustomSong.IsSongFolder(dir)) folders.Add((dir, root));
                }
                catch (Exception e) { Plugin.L.LogError($"Error while scanning {root}: {e.Message}"); }
                Plugin.L.LogInfo($"Found {folders.Count - before} song folder(s) in {root}");
            }

            // Parse everything in parallel (pure managed work).
            var parsed = new ConcurrentBag<(CustomSong song, ProcessedChart chart)>();
            Parallel.ForEach(folders, item =>
            {
                var (dir, root) = item;
                try
                {
                    var song = CustomSong.FromFolder(dir, root);
                    var chart = ChartProcessor.LoadFromFolder(dir, song.Ini, Plugin.GeneratePadCharts.Value);
                    song.ApplyChart(chart);
                    if (song.Audio.Count == 0)
                    {
                        Plugin.L.LogWarning($"Skipping '{dir}': no audio files (song.ogg, guitar.ogg, ...) found.");
                        return;
                    }
                    if (!song.HasGuitar && !song.HasRhythm && !song.HasDrums)
                    {
                        Plugin.L.LogWarning($"Skipping '{dir}': no guitar, bass, rhythm or drums chart found (vocals-only charts aren't supported yet).");
                        return;
                    }
                    parsed.Add((song, chart));
                }
                catch (Exception e)
                {
                    Plugin.L.LogWarning($"Skipping '{dir}': {e.Message}");
                }
            });

            // Create game objects sequentially on this (IL2CPP-attached) thread.
            int added = 0;
            foreach (var (song, chart) in parsed.OrderBy(p => p.song.Artist).ThenBy(p => p.song.Title))
            {
                if (Songs.ContainsKey(song.Id))
                {
                    Plugin.L.LogWarning($"Skipping '{song.Folder}': a song at the same relative path was already loaded from another folder ({Songs[song.Id].Folder}).");
                    continue;
                }
                try
                {
                    var entry = GameSongFactory.CreateEntry(song, Plugin.ComputeRatings.Value ? chart : null);
                    Songs[song.Id] = song;
                    songs.Add(entry);
                    KeepAlive.Add(entry);
                    try { SongContainer.TryAddGenres(entry.Song, genres); } catch (Exception ge) { Plugin.Verbose("TryAddGenres: " + ge.Message); }
                    added++;
                    Plugin.Verbose($"Added '{song.Artist} - {song.Title}' ({song.Id}) instruments: " +
                                   $"{(song.HasGuitar ? "guitar " : "")}{(song.HasRhythm ? (song.RhythmIsBass ? "bass " : "rhythm ") : "")}{(song.HasDrums ? (song.ProDrums ? "pro-drums " : "drums ") : "")}{(song.HasPads ? "pads" : "")}");
                }
                catch (Exception e)
                {
                    Plugin.L.LogError($"Failed to add '{song.Folder}': {e}");
                }
            }
            Plugin.L.LogInfo($"Added {added} custom song(s) in {sw.ElapsedMilliseconds} ms");
        }

        /// <summary>Returns a stand-in SongNode for a custom song (album art holder).</summary>
        public static SongNode GetNode(string id)
        {
            var song = Get(id);
            if (song == null) return null;
            var node = Nodes.GetOrAdd(id, _ => GameSongFactory.CreateNode(song));

            // The game asks for this whenever a song's row scrolls into view and again when the song is selected, and
            // waits for the answer. So it gets a black cover at once, and the picture is put into it when it's ready.
            if (song.AlbumArtPath != null && Plugin.OnMainThread)
            {
                if (Art.ContainsKey(id)) Covers.Hurry(id);
                else if (!ArtFailed.Contains(id))
                {
                    try
                    {
                        var tex = GameSongFactory.CreateCover();
                        Art[id] = tex;
                        node._AlbumArt_k__BackingField = tex;
                        Covers.Request(id, song.AlbumArtPath);
                    }
                    catch (Exception e)
                    {
                        ArtFailed.Add(id);
                        Plugin.L.LogWarning($"[{song.Title}] album art failed: {e.Message}");
                    }
                }
            }
            return node;
        }

        private static byte[] PrepareCover(string path) =>
            Bc1.EncodeChain(WicImage.LoadSquare(path, GameSongFactory.CoverSize), GameSongFactory.CoverSize);

        /// <summary>Runs every frame on the main thread. Handing over a finished cover is quick, but one per frame is plenty.</summary>
        public static void ShowFinishedCover()
        {
            if (!Covers.TryTake(out var cover)) return;
            if (!Art.TryGetValue(cover.Id, out var tex)) return;
            try
            {
                if (cover.Data != null) GameSongFactory.FillCover(tex, cover.Data);
                else
                {
                    Plugin.Verbose($"[{Get(cover.Id)?.Title}] {cover.Error}; trying Unity's decoder");
                    if (!GameSongFactory.LoadAlbumArt(tex, cover.Path)) throw new System.IO.InvalidDataException(cover.Error);
                }
                if (_coverShown) return;
                _coverShown = true;
                Plugin.L.LogInfo("Album covers are loaded in the background");
            }
            catch (Exception e)
            {
                ArtFailed.Add(cover.Id);
                Art.TryRemove(cover.Id, out _);
                if (Nodes.TryGetValue(cover.Id, out var node)) node._AlbumArt_k__BackingField = null;
                Plugin.L.LogWarning($"[{Get(cover.Id)?.Title}] album art failed: {e.Message}");
            }
        }
    }
}
