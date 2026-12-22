using System;

namespace StageTourCustomSongs.Audio
{
    /// <summary>
    /// Lowers only the moments that are too loud, so a mix keeps its volume. Turning the whole mix down for a few
    /// peaks made the drums quieter than the other instruments.
    /// </summary>
    public static class PeakLimiter
    {
        /// <summary>Limits interleaved stereo samples in place. Returns false if nothing was over the ceiling.</summary>
        public static bool Apply(float[] stereo, int rate, float ceiling = 0.99f)
        {
            int frames = stereo.Length / 2;
            var gain = new float[frames];
            bool over = false;
            for (int i = 0; i < frames; i++)
            {
                float peak = Math.Max(Math.Abs(stereo[i * 2]), Math.Abs(stereo[i * 2 + 1]));
                gain[i] = peak > ceiling ? ceiling / peak : 1f;
                over |= peak > ceiling;
            }
            if (!over) return false;

            // Lowest gain within the window around each frame, then the average of those. Every value averaged for a
            // frame covers that frame, so the result is smooth and never too high.
            int w = Math.Max(1, rate * 15 / 1000);
            var lowest = new float[frames];
            var queue = new int[frames];
            int head = 0, tail = 0, next = 0;
            for (int i = 0; i < frames; i++)
            {
                for (; next < frames && next <= i + w; next++)
                {
                    while (tail > head && gain[queue[tail - 1]] >= gain[next]) tail--;
                    queue[tail++] = next;
                }
                while (queue[head] < i - w) head++;
                lowest[i] = gain[queue[head]];
            }

            double sum = 0;
            int from = 0, to = 0; // the window is [from, to)
            for (int i = 0; i < frames; i++)
            {
                while (to < frames && to <= i + w) sum += lowest[to++];
                while (from < i - w) sum -= lowest[from++];
                float g = Math.Min((float)(sum / (to - from)), gain[i]);
                stereo[i * 2] *= g;
                stereo[i * 2 + 1] *= g;
            }
            return true;
        }
    }
}
