using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using IFPEN.AllotropeConverters.AllotropeModels.Commons.Model;

namespace Empower2Asm.Core.Mapping
{
    /// <summary>
    /// Writes a chromatogram's times and values as the decimals they were scaled to in ASM units (<see cref="AsmNumbers"/>),
    /// as the other data cubes' values are written, rather than as the models package formats a double: it would write a
    /// value below 1e-4 in exponent notation (<c>-5.960464E-05</c>, a baseline value, for <c>-0.00005960464</c>).
    /// It writes each list's first values only, when asked to: the document validated in place of the one written (ADR 0009).
    /// </summary>
    internal sealed class DecimalChromatogramData : JsonConverter<ChromatogramData>
    {
        private static readonly ChromatogramDataJsonConverter Package = new ChromatogramDataJsonConverter();

        private readonly int _keptValues;

        /// <param name="keptValues">How many of each list's values are written.</param>
        public DecimalChromatogramData(int keptValues = int.MaxValue) => _keptValues = keptValues;

        public override ChromatogramData Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Package.Read(ref reader, typeToConvert, options);

        public override void Write(Utf8JsonWriter writer, ChromatogramData value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            Write(writer, "dimensions", value.Dimensions);
            Write(writer, "measures", value.Measures);
            writer.WriteEndObject();
        }

        private void Write(Utf8JsonWriter writer, string name, List<List<double>> lists)
        {
            writer.WritePropertyName(name);
            writer.WriteStartArray();
            foreach (var values in lists)
            {
                writer.WriteStartArray();
                foreach (var value in values.Take(_keptValues))
                {
                    writer.WriteNumberValue(AsmNumbers.Decimal(value));
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        }
    }
}
