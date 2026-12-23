using System;
using System.IO;
using System.Runtime.InteropServices;

namespace StageTourCustomSongs.Covers
{
    /// <summary>
    /// Decodes and scales a picture with Windows' own imaging component. Unlike Unity's decoder it can run on a
    /// background thread. Uses no game types.
    /// </summary>
    internal static unsafe class WicImage
    {
        private static readonly Guid FactoryClass = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
        private static readonly Guid FactoryInterface = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
        private static readonly Guid Bgra32 = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
        private const uint GENERIC_READ = 0x80000000;
        private const int ScaleFant = 3;

        [DllImport("ole32")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
        [DllImport("ole32")] private static extern int CoCreateInstance(in Guid cls, IntPtr outer, uint context, in Guid iid, out IntPtr result);

        [ThreadStatic] private static bool _ready;

        /// <summary>Returns size x size BGRA pixels, top row first. Throws when the file can't be read.</summary>
        public static byte[] LoadSquare(string path, int size)
        {
            IntPtr factory = IntPtr.Zero, decoder = IntPtr.Zero, frame = IntPtr.Zero, converter = IntPtr.Zero, scaler = IntPtr.Zero;
            if (!_ready) { CoInitializeEx(IntPtr.Zero, 0); _ready = true; }
            try
            {
                Check(CoCreateInstance(FactoryClass, IntPtr.Zero, 1, FactoryInterface, out factory), "factory");
                fixed (char* p = path)
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, char*, Guid*, uint, int, IntPtr*, int>)Slot(factory, 3))(factory, p, null, GENERIC_READ, 0, &decoder), "open");
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(decoder, 13))(decoder, 0, &frame), "frame");

                // Convert before scaling, because pictures with a palette can't be scaled smoothly.
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(factory, 10))(factory, &converter), "converter");
                var format = Bgra32;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, int, IntPtr, double, int, int>)Slot(converter, 8))(converter, frame, &format, 0, IntPtr.Zero, 0, 0), "convert");
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(factory, 11))(factory, &scaler), "scaler");
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, int, int>)Slot(scaler, 8))(scaler, converter, (uint)size, (uint)size, ScaleFant), "scale");

                var pixels = new byte[size * size * 4];
                fixed (byte* p = pixels)
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, byte*, int>)Slot(scaler, 7))(scaler, IntPtr.Zero, (uint)size * 4, (uint)pixels.Length, p), "read");
                return pixels;
            }
            finally
            {
                foreach (var o in new[] { scaler, converter, frame, decoder, factory })
                    if (o != IntPtr.Zero) Marshal.Release(o);
            }
        }

        private static void* Slot(IntPtr comObject, int index) => (*(void***)comObject)[index];

        private static void Check(int result, string step)
        {
            if (result < 0) throw new InvalidDataException($"Windows could not decode the picture ({step}, 0x{result:X8})");
        }
    }
}
