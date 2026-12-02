# Core refuses invalid values; sites decide among valid ones

ASM Documents feed a database that other people query and trust. A value that cannot be true of any sample, such as a blank Sample Identifier, would put garbage in that database, whichever site runs the converter. Keeping it out is the responsibility of this project, not of each site. Core therefore checks the values it writes, whether they come from Empower or from a Site Extension, and an Injection holding an invalid value fails instead of being written; the run continues and exits non-zero, as for any other failed Injection. Which invalid values get a check is decided by ADR 0010: those real data holds, and those a Site Extension rule's contract rules out.

What stays with the site (ADR 0002) is the choice among values that are all valid: whether the LIMS's Dilution Factor replaces Empower's, which name a compound goes by, whether a disagreement deserves a warning. Core writes those as given, without reformatting them (no trimming), and leaves out an optional value that is blank, since a blank optional value means "none".

## Considered Options

- Write whatever Empower and the Site Extension give, and leave validation to each site: rejected, because every site would have to rediscover the same checks, and a site that forgot one would still put garbage in its database.
- Check only Site Extension values and trust Empower's: rejected, because the database cannot tell where a bad value came from.

## Consequences

- An Injection with a blank Sample Name fails under the default Sample Resolver; it is converted once the Sample Name is fixed in Empower.
- A value Core checks has its validity rule stated in its glossary entry.
