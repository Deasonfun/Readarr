# Metadata author-catalog investigation

This document records the initial investigation. The tested patch has since been packaged and deployed; see [metadata deployment](metadata-deployment.md) for the current rollout, compatibility correction, and existing-cache backfill.

## Checkpoint

Readarr source checkpoint: `1bf7d5714` on `feat/slskd-soulseek`.
The working tree was clean before this investigation. GitHub push remains blocked by absent authentication.
Camus's earlier targeted database repair is operational state, not source changes.

## Reproduced author-work loss

Upstream source inspected: https://github.com/blampe/rreading-glasses/tree/a2939b625d91389d3f0a3e58cbc3bfa7ebb8390a

`getAuthor` intentionally serves the pre-refresh `ra{id}` snapshot while a refresh is running. `denormalizeWorks` incorrectly uses that same public getter as its write-side merge base. Successive batches replace the accumulating `a{id}` with the old snapshot plus only the newest batch.

A compiled regression seeded a snapshot containing work10 and a current author containing works10,20. Before the patch, adding work30 produced10,30; adding40 then produced10,40. Both prior accumulated works were lost. Without the snapshot, accumulation succeeded. This isolates the fault from upstream network availability and Readarr metadata filters.

The patch reads the accumulating author cache entry directly and falls back to the public getter only when that entry is absent/missing. It deliberately leaves snapshot-serving behavior unchanged. Tests verify two sequential batches and unchanged public snapshot bytes.

## Additional gaps, not fixed by this patch

- A cached work lookup returns without repairing a missing author-work edge. A separate observation test demonstrates that behavior; passing it is not evidence that recovery is implemented.
- Goodreads author-page failures can terminate enumeration while the controller still logs a completed author refresh. This needs explicit error propagation, bounded cursor retries, and a distinction between interrupted and complete enumeration.
- Existing truncated author records need backfilling; preventing future overwrite does not repair them automatically.
- Metadata profile filtering remains independent (language, popularity, date, sets). Do not remove filters to disguise missing provider records.

## Validation performed

Container toolchain: `golang:1.26-alpine`.
- New accumulation regression failed against unmodified upstream with the work sets above.
- The same regression passes after the production patch, including normal and snapshot cases.
- Focused controller tests pass: incremental denormalization, missing metadata, subtitles, merged editions/works, accumulated batches, cached-edge observation, and TTL fuzz bounds.
- A broad `go test -short ./internal` exceeded180seconds; the broad suite is NOT verified green.
- `git diff --check` passes.

## Artifact and deployment boundary

Patch: `metadata/patches/rreading-glasses-author-accumulation.patch` (production change plus tests).
Apply to the exact upstream commit above with `git apply`; run the focused tests before building an image.

The deployed binary reports Go1.26.0 and no VCS revision. It contains page-refresh symbols absent from public HEAD, so exact image/source equivalence is unresolved. This patch was tested against the explicit public commit, not claimed as verified against the deployed build.

No patched provider was deployed, no live metadata data was changed during this investigation, and no download searches were started. Camus's previously repaired catalog remains live; other truncated catalogs are not yet repaired by this patch.

A complete rollout should pin a source revision, fix accumulation and interrupted-page handling, validate against an isolated database with multi-page fixtures, then backfill existing author links with targeted backups and refresh Readarr without starting searches.
