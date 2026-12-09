# Threat model

## Scope, assets, and assumptions

This model covers SemanticStart's existing local indexing, search, launch, settings, and MCP
boundaries, including the blank-query most-used change. Assets are launch intent, executable/URI
targets, query and selection integrity, installed-software metadata, local usage, and availability
of the user's desktop.

Potential attackers include malicious installed software or documents, compromised enrichment
sources or downloaded dependencies, a local actor able to alter application state, and an untrusted
MCP client. The user account and Windows shell are the execution authority. SemanticStart does not
isolate software already running with that user's rights or promise that a suggested app is safe.

## Threats and controls

| Threat | Existing control or change-specific mitigation | Residual risk |
|---|---|---|
| Misleading app names or documentation cause an unintended suggestion | Ranking is separate from launch; cards expose entity details and launch options require explicit activation | Users can still select misleading software; synthesis and ranking are not security classifiers |
| Local index or launch-target tampering | State stays per-user; most-used entries must resolve to the loaded catalog, not an arbitrary usage-table target | Same-user disk writers can modify targets; no cryptographic integrity protection is claimed |
| Late blank-query results replace typed results or reopen a hidden list | Request identity, context version, and cancellation are checked before publication; dismissal invalidates all pending work | These controls assume UI state mutations use the owning dispatcher |
| Enter during a pending search launches the previous selection | Pending text is flushed, successful current-query results are required, and context is rechecked before launch | Files and shell registrations can change after indexing; target resolution remains a shell/filesystem boundary |
| A delayed activation dismisses a newer opening, or repeated Enter launches twice | Activation is serialized; completion only dismisses its original context | No attempt is made to cancel a shell action that has already started |
| Search failure/cancellation leaves stale rows actionable | Failed and canceled work never marks those rows current; status exposes current failures | A failed refresh can leave previously visible rows on screen, but they cannot be launched without a successful current search |
| Usage discloses local behavior | Reuse only existing local counts and timestamps; no OS-wide monitoring, additional history file, or network transfer | Other processes with access to the user's data can inspect it; opening the overlay reveals frequently used entries to onlookers |
| Forged/high usage dominates suggestions | Existing bounded frequency/recency ranking is unchanged; no-history does not invent defaults | Local usage is a convenience signal, not authenticated evidence; default ordering can be manipulated by a local writer |
| Usage refresh blocks typing or repeatedly loads large vectors | Read only usage off the UI thread and reuse the immutable catalog/vector snapshot; typed search still uses the full catalog | A very large usage table or contended SQLite writer may delay results; cancellation prevents obsolete publication |
| Background reindex and search observe mismatched entities/vectors | Search holds a coherent immutable snapshot; usage refresh copies it locally and does not replace shared catalog state | Catalog contents may remain old until an index snapshot refresh completes |
| Online content or model/dependency supply-chain compromise | Queries/inference remain local; online enrichment is optional; no new network access in this change | Downloaded content and native parsers remain attack surfaces; this change does not establish artifact authenticity |
| Local help execution or shell icon handlers run malicious code | Existing bounded help execution and limited icon workers constrain ordinary resource use | These mechanisms are not a security sandbox |
| MCP client exfiltrates installed-software information | Read-only stdio transport, bounded document responses, and opt-in launch/path metadata | Client-chosen model or storage may receive returned data; local stdio is not authorization for broader disclosure |
| Elevation or unintended shell action | Existing launch options and Windows/UAC are preserved; no automatic launch on opening/searching | Elevated or protocol-handler targets can have substantial effects once the user activates them |
| Diagnostic logs expose paths or exceptions | Existing local logging only; no new diagnostic payload or log file | Existing logs are not encrypted or automatically redacted/expired by this change |

## Validation and remaining work

Automated regression coverage exercises delayed successes and failures, same-query reopen races,
settings changes during search, search/launch cancellation, overlapping Enter requests, empty
history, and full-catalog typed search. The SQLite fixture records new launches after engine load
and locks the vector file while refreshing defaults, proving that no index/vector reload is needed.

Performance is a usage-table read plus existing ranking over the catalog; it adds no embedding
inference, index reconstruction, or per-keystroke usage refresh for nonblank queries. If usage-table
size becomes measurable, profile before considering a revision-aware usage cache; such a cache must
not hide persisted launches or weaken request ownership. No ranking or caching redesign is needed
for this fix.

Residual risks above are not resolved or newly authorized by this change. In particular, persistence
retention, artifact verification, arbitrary installed-code execution, and same-user tampering require
separate decisions rather than changes to launcher ranking.
