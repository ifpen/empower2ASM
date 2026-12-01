namespace Empower2Asm.Core.Mapping
{
    /// <summary>How the values Empower stores as floats are written in ASM units.</summary>
    internal static class AsmNumbers
    {
        /// <summary>
        /// A float times a unit factor, in decimal, so that neither float noise nor .NET Framework's 17-digit doubles show
        /// in the output: 0.0083333f min is written 0.499998 s. Dividing by 1.000…0 drops the trailing zeros.
        /// </summary>
        public static decimal Scaled(float value, decimal factor) =>
            (decimal)value * factor / 1.0000000000000000000000000000m;

        /// <summary>
        /// The decimal a double held for one was converted from, trailing zeros dropped: .NET Framework converts a double
        /// to its 15 first significant digits. That is exact for a chromatogram's <see cref="Scaled"/> values, a float's 7
        /// digits times a detector's or a time's factor (1000, 60, 0.001), but not for every factor: a pressure in psi
        /// scales to up to 16 digits, which is why Diagnostic Traces are held as decimals, never as doubles.
        /// </summary>
        public static decimal Decimal(double value) =>
            (decimal)value / 1.0000000000000000000000000000m;
    }
}
