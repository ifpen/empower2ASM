# An unchanged Injection is not exported again

Export Runs overlap: a daily run over the last seven days selects each Injection on seven days running. Reading an Injection's acquired data is most of what exporting it costs, and a PDA Channel's spectra are tens of MB, more than all the rest. Empower never changes acquired data once the Injection is acquired. What does change, a new Result after reprocessing, a field edited, a Channel added, shows in the Injection's viewer rows, which cost little to read. We decided that an Injection whose ASM Document is already in the output, written from an Injection described as it is now and by the same converter, is neither read again nor written.

- **What a document is written from** is fingerprinted (SHA-256): the Injection as Empower describes it, with every field of the Injection, its Channels, Results and Peaks, but without the Channels' acquired data; the build of the converter's Core; and the type and build of the Site Extension. Any change to one of them changes the fingerprint.
- **Kept beside the documents**, at `<output>/state/<Project>/<InjectionId>.fingerprint`, with the SHA-256 of the document written, once the document is. An Injection is left as it is when its fingerprint matches and the document in place is that very document; its log line says `unchanged`, and the summary counts it. Two overlapping Export Runs may each write the document and the state of one Injection: a state that doesn't name the document in place exports it again.
- **Anything else is exported as before:** a new or changed Injection, one whose document was removed or replaced, one that failed last time, one whose state can't be read. Deleting `<output>/state/` exports every selected Injection again.

## Considered Options

- Write every selected Injection every time: rejected, because a daily run then reads each Injection's acquired data seven times.
- Compare file dates or Empower's processing dates: rejected, because Empower's fields don't record every change (a field edited, a Channel added), and the fingerprint covers them all at the cost of reading what the converter reads anyway.
- Keep the fingerprint in the ASM Document: rejected, because it describes the export, not the data.

## Consequences

- A daily Export Run reads in full only the Injections acquired or changed since the run before, and checks the others from their viewer rows.
- A new build of the converter, or of the Site Extension, writes every selected Injection again, once.
- The output folder holds a `state` folder beside `logs`.
