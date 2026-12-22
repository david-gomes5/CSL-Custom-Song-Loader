using System;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using Il2CppInterop.Common;
using RebirthClient.Gameplay;

namespace StageTourCustomSongs
{
    /// <summary>
    /// GameplayManager.StartPerformanceServer is an async method on a struct state machine that
    /// streams your performance to the online servers. It is fire-and-forget, so returning from
    /// its first MoveNext without doing anything simply means "no upload" (same as playing offline).
    /// A raw native detour is used because Harmony can't safely wrap a struct 'this' pointer.
    /// </summary>
    internal static unsafe class NativeHooks
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MoveNextFn(IntPtr self, IntPtr methodInfo);

        private static MoveNextFn _hook;
        private static MoveNextFn _original;
        private static INativeDetour _detour;

        // GameplayAnalyticsReporter.TrySubmit(controllers, gameplayParameters, resultStats). Every argument is a
        // reference, or a struct passed by hidden pointer, so all of them are pointer-sized here.
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void TrySubmitFn(IntPtr self, IntPtr controllers, IntPtr parameters, IntPtr stats, IntPtr methodInfo);

        private static TrySubmitFn _analyticsHook;
        private static TrySubmitFn _analyticsOriginal;
        private static INativeDetour _analyticsDetour;

        private static bool IsCustomSong => Patches.CustomSongActive || Patches.LastChartWasCustom;

        public static void Apply()
        {
            ApplyPerformanceHook();
            ApplyAnalyticsHook();
        }

        /// <summary>
        /// The post-song analytics report is separate from the performance upload. TrySubmit builds and sends it
        /// without returning anything, so skipping the call means no report is created.
        /// </summary>
        private static void ApplyAnalyticsHook()
        {
            try
            {
                var method = typeof(GameplayAnalyticsReporter).GetMethod("TrySubmit");
                if (method == null) throw new MissingMethodException("GameplayAnalyticsReporter.TrySubmit not found");
                var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
                var fn = *(IntPtr*)(IntPtr)field.GetValue(null);
                if (fn == IntPtr.Zero) throw new InvalidOperationException("method pointer is null");
                _analyticsHook = AnalyticsHook;
                _analyticsDetour = INativeDetour.CreateAndApply(fn, _analyticsHook, out _analyticsOriginal);
                Plugin.L.LogInfo("Analytics block for custom songs installed");
            }
            catch (Exception e)
            {
                Plugin.L.LogError("Could not install the analytics block for custom songs: " + e.Message);
            }
        }

        private static void AnalyticsHook(IntPtr self, IntPtr controllers, IntPtr parameters, IntPtr stats, IntPtr methodInfo)
        {
            if (Plugin.BlockAnalytics.Value && IsCustomSong)
            {
                Plugin.L.LogInfo("Custom song: skipping gameplay analytics.");
                return;
            }
            _analyticsOriginal(self, controllers, parameters, stats, methodInfo);
        }

        private static void ApplyPerformanceHook()
        {
            try
            {
                var method = typeof(GameplayManager._StartPerformanceServer_d__253).GetMethod("MoveNext");
                var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
                var methodInfo = (IntPtr)field.GetValue(null);
                var fn = *(IntPtr*)methodInfo;
                if (fn == IntPtr.Zero) throw new InvalidOperationException("method pointer is null");
                _hook = Hook;
                _detour = INativeDetour.CreateAndApply(fn, _hook, out _original);
                Plugin.Verbose("Performance upload hook installed");
            }
            catch (Exception e)
            {
                Plugin.L.LogError("Could not install the online-upload block for custom songs: " + e.Message +
                                  " - custom songs will still work, but play them offline to be safe.");
            }
        }

        private static void Hook(IntPtr self, IntPtr methodInfo)
        {
            if (Plugin.BlockOnlineUpload.Value && IsCustomSong)
            {
                Plugin.L.LogInfo("Custom song: skipping online performance upload.");
                return;
            }
            _original(self, methodInfo);
        }
    }
}
