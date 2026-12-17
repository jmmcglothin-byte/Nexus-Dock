namespace SpectraDock.Services
{
    /// <summary>Checks a SignalRGB frame before its LED counts are trusted. Any program on this PC can send one.</summary>
    internal static class RgbFrame
    {
        /// <summary>True when the colors promised by the header are present and every zone the dock reads
        /// (edge, then the fixed underglow and ring LEDs, then glass) stays inside the frame buffer.</summary>
        public static bool Fits(byte[] b, int fixedLeds, int maxLeds)
        {
            if (b.Length < 5) return false;
            if (b[3] < 2 || b.Length < 9)
                return b.Length >= 5 + b[4] * 3 && b[4] <= maxLeds;
            int glass = b[7] * b[8];
            return b[5] + b[6] == fixedLeds && b[4] + fixedLeds + glass <= maxLeds &&
                b.Length >= 9 + (b[4] + fixedLeds + glass) * 3;
        }
    }
}
