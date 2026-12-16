namespace Empower2Asm.Core.Verification
{
    /// <summary>
    /// One invariant an ASM Document breaks: where (the identifier of a peak, or of a Measurement), which invariant, and
    /// the values that break it.
    /// </summary>
    public sealed record BrokenInvariant(string Location, string Invariant, string Values)
    {
        public const string RetentionTimeBetweenStartAndEnd = "retention time between peak start and peak end";

        public const string PeakInsideTimeRange = "peak inside the Measurement's time range";

        public const string PointsMatchSamplingRate = "number of points matching the sampling rate";

        public const string RelativeAreaMatchesAreas = "relative peak area matching the peak areas";

        public const string RelativeHeightMatchesHeights = "relative peak height matching the peak heights";

        public override string ToString() => $"{Location}: {Invariant} ({Values})";
    }
}
