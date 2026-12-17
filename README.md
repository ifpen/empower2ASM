# Empower2ASM

Converts HPLC data held in Waters Empower into [Allotrope Simple Model (ASM)][asm] documents, following the liquid chromatography schema REC/2026/09. One ASM document is produced per injection. The tool only reads from Empower and never changes anything there.

A project from [IFP Energies nouvelles][ifpen], a sibling of [GC2ASM][gc2asm].

**Status:** pre-release. `export` converts Injections unattended, from the command line, with the default rules described below.

## What it converts

- **Channels:** UV/Vis absorbance, PDA (full spectra), evaporative light scattering and refractive index Channels, each as a Measurement; pressure, flow rate and solvent composition as Diagnostic Traces.
- **Results:** every Result of each Channel, superseded ones included, with its Peaks, the Amounts Empower calculated (see [Getting the most out of the conversion](#getting-the-most-out-of-the-conversion)), and their Concentrations when the Amount is a mass or an amount of substance (see [Warnings](#warnings)). A Group's area, height and their percentages are calculated results citing its Peaks, never a peak ([ADR 0011](docs/adr/0011-a-group-is-written-as-calculated-data-citing-its-peaks.md)). Custom information gives each Result's calibration (`calibration identifier`), Empower's own dilution when a Sample Resolver's Dilution Factor replaces it with another (`vendor dilution factor`), and flags the Results that are superseded (`superseded`) and the Peaks integrated by hand (`manually integrated`), each flag written only when true.
- **Tested with** Empower 3 Feature Release 5 Service Release 4 (build 3471). The machine running the converter needs an Empower client installed.
- **Default rules:** `export` writes the Sample Name as Sample Identifier, each Result's own Empower dilution and Empower's peak names. [Site Extensions](#site-extensions) can change these from code today, and from `export` next.
- **Nothing written wrong:** a value the converter can't interpret, such as an unknown unit, fails its Injection instead of being written. Ongoing work is tracked in the [issues](https://github.com/ifpen/empower2ASM/issues).

## Getting the most out of the conversion

The converter writes what Empower holds, as Empower holds it. How the data is entered in Empower decides how much of it the ASM documents carry:

- **Type each component's units in the processing method.** An Amount with a unit is written as a calculated result, with its Concentration when the unit is a mass or an amount of substance (`µg`, `nmol`, …). An Amount whose processing method has no unit for it is written in its peak's custom information, as a number without a unit, with no warning ([ADR 0006](docs/adr/0006-calculated-data-never-carries-a-false-unit.md)).

## Building

Everything targets .NET Framework 4.8, 32-bit (x86), because the Waters Empower Toolkit is a 32-bit COM library (see [ADR 0001](docs/adr/0001-csharp-net-framework-x86.md)). You need the .NET SDK 8 or later on Windows.

The repository is split in two:

- **Core and its tests** build anywhere, with no Empower installation:

  ```powershell
  dotnet test Empower2Asm.Core.slnf
  ```

- **The full solution** (Core, the Empower adapter, and the CLI) needs the Empower Toolkit's interop assembly, `Interop.MillenniumToolkit.dll`. The Toolkit is commercial software: it is never committed to this repository or shipped with it. Point the build at your local copy, by creating `local.props` at the repository root (it is git-ignored):

  ```xml
  <Project>
    <PropertyGroup>
      <EmpowerToolkitInteropDir>C:\path\to\folder\containing\the\interop</EmpowerToolkitInteropDir>
    </PropertyGroup>
  </Project>
  ```

  or by setting the `EMPOWER_TOOLKIT_INTEROP_DIR` environment variable. Then:

  ```powershell
  dotnet build Empower2Asm.sln
  ```

Running against Empower also needs an Empower client installed on the machine and access to an Empower database.

## Reading Empower

Every command that reads Empower logs in with a generic credential from Windows Credential Manager, never with a password on the command line, in a file or in an environment variable. A credential belongs to one Windows account: log in as the Windows account that will run the converter and create it once, with a dedicated read-only Empower account (`cmdkey` prompts for the password):

```powershell
cmdkey /generic:empower2asm /user:<empower user> /pass
```

Every command takes:

| Option | Meaning |
| --- | --- |
| `--database <name>` | The Empower database (Oracle service), e.g. `MYDB.world`. Default: the local service, except for `export`, which requires it. |
| `--credential <target>` | The Windows Credential Manager entry holding the Empower user. Default: `empower2asm`. |

A missing credential fails the command with exit code `1` and a message saying how to create it.

Besides `export`, these commands help investigate what a database holds:

```powershell
empower2asm projects --database MYDB.world                                             # Projects visible to the user: checks the login
empower2asm injections --project "My Project" --since 2026-01-01 --database MYDB.world   # Injections since a day on Empower's clock, with Channel and Result counts
empower2asm inspect --project "My Project" --injection 2443 --database MYDB.world        # every Empower field of one Injection
empower2asm record --project "My Project" --sample-set 2343 --database MYDB.world        # one snapshot per Injection, in ./snapshots
```

`record` selects Injections with `--injections 1,2`, `--sample-set <id>`, `--result-set <id>` or `--from <boundary> --to <boundary>` (as for `export`). `--start`/`--end` keep only part of each Injection (minutes; PDA spectra are always recorded and large, so use them for fixtures), and `--anonymise` strips names for use as test fixtures. Snapshots of real data stay out of this repository: `snapshots/` is git-ignored, and only small anonymised fixtures are committed.

## Site Extensions

Sites differ in what they put in Empower: one encodes a request number and a dilution in the Sample Name, another names the same compound differently from one processing method to the next. The converter carries no site's conventions. Instead, each such rule is a seam with a default that uses Empower's data unchanged, and a site replaces the defaults with its own **Site Extension**: kept outside the converter, usually in the site's private repository (see [ADR 0002](docs/adr/0002-sample-resolution-as-site-plugin.md)). Today a library user passes it in code, as below. `export` applies the defaults until it can call a Site Extension served as a web service, shared by every converter ([ADR 0004](docs/adr/0004-site-extension-api-shared-across-converters.md), [#35](https://github.com/ifpen/empower2ASM/issues/35)).

Seams:

- **Sample Resolver** (see [The Sample Resolver](#the-sample-resolver)): turns an Injection into its Sample Identifier, and optionally its Dilution Factor, for example by asking a LIMS.
- **Peak naming**, planned ([#30](https://github.com/ifpen/empower2ASM/issues/30)): gives each peak a standard name; Empower's own name is kept in the peak's custom information.

Whatever a Site Extension returns is written as given: the converter has no policy of its own about which value wins. It does refuse a blank Sample Identifier, whether it comes from Empower or from a Site Extension: such an Injection fails instead of being written (see [ADR 0003](docs/adr/0003-core-refuses-invalid-values.md)).

## Writing a Site Extension

A Site Extension is a .NET Framework 4.8 class library referencing `Empower2Asm.Core`. It builds a `SiteExtension` (namespace `Empower2Asm.Core.Sites`) and sets only the rules the site needs; the others keep their default. [`samples/ExampleSiteExtension`](samples/ExampleSiteExtension) is a complete, tested example with a made-up convention: Sample Names typed as `"<lot> - <name>"`, looked up in a register of samples.

### The Sample Resolver

Implement `ISampleResolver`. It receives the whole Injection and returns a `SampleInformation`:

| Value | Written as | When missing or blank |
| --- | --- | --- |
| `SampleIdentifier` (required) | `sample identifier` | the Injection fails |
| `WrittenName` | `written name` | none is written, not even the Sample Name |
| `BatchIdentifier` | `batch identifier` | none is written |
| `DilutionFactor` | the `dilution factor` of every Processed Data, replacing Empower's, with data source the injection identifier and feature `sample resolver`; a Result whose own Empower dilution differs keeps it as `vendor dilution factor` in its custom information | each Result keeps its own Empower dilution |

```csharp
public sealed class LotResolver : ISampleResolver
{
    private readonly ISampleResolver _fallback = new SampleNameResolver();
    private readonly MyLimsClient _lims;

    public LotResolver(MyLimsClient lims) => _lims = lims;

    public SampleInformation Resolve(Injection injection)
    {
        if (!MyConvention.TryParse(injection.SampleName, out var lot, out var name))
        {
            return _fallback.Resolve(injection); // blanks, standards, typos: the Sample Name unchanged
        }

        var sample = _lims.FindByLot(lot); // throws when the LIMS is unavailable: the Injection fails
        return new SampleInformation(sample.Id)
        {
            WrittenName = name,
            BatchIdentifier = lot,
            DilutionFactor = sample.Dilution, // null keeps Empower's
        };
    }
}
```

Then pass it to the converter:

```csharp
var siteExtension = new SiteExtension { SampleResolver = new LotResolver(lims) };
var document = InjectionMapper.Map(injection, siteExtension);
```

### Rules every Site Extension follows

- **Written as given.** What a rule returns is written without reformatting (no trimming) and without falling back on Empower's value. Choosing between Empower's value and the site's own is the rule's job: in the example, falling back to the Sample Name.
- **A blank Sample Identifier fails the Injection** instead of being written ([ADR 0003](docs/adr/0003-core-refuses-invalid-values.md)). The default Sample Resolver therefore fails an Injection with a blank Sample Name. A Dilution Factor is a positive number.
- **Throwing fails the Injection.** Throw when the sample can't be resolved now, for example because the LIMS is unavailable. The converter fails that Injection only, with an `InvalidOperationException` naming it and the rule's exception as inner exception. An unattended export carries on and exits non-zero, and a later export covering that Injection converts it.
- **Thread-safe and synchronous.** Several Injections may be mapped at once, so a rule may be called concurrently from several threads. It blocks until it has its answer.
- **Test it on recorded snapshots.** Test the rule directly, then once through `InjectionMapper.Map`, as the example does. On .NET Framework 4.8, declaring your own C# `record` needs an `IsExternalInit` polyfill in your assembly; plain classes don't.

## Exporting

`export` writes one ASM Document per selected Injection, to `<output>/<Project>/<InjectionId>.json` (a sub-Project `Parent\Child` in `<output>/Parent/Child/`), and is meant to run unattended. Each document is checked against the liquid chromatography schema before it is written (see [Schema validation](#schema-validation)). It applies the default rules: the Sample Name as Sample Identifier, each Result's own Empower dilution, Empower's peak names. Connecting a Site Extension to `export` is [#35](https://github.com/ifpen/empower2ASM/issues/35).

```powershell
empower2asm export --all-projects --from -7d --to 0d --output D:\asm --database MYDB.world --sessions 8
```

| Option | Meaning |
| --- | --- |
| `--project <name>` (repeatable) or `--all-projects` | The Projects to export. Exactly one of the two. |
| `--from <boundary> --to <boundary>` | The Acquisition Window, start included, end excluded: the Injections acquired between two instants. A boundary is an ISO 8601 date-time with its UTC offset, `yyyy-MM-ddTHH:mm[:ss[.fffffff]]` followed by `+01:00` or `Z` (as `Get-Date -Format o` writes it), or a day offset: `0d` is midnight today, `-7d` midnight seven days ago, in the machine's time zone. See [Dates and time zones](#dates-and-time-zones). |
| `--injections 1,2` / `--sample-set <id>` / `--result-set <id>` | Other selections, instead of a window. They need a single `--project`, since their IDs belong to one Project. |
| `--output <folder>` | Required. Existing documents are overwritten: a document is written to a temporary file and then renamed, so readers never see a half-written one. Overlapping Export Runs can write the same document: the last one to finish wins. A document a reader holds open is replaced once the reader is done, within a few seconds, or the Injection fails. `<output>/state/` records what each document was written from (see [Exporting again](#exporting)). |
| `--database <name>` | Required. The Empower database (Oracle service), as for [every command](#reading-empower). The injection identifier names the database by it, in upper case. |
| `--credential <target>` | The Empower login, as for [every command](#reading-empower). |
| `--log <file>` | Appends the log to this file instead of a new file per Export Run in `<output>/logs/`. Schema errors are appended beside it (see [Schema validation](#schema-validation)). |
| `--sessions <n>` | How many Empower sessions work at once, default `1`. Each is a process of its own, logged in to Empower while the Export Run lasts. Each session selects one Project or exports one Injection at a time, and keeps to one Project as long as it has work there ([ADR 0012](docs/adr/0012-an-export-run-works-through-sessions-one-process-each.md)). |

**Failures.** An Injection that fails (Empower error, unknown unit, invalid value, see [Invalid values](#invalid-values), a date whose time zone can't be read, see [Dates and time zones](#dates-and-time-zones), a document not valid against the schema, see [Schema validation](#schema-validation)) or a Project that fails (login, search, a `--project` that names no Project) is logged and skipped, and the Export Run carries on. Every line of the log is timestamped: one line per Injection (`OK` with the document written, `unchanged` with the document left as it is, or `FAILED` with the reason, and how long it took), the mapper's warnings, and a final summary. With several sessions, the lines of the Projects they work on come interleaved, each naming its Injection.

**Exporting again.** A consumer recognises an Injection by its injection identifier, `<database>/<Project>/<InjectionId>`, also written as the `ASM file identifier`: a document with the same identifier but other content replaces the earlier one. Empower gives no name of its own for the database, so the identifier names it by `--database`, in upper case: `mydb.world` and `MYDB.world` give one identifier. Every Export Run feeding one consumer reaches the database through the same Oracle service name (`MYDB` and `MYDB.world` are two names). The identifier spells the Project as Empower does, however `--project` was typed. Exported again by the same converter, from any machine, the same Injection is written as the same bytes (the machine's time zone plays no part, see [Dates and time zones](#dates-and-time-zones)). Its document changes when Empower's data for it change, such as a new Result after reprocessing, and when the converter changes: `ASM converter version` gives its version and commit. An Injection already exported to the output, and unchanged since in Empower and in the converter, is neither read again nor written: its acquired data, the costliest part to read, isn't fetched, and its log line says `unchanged` ([ADR 0013](docs/adr/0013-an-unchanged-injection-is-not-exported-again.md)). So a daily Export Run over the last seven days reads in full only the Injections acquired or reprocessed since the day before. Deleting `<output>/state/` writes every selected Injection again.

**Exit code.** `0` everything selected was converted, including when nothing was selected; `1` at least one Injection or Project failed, the login failed, or the credential is missing; `2` the command line is wrong.

### Invalid values

An Injection whose Sample Identifier is blank, whether it comes from Empower or from a Site Extension, fails with a log line saying so ([ADR 0003](docs/adr/0003-core-refuses-invalid-values.md)). So does an Injection with an Amount whose unit is not text, as a corrupted processing method stores: the log line names the Result and the peak, and the processing method's units are typed again in Empower before reprocessing. A Superseded Result with such a unit doesn't fail: its Amount is written without a unit ([ADR 0006](docs/adr/0006-calculated-data-never-carries-a-false-unit.md)).

An injection volume of zero is valid: it is a run that injects nothing, such as a system or test run (a dwell-volume test, a shutdown run). Such an Injection is converted like any other, with an injection volume of 0 mm³.

### Schema validation

Every ASM Document is checked against the Allotrope liquid chromatography schema REC/2026/09, built into the converter, before it is written. Each data cube is checked with its first 10 values, its structure in full: the schema asks each value to be a number, which every value written is ([ADR 0009](docs/adr/0009-schema-validation-checks-each-data-cubes-first-values.md)). A document that isn't valid is not written: its Injection fails, with a log line naming up to three places in the document where it fails, and how many errors were found.

```
DB/Project/101 FAILED: not valid against the liquid chromatography schema REC/2026/09 at …/measurement document/0/chromatogram data cube/cube-structure/measures/0/unit (14 errors, all in D:\asm\logs\2026-11-30_020000.schema-errors.txt) (1.2 s)
```

`…/` stands for the path to the Measurements, `/liquid chromatography aggregate document/liquid chromatography document/0/measurement aggregate document/`. Every error is appended to a file beside the log, named after it with `.schema-errors.txt` for extension: one block per Injection, one line per error, with its place in the document, the schema keyword that failed, its message and its place in the schema. Where the schema offers alternatives, such as one per detector, the errors of the alternative the document most probably meant come first, then those of the others.

### Checking documents against their chromatogram

`verify` checks ASM Documents already written, each against itself, and needs no Empower login. A document valid against the schema can still pair a peak list with the wrong time base or Channel; `verify` checks the arithmetic a chromatogram and its own peak list satisfy, per Measurement and peak:

- each peak's retention time is between its start and its end, and all three are within the Measurement's time range;
- the number of points matches the sampling rate over that range, allowing for Empower's rounding of times;
- within a Processed Data, each peak's area over its relative area, and its height over its relative height, is the same for every peak.

```powershell
empower2asm verify --in D:\asm
```

It reads every `*.json` under the folder and prints one line per broken invariant, naming the document, the peak or Measurement, the invariant and its values. It never changes a document, and exits with `0` when nothing is broken, `1` otherwise. `export` doesn't run it.

### Dates and time zones

Empower gives every date as its own wall-clock time, followed by the abbreviation of that time's zone: `1/17/2026 8:19:28 AM CET`, whatever the zone of the machine reading it. The abbreviation is the zone as it was at that time: an Injection acquired in Paris in late October reads `CEST`, even when read in November. Every date the converter reads from Empower (an Injection's acquisition time, a Result's processing time) takes its UTC offset from that abbreviation, and the ASM Document holds it in UTC. The machine's own time zone is never used for them, so an Injection's document is the same wherever the converter runs.

- **Reading an abbreviation.** The converter looks the abbreviation up in the tz database it ships with, among every zone that uses it at that wall-clock time, and takes the UTC offset they all give: `CET` and `CEST`, `GMT` and `BST`, `EST` and `EDT`, `JST`… The two passes through the hour repeated when clocks go back are told apart by their abbreviation (`2:30 AM CEST`, then `2:30 AM CET`).
- **A date whose zone can't be read fails its Injection**, with a log line naming the field, the date and the abbreviation Empower showed (or its whole text, when it shows none). This happens when the date shows no abbreviation (Empower's system policies set what a date shows, and the converter needs the zone abbreviation), when the tz database has no zone using that abbreviation at that time (Empower's list of time zones can be customised), or when zones using it give different offsets at that time: `CST` (US Central, China, Cuba), `CDT` (US Central, Cuba), `PST` (US Pacific, Manila), `IST` (India, Ireland, Israel). The log line lists the offsets it could mean.
- **Window boundaries are instants.** A boundary carries its UTC offset, so `2026-01-17T08:00+01:00` and `2026-01-17T07:00Z` select the same Injections from any machine. A boundary without one is refused with exit code `2`, since only its author knows which instant it means. `0d` and `-7d` are midnights in the machine's time zone; the log's first line shows the instants they stand for.
- **How a window is searched.** Empower searches acquisition dates by whole days on its own clock, so the converter asks it for every day that a time in the window can show in some zone (the window widened by 14 hours on each side) and keeps each Injection whose acquisition instant falls in the window. An Injection whose zone can't be read is kept when its wall-clock time is within those 14 hours of the window, so that it is reported: it then fails as above, even if its real instant is outside the window. An Injection added while the window is searched is read again; one deleted meanwhile is left out.
- **`injections --since <day>`** lists the Injections acquired from that day on, as Empower's own clock shows it.

### Warnings

An Injection is written even when something is left out of its document; a warning line in the log says what and why, in `key=value` form, and the final summary counts these Injections: `12 converted (3 with warnings), 40 unchanged, 0 Injection(s) failed, 0 Project(s) failed.` A Result processed from a Channel that has no Measurement is left out, with a warning naming the Result, its Channel and why: `auxiliary-channel` for an Auxiliary Channel such as a pressure, `no-such-channel` for a Channel the Injection doesn't have.

```
DB/Project/101 warning: result-left-out result=203 channel=105 reason=auxiliary-channel
```

Empower's Concentration is a Peak's Amount per µL injected. It is written, in the Amount's unit per µL (`µg/µL`, `nmol/µL`), when the Amount is a mass or an amount of substance (`kg`, `g`, `mg`, `µg`, `ng`, `pg`, `fg`, `mol`, `mmol`, `µmol`, `nmol`, `pmol`, `fmol`). A processing method calibrated in a concentration or a fraction (`g/L`, `%`) already gives the sample's concentration as its Amount: the Amount is written, and the Concentration has no meaning of its own. Peaks that Empower gives a Concentration but no Amount give one warning line per Result:

```
DB/Project/101 warning: concentration-left-out result=202 reason=no-amount peaks="3 Impurity B; 4 Impurity C"
```

### Example deployment: a scheduled Export Run

`export` can run from Windows Task Scheduler on a machine that reaches the Empower raw data server's file service (WatersService, over DCOM: TCP 135 and the dynamic RPC ports, as Waters' firewall documentation lists). Where that port is blocked, every raw-data read waits out TCP connection timeouts, about 40 s each, before the data arrive another way, so one Injection can take minutes. Empower Configuration Manager's *Manage Raw Data Files › Test File Service* checks it.

For example, an Export Run every day at 02:00, over an Acquisition Window of the last seven days across all Projects, through 6 sessions:

```powershell
schtasks /create /tn "empower2asm export" /sc daily /st 02:00 /ru <windows account> /rp `
  /tr "C:\empower2asm\empower2asm.exe export --all-projects --from -7d --to 0d --output D:\asm --database MYDB.world --sessions 6"
```

The task runs as the Windows account that holds the credential. Each day, only the Injections acquired or changed since the last Export Run are read and written again; the others are logged `unchanged`. `-7d` and `0d` are midnights in that machine's time zone, which decides only where a window starts and ends, not the times written. Successive Acquisition Windows overlap, so an Injection that failed in one Export Run is converted by a later one, and the consumer of the ASM Documents deduplicates on the injection identifier (see *Exporting again* under [Exporting](#exporting)). The exit code (Task Scheduler's *Last Run Result*) and `D:\asm\logs\`, which is never cleaned up automatically, show how each Export Run went.

## Integration tests

`tests/Empower2Asm.IntegrationTests` (in `Empower2Asm.sln`, not in the Core filter nor CI) runs against a real Empower database: Core and the adapter in-process, then the built `empower2asm export` as a process (documents, schema validity, log, exit codes, a refused login, a missing credential). Copy [`.env.example`](.env.example) to `.env` at the repository root (git-ignored) and fill in a read-only user, a Project and a short Acquisition Window whose Injections all convert; a variable set in the environment overrides the file. Unconfigured, the Empower tests are skipped. The tests create and delete their own temporary Credential Manager entries.

The Empower tests read raw data from a few Injections, one call per Channel, and those calls take most of their time. Where the raw data server's file service is unreachable (see [the scheduled Export Run](#example-deployment-a-scheduled-export-run)), each call waits about 40 s whatever its size, and the suite takes about 20 minutes: run them from a machine next to the server.

```powershell
dotnet test tests/Empower2Asm.IntegrationTests
```

## Documentation

- [CONTEXT.md](CONTEXT.md): the domain vocabulary.
- [docs/adr](docs/adr): architecture decisions.

## License

The code is available under the [CeCILL 2.1][cecill-2.1] license, which is compatible with GNU GPL, GNU Affero GPL and EUPL.

The Allotrope schemas keep the Allotrope Foundation's licence: REC/2026/09, built into the converter from `src/Empower2Asm.Core/Schemas/` ([see its note](src/Empower2Asm.Core/Schemas/README.md), shipped in the release as `THIRD-PARTY-NOTICES.md`), and REC/2026/07, used by the tests from `tests/Empower2Asm.Core.Tests/Fixtures/schemas/` ([see its note](tests/Empower2Asm.Core.Tests/Fixtures/schemas/README.md)).

[asm]: https://www.allotrope.org/asm
[ifpen]: https://www.ifpenergiesnouvelles.com/
[gc2asm]: https://central.sonatype.com/artifact/fr.ifpen.allotropeconverters/gc2asm
[cecill-2.1]: https://opensource.org/license/cecill-2-1
