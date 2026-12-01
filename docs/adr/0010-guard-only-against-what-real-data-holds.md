# Guard only against what real data holds

The converter reads one kind of source, an Empower database, and a database can be surveyed. A check for a value that cannot be true (a negative volume, a NaN, a dilution of zero) costs code, tests and documentation, and makes the cases that do occur harder to see. Thinking of such a value is easy; finding one in a real database is what makes the check worth its cost. We decided that the converter guards only against what real data holds.

- **The rule.** A check, special case, error message or warning exists only for a case seen in real data: a survey of an Empower database, a recorded snapshot, a failed Export Run. A case nobody has seen is not handled, tested or documented. If it turns up, it fails on its own (a decimal that can't hold a value, JSON that can't hold a NaN, schema validation, an unknown unit) and is handled then, from the case itself.
- **Evidence goes in the issue.** An issue or a review that asks for a guard says that the case was seen, and how. Without that, it is closed as not planned, to be reopened when a real case turns up. Survey counts and the names of real Projects stay out of this public repository.
- **What the code needs to work** is not a guard: failing an Injection with no Detector Channel that can be written, or with a unit the converter doesn't know, is how the converter refuses to write something wrong.

## Considered Options

- Guard every value that cannot be true: rejected, because the guards multiply faster than the cases they meet, and a survey shows most of them never fire.
- No guards, relying on schema validation alone: rejected, because cases that do occur (a blank Sample Name, an Amount whose unit is not text) deserve a clear message or a deliberate mapping.

## Consequences

- A value nothing checks and nothing breaks on, such as a negative volume, would be written as Empower gives it, until a survey or a failed run shows it exists.
- A value the framework can't handle fails its Injection with the framework's own error, which names the Injection but not the field.
- Each survey of a real database also checks this decision: a case it finds is handled from then on.
