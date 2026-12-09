# Security architecture

## Scope and trust boundaries

SemanticStart is a per-user Windows launcher: a WPF overlay and tray application, a diagnostic
CLI, and an optional read-only MCP stdio endpoint. It does not install a service or driver or
modify Explorer. Search and embedding inference run locally.

| Component | Inputs and responsibility | Boundary |
|---|---|---|
| Collectors and enrichers | Discover installed applications, Windows features, local metadata, and optional online documentation | Installed software, registry values, files, shell extensions, and network responses are not trusted application code |
| Synthesis and embeddings | Produce searchable profiles and vectors using the local model | Model download and collected content enter local parsing and inference components |
| SQLite and vector store | Persist entities, profiles, documents, vectors, and usage | Per-user disk state is not a tamper-resistant security boundary |
| Hybrid search | Combine semantic, lexical, literal-name, and bounded usage signals | Ranking selects suggestions, not authorization to execute them |
| Overlay and settings | Own query text, selection, cancellation, and saved preferences | Only explicit keyboard or mouse activation requests a launch |
| Shell launcher | Open an indexed target using its launch kind and options | Windows shell resolves targets; elevation remains subject to Windows/UAC |
| MCP | Expose bounded reads of the existing index over stdio | The chosen client can receive installed-software information; no MCP launch or index-write tool is exposed |

The CLI-help enricher can run installed executables to obtain help. Its process lifetime controls
do not make an arbitrary installed executable trustworthy. Shell icon extraction likewise invokes
Windows imaging infrastructure. These are existing local-code trust surfaces, unchanged by the
most-used overlay.

## Data flow and retention

Discovery feeds enrichment, synthesis, embeddings, then SQLite and the vector file. Typed queries
search the full loaded catalog; their text is not sent to network enrichers. Optional online
enrichment sends app/feature names during indexing. MCP tool results may subsequently be sent
to a remote model by the client, outside SemanticStart's control.

Product state lives under `%LOCALAPPDATA%\SemanticStart`, or `SEMANTICSTART_HOME` when explicitly
overridden. Existing files include `index.sqlite` (with SQLite WAL/SHM sidecars), `vectors.bin`,
`settings.json`, downloaded models, enrichment/icon caches, and `logs\app.log`. They are persistent
local application data; this change adds no file, log stream, expiration policy, or cleanup job.
Usage consists of stable entity IDs, launch counts, and last-launch timestamps in `usage_stats`.
It is not a query history or an OS-wide activity feed. Existing launcher actions record usage
through `ShellEntityLauncher`; the overlay does not add another recording path.

Blank queries read the existing usage table and apply the existing frequency/recency calculation.
Only entities in the loaded catalog can appear. A request-local snapshot copy shares the immutable
catalog, vector matrix, and derived lookups, replacing only usage data. It does not publish an older
catalog over a concurrent rebuild. The SQLite refresh runs off the UI thread and neither reloads
vectors nor invokes the embedding generator.

## UI and execution safeguards

Every query edit, opening, dismissal, or result-limit change invalidates pending work. Search
publication requires both current request ownership and an uncanceled token. This also applies
to status and busy-state changes; an older failure cannot replace a newer status. Icon completion
only updates its own result item, and canceled icon loads are discarded.

Enter and mouse activation settle pending text before launching. Context changes while waiting,
search failure/cancellation, missing selection, and overlapping activation requests prevent a
launch. A completed launch only dismisses the overlay if its originating context is still current.
The existing launch-kind dispatch and administrator/open-folder options are retained.

`Results shown` remains the existing setting, default 8 and range 3-20. Saving propagates the limit
to the existing overlay; an active query is rerun, while a hidden overlay waits for its next opening.
No new permissions, network endpoint, executable discovery, or process tracking are introduced.
The change does not store or act on PIDs, so it introduces no PID-reuse identity dependency.

## Failure handling and verification

Current search failures are logged through the existing logger and surfaced in the overlay.
Cancellation invalidates results for launch purposes rather than silently treating old results as
current. An empty index prompts index creation; an indexed catalog without usage prompts the user
to search and launch an entry.

Regression tests cover open/type/clear, configured limits, saved limits while visible and hidden,
out-of-order completion, dismissal/reopening, initial Enter, stale selection, and failure/cancellation.
SQLite tests cover persisted launch refresh, search outside the most-used subset, and a locked vector
file to reject accidental reloads. See [the threat model](threat-model.md) for residual risks.
