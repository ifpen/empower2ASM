# ASM schema

`REC/2026/09/liquid-chromatography.tabular.embed.schema.json` is the Allotrope Foundation's REC/2026/09 liquid chromatography schema, with every referenced schema embedded. It is built into `Empower2Asm.Core.dll`, which validates each ASM Document against it before writing it.

It is copied unchanged from the [ASM repository](https://gitlab.com/allotrope-public/asm):

- Path: `json-schemas/adm/liquid-chromatography/REC/2026/09/liquid-chromatography.tabular.embed.schema.json`
- Commit: `cc271e34e145fa5b459b17c9aab7c9709971dfcb`
- SHA-256: `f7186cfc10f52a03e8e53252c546798cc00c6529aa29be3255eda3db15707b5f`

A Core test checks that the built-in schema still has this SHA-256. Replacing the schema means copying the new release's file unchanged, comparing its SHA-256 with upstream's, and updating this note.

The ASM schemas are © Allotrope Foundation and keep Allotrope's licence, not this repository's CeCILL 2.1: depending on use, [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/), [CC BY-ND 4.0](https://creativecommons.org/licenses/by-nd/4.0/) or the Allotrope Commercial License, as set out in the ASM repository's [LICENSE.md](https://gitlab.com/allotrope-public/asm/-/blob/main/LICENSE.md).
