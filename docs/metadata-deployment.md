# Patched metadata companion

## Build and deploy

The default metadata service now builds `readarr-local:metadata-author-fix` from upstream rreading-glasses revision `a2939b625d91389d3f0a3e58cbc3bfa7ebb8390a`, applying the versioned accumulation patch and running its focused controller tests.

```sh
python3 scripts/setup-bundle.py
docker compose build metadata
docker compose up -d --no-deps --no-build metadata
python3 scripts/verify-metadata.py
```

The existing PostgreSQL volume, password secret, private network, and loopback-only port remain unchanged. Do not delete the volume or regenerate its secret.

The pinned source contained an older public AppSync client token: a first test image could serve cached catalogs but failed uncached searches with HTTP401. The final build preserves the original pinned provider image's working **public upstream compatibility token** using `sync-public-api-token.py`. It logs no token and embeds no user credentials. This is pinned compatibility, not a permanent guarantee against future upstream token rotation.

Builder, compatibility, and runtime images are digest-pinned. Focused tests are run as part of the build. The broad historical upstream suite is not claimed green.

## Existing incomplete caches need a one-time backfill

Preventing future batch overwrites does not repair already-truncated author entries. `scripts/backfill-metadata-catalogs.py` reconstructs missing author-work links from **existing cached work records**, with no upstream crawling, library additions, monitoring changes, or download searches.

Install its isolated dependencies using `scripts/metadata-recovery-requirements.txt`. Pass the PostgreSQL host reachable from the maintenance environment; the database is not published publicly. The password is read from a file, never a command-line value.

```sh
/path/to/venv/bin/python scripts/backfill-metadata-catalogs.py \
  --host DATABASE_HOST --password-file .bundle/metadata-db-password
```

That is a dry run. Applying requires a new private backup destination:

```sh
/path/to/venv/bin/python scripts/backfill-metadata-catalogs.py \
  --host DATABASE_HOST --password-file .bundle/metadata-db-password \
  --apply --backup-dir /private/new-backup-directory
```

Safety properties:
- Fully writes/fsyncs an archive of original author rows before any permanent update.
- Builds a session-local temporary reverse index, not a second copy of the work cache.
- Matches Readarr's primary contributor selection and preserves existing author identity/details and work links.
- Changes only authors with additional cached work IDs; keeps cache expiry unchanged.
- Checks original hashes and uses compare-and-swap updates; concurrently changed rows are skipped.
- Records original/new hashes and link counts for rollback. Backups contain original gzip values and expiries.
- A repeated dry run on the repaired isolated fixture produced zero further changes.

After a backfill, restart only the metadata companion to clear its hot cache. Readarr also persists old author HTTP responses in `cache.db` / `HttpResponse`, plus an in-memory author cache. Back up and expire only the affected provider author URLs, then restart Readarr or let those caches expire. A library refresh is not a download search; do not run Search Monitored as a cache refresh.

For rollback, restore only logged rows whose current gzip hash still matches the recorded post-backfill hash; never blindly overwrite legitimate concurrent changes. The archive alone is not permission to reset the entire database.

## Deployment verification

The rollout exercised:
- A separate database seeded with real existing catalog rows, served by a separate candidate container.
- Author reads and bulk-book hydration against that isolated candidate.
- Fresh Octavia Butler and Ursula Le Guin searches, catching and correcting the initial401 compatibility regression before the final switch.
- A deliberately truncated isolated author fixture: backfill added the missing existing work, and a second run made no further changes.
- Four compatibility-helper unit tests and four backfill-helper unit tests.
- Actual live image ID read-back and real uncached searches.
- Live Readarr `/api/v1/search?term=author:29535` returned20 book results for an author outside the manually repaired three. `goodreads:29535` is not Readarr's author-ID lookup syntax.
- The existing41-chapter audiobook remained present on disk.

The one-time live backfill inspected17053 valid canonical author entries and513704 work-cache records; it repaired7515 author entries with433286 additional cached links, with zero concurrent skips. These are cache-link counts, not claims of complete bibliographies or new downloaded books.

## Rollback image

Before upgrading, tag the currently running image to a local rollback name and record its immutable ID. The deployment retained `readarr-local:metadata-before-author-fix` plus private database/config and targeted cache backups.

```sh
METADATA_IMAGE=readarr-local:metadata-before-author-fix \
  docker compose up -d --no-deps --no-build metadata
```

Read back the container's actual image ID and run real search/hydration checks after either deployment or rollback. Merely seeing a running container is not sufficient.

## Limits

The accumulation patch prevents older refresh snapshots from erasing completed batches. Cached backfill restores only metadata already present; it cannot invent missing books, fix wrong attribution, or guarantee every upstream author endpoint works. Interrupted cursor pagination/upstream403 handling remains a separate known issue. Readarr's language/popularity/date/compilation filters still apply, and one work can represent a collection or alternate edition rather than a unique novel.
