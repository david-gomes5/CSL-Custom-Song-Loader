using System;

namespace StageTourCustomSongs.Covers
{
    /// <summary>Compresses pictures to BC1 (Unity's DXT1) with all smaller copies, in the layout Unity expects. Uses no game types.</summary>
    internal static unsafe class Bc1
    {
        /// <summary>Bytes of a square texture with a full chain of smaller copies. The size must be a power of two.</summary>
        public static int ChainLength(int size)
        {
            int total = 0;
            for (; size > 0; size >>= 1) { int blocks = Math.Max(1, size / 4); total += blocks * blocks * 8; }
            return total;
        }

        /// <param name="bgra">Square BGRA pixels, top row first. Overwritten.</param>
        public static byte[] EncodeChain(byte[] bgra, int size)
        {
            var output = new byte[ChainLength(size)];
            int at = 0;
            fixed (byte* pixels = bgra)
            fixed (byte* o = output)
            {
                for (; ; )
                {
                    at += EncodeLevel(pixels, size, o + at);
                    if (size == 1) return output;
                    Halve(pixels, size);
                    size >>= 1;
                }
            }
        }

        /// <summary>Averages 2x2 pixels in place. Every write lands at or before the pixels still to be read.</summary>
        private static void Halve(byte* p, int size)
        {
            int half = size / 2, row = size * 4;
            byte* to = p;
            for (int y = 0; y < half; y++)
            {
                byte* from = p + y * 2 * row;
                for (int x = 0; x < half; x++, from += 8)
                    for (int c = 0; c < 4; c++)
                        *to++ = (byte)((from[c] + from[c + 4] + from[c + row] + from[c + row + 4] + 2) >> 2);
            }
        }

        private static int EncodeLevel(byte* p, int size, byte* o)
        {
            int blocks = Math.Max(1, size / 4);
            byte* start = o;
            int* block = stackalloc int[48];
            for (int by = 0; by < blocks; by++)
                for (int bx = 0; bx < blocks; bx++, o += 8)
                {
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            // Unity stores the bottom row first.
                            int px = Math.Min(size - 1, bx * 4 + x), py = size - 1 - Math.Min(size - 1, by * 4 + y);
                            byte* s = p + (py * size + px) * 4;
                            int* d = block + (y * 4 + x) * 3;
                            d[0] = s[2]; d[1] = s[1]; d[2] = s[0];
                        }
                    EncodeBlock(block, o);
                }
            return (int)(o - start);
        }

        private static void EncodeBlock(int* rgb, byte* o)
        {
            float mr = 0, mg = 0, mb = 0;
            for (int i = 0; i < 48; i += 3) { mr += rgb[i]; mg += rgb[i + 1]; mb += rgb[i + 2]; }
            mr /= 16; mg /= 16; mb /= 16;

            float rr = 0, rg = 0, rb = 0, gg = 0, gb = 0, bb = 0;
            for (int i = 0; i < 48; i += 3)
            {
                float r = rgb[i] - mr, g = rgb[i + 1] - mg, b = rgb[i + 2] - mb;
                rr += r * r; rg += r * g; rb += r * b; gg += g * g; gb += g * b; bb += b * b;
            }

            // The direction in which the colours differ most. Start from the strongest channel so it can't begin at a right angle to it.
            float ax, ay, az;
            if (rr >= gg && rr >= bb) { ax = rr; ay = rg; az = rb; }
            else if (gg >= bb) { ax = rg; ay = gg; az = gb; }
            else { ax = rb; ay = gb; az = bb; }
            for (int k = 0; k < 4; k++)
            {
                float x = ax * rr + ay * rg + az * rb, y = ax * rg + ay * gg + az * gb, z = ax * rb + ay * gb + az * bb;
                float m = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
                if (m < 1e-6f) break;
                ax = x / m; ay = y / m; az = z / m;
            }
            float length = ax * ax + ay * ay + az * az;

            float min = 0, max = 0;
            if (length > 1e-6f)
            {
                min = float.MaxValue; max = float.MinValue;
                for (int i = 0; i < 48; i += 3)
                {
                    float t = ((rgb[i] - mr) * ax + (rgb[i + 1] - mg) * ay + (rgb[i + 2] - mb) * az) / length;
                    if (t < min) min = t;
                    if (t > max) max = t;
                }
                float inset = (max - min) / 16; // the ends are rarely hit exactly, so moving them in lowers the error
                min += inset; max -= inset;
            }

            int c0 = To565(mr + ax * max, mg + ay * max, mb + az * max), c1 = To565(mr + ax * min, mg + ay * min, mb + az * min);
            if (c0 < c1) (c0, c1) = (c1, c0); // the larger one first selects the mode with four colours
            uint indices = 0;
            if (c0 != c1)
            {
                int* pal = stackalloc int[12];
                Expand(c0, pal); Expand(c1, pal + 3);
                for (int c = 0; c < 3; c++) { pal[6 + c] = (2 * pal[c] + pal[3 + c]) / 3; pal[9 + c] = (pal[c] + 2 * pal[3 + c]) / 3; }
                for (int i = 0; i < 16; i++)
                {
                    int best = int.MaxValue; uint pick = 0;
                    for (uint k = 0; k < 4; k++)
                    {
                        int r = rgb[i * 3] - pal[k * 3], g = rgb[i * 3 + 1] - pal[k * 3 + 1], b = rgb[i * 3 + 2] - pal[k * 3 + 2];
                        int d = r * r + g * g + b * b;
                        if (d < best) { best = d; pick = k; }
                    }
                    indices |= pick << (i * 2);
                }
            }
            *(ushort*)o = (ushort)c0; *(ushort*)(o + 2) = (ushort)c1; *(uint*)(o + 4) = indices;
        }

        private static int To565(float r, float g, float b) =>
            (Quantise(r, 31) << 11) | (Quantise(g, 63) << 5) | Quantise(b, 31);

        private static int Quantise(float v, int max) => Math.Clamp((int)(v * max / 255f + 0.5f), 0, max);

        private static void Expand(int c, int* o)
        {
            int r = c >> 11, g = (c >> 5) & 63, b = c & 31;
            o[0] = (r << 3) | (r >> 2); o[1] = (g << 2) | (g >> 4); o[2] = (b << 3) | (b >> 2);
        }
    }
}
