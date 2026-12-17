# An Export Run works through sessions, one process each

Most of an Export Run's time is spent waiting on Empower, not converting. From a client away from the server, a Toolkit login to a Project takes several seconds and its logoff about one, every time, and each Channel's acquired data is one call whose cost hardly depends on its size: half a second for a few thousand points as for tens of thousands. The Toolkit gives no way round either: a login is to one Project, and reading several Channels in one call fails. An Export Run over every Project logs in once per Project just to select its Injections, and reads its Injections one Channel after the other. Several sessions waiting at once cut that time by as many, up to what the network carries. We decided that an Export Run works through as many Empower sessions as `--sessions` says, each in a process of its own.

- **One session per process.** The Toolkit keeps its login in the thread that logged in, and two logins at once in one process crash it (an access violation inside the Toolkit, seen on a real database). Each session is therefore a worker process, the converter's own `session` command, serving one session: requests on its input, answers on its output, one JSON object per line. Each worker reads the credential itself, as the Windows user running the Export Run.
- **The worker does the whole Injection.** It reads, maps, checks and writes the ASM Document, and sends back only the path, the mapper's warnings as they come, or the failure as the log describes it, with a document's schema errors in full. The Export Run's own process selects, schedules and logs.
- **A session keeps to its Project.** Each session takes the next step it can: an Injection of the Project it is logged in to, else the next Project to select, else an Injection of the Project with the most left. Switching Project costs a login, so a session switches as seldom as it can. With one session, each Project is selected, then its Injections exported, in turn, in one process.
- **One by default.** Each session is one more Empower login while the Export Run lasts, but no Empower licence: an Export Run with more sessions than the licences free at the time ran with all its sessions logged in, and Configuration Manager showed none taken. `--sessions` defaults to `1`, and a site chooses more.

## Considered Options

- Several sessions on threads of one process: rejected, because concurrent logins in one process crash the Toolkit, or fail with the error it gives for a missing licence option.
- Starting a worker per Project or per batch of Injections from the command line: rejected, because each would log in again, and a long-lived worker keeps its login while it stays in one Project.
- Reading several Channels in one Toolkit call: the Toolkit refuses it.

## Consequences

- An Export Run with `n` sessions holds `n` Empower logins while it lasts, and runs `n` more processes.
- The log interleaves the lines of the Projects being worked on at once; each line names its Injection, so nothing is lost.
- A worker that dies, for instance inside the Toolkit, fails the call it was serving; the next call starts another worker.
- Over a slow network, the sessions share its bandwidth: reading PDA spectra, the largest data, goes no faster than the network.
