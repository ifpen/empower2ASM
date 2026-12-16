# A Group is written as Calculated Data citing its Peaks, never as a peak

Empower lists a Group among a Result's peaks: a component name whose area and height are the sums of those of the unnamed Peaks within a time window. Written as a peak, it is counted twice by any consumer summing a Processed Data's peak areas, and its relative areas add up to more than 100 %. The ASM liquid chromatography schema has no place for a group of peaks, and the Allotrope ontology defines a peak group as a kind of peak list, not a peak. We decided that a Group is never in the peak list, and that its area, height, relative area and relative height are written as Calculated Data of its Processed Data, each citing the Group's Peaks as its data sources.

- **Values as Empower reports them.** Each value is Empower's own, never recomputed, in the unit of the Channel's peaks (`%` for the relative ones). Only its data sources are worked out: the unnamed Peaks within the Group's window, which a survey of a real database found to be its members every time.
- **Named in the calculation description.** The Calculated Data names are fixed (`group area`, `group height`, `relative group area`, `relative group height`), so that a consumer finds them by name; the Group's name is the calculation description. A Group is numbered by its position in Empower's peak list, as a Peak is, and its Calculated Data are identified under that number.
- **Not written:** the Group's retention time, which is one of its Peaks', its window, a parameter of the processing method, and its calibration curve, as no Group seen has an Amount.

## Considered Options

- Leave a Group out, as a Missing Peak is (and as Benchling's allotropy does): rejected, because a Group's total is a result the lab reports, and a consumer can't rebuild it without the window.
- Write it as a peak marked in custom information: rejected, because the document would still state that a Group is a peak, and a consumer ignoring custom information would still count it twice.

## Consequences

- A consumer looking for a Group's total finds it in Calculated Data, not in the peak list.
- The Site Extension receives Groups apart from Peaks, and its Peak Namer may name them; a renamed Group's Vendor Peak Name is in its Processed Data's custom information, under the Group's identifier.
