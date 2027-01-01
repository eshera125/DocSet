#nullable enable
namespace DocSetDisplay
{
    using System;
    using System.Collections.Generic;

    public sealed class DisplayModeInfo
    {
        public uint Width { get; set; }
        public uint Height { get; set; }
        public uint BitsPerPel { get; set; }
        public uint Frequency { get; set; }

        public override string ToString()
        {
            return Width + "x" + Height + "x" + BitsPerPel + "@" + Frequency;
        }
    }

    public static class DisplayPolicy
    {
        public static void EnsureRollbackVerified(string? rollbackError)
        {
            if (!string.IsNullOrEmpty(rollbackError))
                throw new InvalidOperationException("Display rollback failed: " + rollbackError);
        }

        public static int RequiredPixels(int dip, int dpi)
        {
            if (dpi <= 0) dpi = 96;
            return (int)Math.Ceiling(dip * dpi / 96.0);
        }

        public static bool IsWorkAreaSufficient(int workWidthPx, int workHeightPx, int dpi, int requiredWidthDip, int requiredHeightDip, out int requiredWidthPx, out int requiredHeightPx)
        {
            requiredWidthPx = RequiredPixels(requiredWidthDip, dpi);
            requiredHeightPx = RequiredPixels(requiredHeightDip, dpi);
            return workWidthPx >= requiredWidthPx && workHeightPx >= requiredHeightPx;
        }

        public static List<int> RankCandidates(IList<DisplayModeInfo> modes, int requiredWidthPx, int requiredHeightPx, int leftGap, int rightGap, int topGap, int bottomGap)
        {
            List<int> fitting = new List<int>();
            List<int> other = new List<int>();
            for (int index = 0; index < modes.Count; index++)
            {
                DisplayModeInfo mode = modes[index];
                if (mode.Width < requiredWidthPx || mode.Height < requiredHeightPx) continue;
                long availableWidth = (long)mode.Width - Math.Max(0, leftGap) - Math.Max(0, rightGap);
                long availableHeight = (long)mode.Height - Math.Max(0, topGap) - Math.Max(0, bottomGap);
                if (availableWidth >= requiredWidthPx && availableHeight >= requiredHeightPx) fitting.Add(index);
                else other.Add(index);
            }
            Comparison<int> compare = delegate (int leftIndex, int rightIndex)
            {
                DisplayModeInfo a = modes[leftIndex];
                DisplayModeInfo b = modes[rightIndex];
                long areaA = (long)a.Width * a.Height;
                long areaB = (long)b.Width * b.Height;
                int order = areaA.CompareTo(areaB);
                if (order != 0) return order;
                order = a.Width.CompareTo(b.Width);
                if (order != 0) return order;
                order = a.Height.CompareTo(b.Height);
                if (order != 0) return order;
                return b.Frequency.CompareTo(a.Frequency);
            };
            fitting.Sort(compare);
            other.Sort(compare);
            fitting.AddRange(other);
            return fitting;
        }

        private static readonly int[][] StandardFallbackModes = new[]
        {
            new[] { 1920, 1080 },
            new[] { 1920, 1200 },
            new[] { 2560, 1440 },
            new[] { 2560, 1600 },
            new[] { 2880, 1800 },
            new[] { 3840, 2160 },
            new[] { 3840, 2400 },
        };

        public static List<int[]> FallbackResolutions(int requiredWidthDip, int requiredHeightDip, int dpi, int leftGap, int rightGap, int topGap, int bottomGap)
        {
            // Set-DisplayResolution does not enumerate modes itself. Try standard resolutions that
            // leave enough physical work area after gaps (taskbar) at the current DPI. The caller
            // changes one candidate at a time and verifies the real resulting work area.
            int requiredWidthPx = RequiredPixels(requiredWidthDip, dpi);
            int requiredHeightPx = RequiredPixels(requiredHeightDip, dpi);
            long gapWidth = Math.Max(0, leftGap) + Math.Max(0, rightGap);
            long gapHeight = Math.Max(0, topGap) + Math.Max(0, bottomGap);
            List<int[]> fitting = new List<int[]>();
            foreach (int[] mode in StandardFallbackModes)
            {
                if ((long)mode[0] - gapWidth < requiredWidthPx || (long)mode[1] - gapHeight < requiredHeightPx) continue;
                fitting.Add(new[] { mode[0], mode[1] });
            }
            Comparison<int[]> compare = delegate (int[] a, int[] b)
            {
                long areaA = (long)a[0] * a[1];
                long areaB = (long)b[0] * b[1];
                int order = areaA.CompareTo(areaB);
                if (order != 0) return order;
                order = a[0].CompareTo(b[0]);
                if (order != 0) return order;
                return a[1].CompareTo(b[1]);
            };
            fitting.Sort(compare);
            return fitting;
        }

        public static string? VerifyRestoredMode(DisplayModeInfo? original, DisplayModeInfo? current)
        {
            if (original == null) return "Original display mode is unknown.";
            if (current == null) return "Current display mode is unavailable.";
            if (original.Width != current.Width || original.Height != current.Height || original.BitsPerPel != current.BitsPerPel || original.Frequency != current.Frequency)
                return "Current mode " + current + " differs from original " + original + ".";
            return null;
        }

        public static string? RestoreMode(DisplayModeInfo? original, Func<int> apply, Func<DisplayModeInfo> readCurrent, IList<string> attempts)
        {
            if (attempts == null) attempts = new List<string>();
            if (original == null)
            {
                const string missing = "Restore original mode: original display mode is unknown.";
                attempts.Add(missing);
                return missing;
            }
            string prefix = "Restore original mode " + original.Width + "x" + original.Height + "x" + original.BitsPerPel + "@" + original.Frequency;
            int code;
            try
            {
                code = apply();
            }
            catch (Exception exception)
            {
                string error = prefix + ": " + exception.Message;
                attempts.Add(error);
                return error;
            }
            if (code != 0)
            {
                string error = prefix + ": ChangeDisplaySettingsEx returned " + code;
                attempts.Add(error);
                return error;
            }
            DisplayModeInfo current;
            try
            {
                current = readCurrent();
            }
            catch (Exception exception)
            {
                string error = prefix + ": cannot verify restored mode: " + exception.Message;
                attempts.Add(error);
                return error;
            }
            string? mismatch = VerifyRestoredMode(original, current);
            if (mismatch != null)
            {
                string error = prefix + ": " + mismatch;
                attempts.Add(error);
                return error;
            }
            attempts.Add(prefix + ": verified");
            return null;
        }
    }

    public sealed class DisplayStability
    {
        private string? previous;
        private int stableSamples;

        public bool Observe(uint width, uint height, int dpi, int left, int top, int right, int bottom, uint targetWidth, uint targetHeight, int requiredWidthDip, int requiredHeightDip)
        {
            string key = width + "," + height + "," + dpi + "," + left + "," + top + "," + right + "," + bottom;
            if (width == targetWidth && height == targetHeight &&
                DisplayPolicy.IsWorkAreaSufficient(right - left, bottom - top, dpi, requiredWidthDip, requiredHeightDip, out _, out _))
                stableSamples = key == previous ? stableSamples + 1 : 1;
            else
                stableSamples = 0;
            previous = key;
            return stableSamples >= 3;
        }
    }
}
#nullable restore
