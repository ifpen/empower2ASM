# Guard only against what real data holds

The converter reads one kind of source, an Empower database, and a database can be surveyed. A check for a value that cannot be true (a negative volume, a NaN, a dilution of zero) costs code, tests and documentation, and makes the cases that do occur harder to see. Thinking of such a value is easy; finding one in a real database is what makes the check worth its cost. We decided that the converter guards only against what real data holds, and that a survey, not a guard, is what finds the cases nothing else would.

- **The rule.** A check, special case, error message or warning exists only for a case seen in real data: a survey of an Empower database, a recorded snapshot, a failed Export Run. A case nobody has seen is not handled, tested or documented. If it is noisy, it fails on its own when it turns up (a decimal that can't hold a value, JSON that can't hold a NaN, schema validation, an unknown unit) and is handled then, from the case itself. If it is silent, a value the schema accepts and nothing breaks on, it is written as Empower gives it, and only a survey finds it.
- **A new database is surveyed first.** Putting the converter to work on an Empower database it has not read before includes surveying that database, so that its silent cases are known before its first Export Run. A survey looks at the values the converter writes without a check: the Injection Volume, each Channel's sampling rate, each Result's Empower dilution, the units of Amounts. A case it finds is handled from then on.
- **Evidence goes in the issue.** An issue or a review that asks for a guard says that the case was seen, and how. Without that, it is closed as not planned, to be reopened when a real case turns up. Survey counts and the names of real Projects stay out of this public repository.
- **What the code needs to work, and the contract of a Site Extension rule, are not guards.** Failing an Injection with no Detector Channel that can be written, or with a unit the converter doesn't know, is how the converter refuses to write something wrong. A Site Extension rule is code a site writes, which no survey of Empower reads: what its glossary entry states about its answer (a Sample Identifier is never blank, a Dilution Factor is positive) is checked and tested whether or not a violation has been seen.

## Considered Options

- Guard every value that cannot be true: rejected, because the guards multiply faster than the cases they meet, and a survey shows most of them never fire.
- Guard every value whose absence would write a wrong value the schema accepts: rejected, because that is nearly every number in the document. A wrong value from Empower is the same in the ASM Document as in Empower, and is fixed in Empower (ADR 0006); a survey finds it.
- No guards, relying on schema validation alone: rejected, because cases that do occur (a blank Sample Name, an Amount whose unit is not text) deserve a clear message or a deliberate mapping.

## Consequences

- A silent value from Empower that no survey has found, such as a negative volume, would be written as Empower gives it, until a survey finds it.
- A database the converter reads without a survey has no such protection: its silent cases are only found by whoever reads its ASM Documents.
- A value the framework can't handle fails its Injection with the framework's own error, which names the Injection but not the field.
- Each survey of a real database also checks this decision: a case it finds is handled from then on.
