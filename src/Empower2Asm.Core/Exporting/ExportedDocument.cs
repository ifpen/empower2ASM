namespace Empower2Asm.Core.Exporting
{
    /// <summary>An Injection's ASM Document, as an Export Run left it.</summary>
    /// <param name="Path">Where the document is.</param>
    /// <param name="Unchanged">
    /// True when the Injection is unchanged since the document was written, which was then neither read again nor
    /// written (ADR 0013).
    /// </param>
    public sealed record ExportedDocument(string Path, bool Unchanged);
}
