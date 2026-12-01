# Schema validation checks each data cube's first values

Every ASM Document is validated against the liquid chromatography schema before it is written, and an invalid one fails its Injection. What is validated is a copy of the document in which each data cube's lists of values (a chromatogram's times and signal, a PDA Channel's spectra) hold only their first 10 values; everything else, the cubes' structure included, is the document as written.

Validating whole documents is too slow and too large for an unattended 32-bit run. With JsonSchema.Net, a 60-minute Injection with six 2D Channels at 80 points per second (117 million characters of JSON) took about 165 s to validate, every time, and listing its errors ran out of memory. A 30-minute PDA Channel's spectra alone hold some 16 million values (ADR 0005). The copy validates in a tenth of a second.

It accepts and rejects the same documents. In REC/2026/09, the schema asks nothing of a data cube's values but to be numbers (or null among measures): no count, no range, no uniqueness. Which values a cube holds, in which units and over which axes, is said by its `cube-structure`, which is validated in full. Every value the mapper writes in a data cube is a number by construction (a `decimal`, or a `double` converted from one, neither of which can hold a NaN or an infinity), and a list holding anything else is validated whole.

## Considered Options

- Validate the whole document: rejected for its cost, which would multiply a nightly run's duration for no document it could reject.
- Validate the whole document only below a size: rejected, as the large documents would be checked differently from the small ones for no gain.

## Consequences

- A Core test reads the built-in schema and fails if a data cube's values are constrained further. A later schema release that adds such a constraint (a count, a range) needs this decision reconsidered before it is built in.
- A value written somewhere else than in a data cube is validated, however long its list.
