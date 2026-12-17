using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Empower2Asm.Core.Source;
using Empower2Asm.Core.Validation;

namespace Empower2Asm.Core.Exporting
{
    /// <summary>
    /// What a <see cref="WorkerSession"/> and the <see cref="WorkerHost"/> it talks to send each other: one JSON object
    /// per line. A request names its operation (<c>list</c>, <c>find</c>, <c>export</c>); a response is any number of
    /// <c>warning</c> lines, then one line with the answer or <c>failure</c> (the failure as the log describes it) or
    /// <c>invalid</c> (the schema errors of an ASM Document that isn't valid). Every text is escaped to ASCII.
    /// </summary>
    internal static class WorkerProtocol
    {
        public static string List() => Line(writer => writer.WriteString("op", "list"));

        public static string Find(string project, InjectionQuery query) => Line(writer =>
        {
            writer.WriteString("op", "find");
            writer.WriteString("project", project);
            writer.WritePropertyName("query");
            WriteQuery(writer, query);
        });

        public static string Export(InjectionKey key) => Line(writer =>
        {
            writer.WriteString("op", "export");
            writer.WritePropertyName("key");
            WriteKey(writer, key);
        });

        public static string Warning(string warning) => Line(writer => writer.WriteString("warning", warning));

        public static string Projects(IReadOnlyList<string> projects) => Line(writer =>
        {
            writer.WriteStartArray("projects");
            projects.ToList().ForEach(writer.WriteStringValue);
            writer.WriteEndArray();
        });

        public static string Keys(IReadOnlyList<InjectionKey> keys) => Line(writer =>
        {
            writer.WriteStartArray("keys");
            keys.ToList().ForEach(key => WriteKey(writer, key));
            writer.WriteEndArray();
        });

        public static string Document(ExportedDocument document) => Line(writer =>
        {
            writer.WriteString("path", document.Path);
            writer.WriteBoolean("unchanged", document.Unchanged);
        });

        public static ExportedDocument ReadDocument(JsonElement response) =>
            new ExportedDocument(response.GetProperty("path").GetString()!, response.GetProperty("unchanged").GetBoolean());

        public static string Failure(Exception e) => e is InvalidAsmDocumentException invalid
            ? Line(writer =>
            {
                writer.WriteStartObject("invalid");
                writer.WriteString("release", invalid.Release);
                writer.WriteStartArray("errors");
                foreach (var error in invalid.Errors)
                {
                    writer.WriteStartObject();
                    writer.WriteString("location", error.Location);
                    writer.WriteString("keyword", error.Keyword);
                    writer.WriteString("message", error.Message);
                    writer.WriteString("schemaPath", error.SchemaPath);
                    writer.WriteBoolean("onLikeliestBranch", error.OnLikeliestBranch);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            })
            : Line(writer => writer.WriteString("failure", Exporter.Describe(e)));

        /// <summary>The exception a <c>failure</c> or <c>invalid</c> response stands for, or null for an answer.</summary>
        public static Exception? FailureOf(JsonElement response)
        {
            if (response.TryGetProperty("failure", out var failure))
            {
                return new WorkerFailureException(failure.GetString() ?? "");
            }

            if (response.TryGetProperty("invalid", out var invalid))
            {
                var errors = invalid.GetProperty("errors").EnumerateArray()
                    .Select(e => new SchemaError(
                        e.GetProperty("location").GetString()!,
                        e.GetProperty("keyword").GetString()!,
                        e.GetProperty("message").GetString()!,
                        e.GetProperty("schemaPath").GetString()!,
                        e.GetProperty("onLikeliestBranch").GetBoolean()))
                    .ToList();
                return new InvalidAsmDocumentException(invalid.GetProperty("release").GetString()!, errors);
            }

            return null;
        }

        public static InjectionKey ReadKey(JsonElement key) =>
            new InjectionKey(key.GetProperty("database").GetString()!, key.GetProperty("project").GetString()!, key.GetProperty("id").GetInt32());

        public static InjectionQuery ReadQuery(JsonElement query)
        {
            switch (query.GetProperty("kind").GetString())
            {
                case "window":
                    return new InjectionQuery.AcquisitionWindow(Instant(query.GetProperty("from")), Instant(query.GetProperty("to")));
                case "injections":
                    return new InjectionQuery.Injections(query.GetProperty("ids").EnumerateArray().Select(id => id.GetInt32()).ToList());
                case "sampleSet":
                    return new InjectionQuery.SampleSet(query.GetProperty("id").GetInt32());
                case "resultSet":
                    return new InjectionQuery.ResultSet(query.GetProperty("id").GetInt32());
                default:
                    throw new NotSupportedException($"Unknown query {query}.");
            }
        }

        private static void WriteQuery(Utf8JsonWriter writer, InjectionQuery query)
        {
            writer.WriteStartObject();
            switch (query)
            {
                case InjectionQuery.AcquisitionWindow window:
                    writer.WriteString("kind", "window");
                    writer.WriteString("from", window.From.ToString("O", CultureInfo.InvariantCulture));
                    writer.WriteString("to", window.To.ToString("O", CultureInfo.InvariantCulture));
                    break;
                case InjectionQuery.Injections injections:
                    writer.WriteString("kind", "injections");
                    writer.WriteStartArray("ids");
                    injections.InjectionIds.ToList().ForEach(writer.WriteNumberValue);
                    writer.WriteEndArray();
                    break;
                case InjectionQuery.SampleSet set:
                    writer.WriteString("kind", "sampleSet");
                    writer.WriteNumber("id", set.SampleSetId);
                    break;
                case InjectionQuery.ResultSet set:
                    writer.WriteString("kind", "resultSet");
                    writer.WriteNumber("id", set.ResultSetId);
                    break;
                default:
                    throw new NotSupportedException($"Unknown query {query}.");
            }

            writer.WriteEndObject();
        }

        private static void WriteKey(Utf8JsonWriter writer, InjectionKey key)
        {
            writer.WriteStartObject();
            writer.WriteString("database", key.Database);
            writer.WriteString("project", key.Project);
            writer.WriteNumber("id", key.InjectionId);
            writer.WriteEndObject();
        }

        private static DateTimeOffset Instant(JsonElement value) =>
            DateTimeOffset.ParseExact(value.GetString()!, "O", CultureInfo.InvariantCulture);

        private static string Line(Action<Utf8JsonWriter> write)
        {
            using var buffer = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }

            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }
    }

    /// <summary>A failure a worker reported, with the message the log gives it.</summary>
    public sealed class WorkerFailureException : Exception
    {
        /// <summary>A failure described as the worker logged it.</summary>
        public WorkerFailureException(string message)
            : base(message)
        {
        }
    }
}
