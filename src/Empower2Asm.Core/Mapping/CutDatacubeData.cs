using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using IFPEN.AllotropeConverters.AllotropeModels.Commons.Client;
using IFPEN.AllotropeConverters.AllotropeModels.Commons.Model;

namespace Empower2Asm.Core.Mapping
{
    /// <summary>
    /// Writes a data cube's values as the models package does, each list of numbers cut down to its first
    /// <see cref="KeptValues"/>: the document validated in place of the one written (ADR 0009).
    /// </summary>
    internal sealed class CutDatacubeData : JsonConverter<AsmDatacubeData>
    {
        /// <summary>How many of each data cube list's values are validated.</summary>
        public const int KeptValues = 10;

        private static readonly AsmDatacubeDataJsonConverter Written = new AsmDatacubeDataJsonConverter();

        public override AsmDatacubeData Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("Only ASM Documents being validated are written with cut data cubes.");

        public override void Write(Utf8JsonWriter writer, AsmDatacubeData value, JsonSerializerOptions options) =>
            Written.Write(writer, new AsmDatacubeData(Cut(value.DimensionsOption), Cut(value.MeasuresOption), value.PointsOption), options);

        // Unset or null, the option is passed on as it is.
        private static Option<List<List<object>>> Cut(Option<List<List<object>>> lists) =>
            lists.Value is List<List<object>> values
                ? new Option<List<List<object>>>(values.Select(Cut).ToList())
                : lists;

        // A list holding anything but numbers is validated whole: only a number is valid wherever another one is.
        private static List<object> Cut(List<object> values) =>
            values != null && values.Count > KeptValues && values.All(IsNumber)
                ? values.Take(KeptValues).ToList()
                : values!;

        private static bool IsNumber(object value) =>
            value is decimal || value is double || value is float || value is int || value is long;
    }
}
