# Local Readarr + metadata bundle

This repository includes an optional Compose bundle for this Readarr fork, a local Goodreads-compatible **rreading-glasses** metadata service, and its PostgreSQL cache. The local metadata service replaces the public metadata endpoint; it does not replace Soulseek/slskd or download files.

## Prerequisites

- Docker Engine with Docker Compose, and Python 3 for the setup/verification scripts.
- Internet access from the metadata container to its upstream data sources.
- Build resources for Node/Yarn and .NET if running the full application image.
- The source-built Readarr image currently targets Linux amd64. Other hosts require compatible emulation; native ARM packaging is not implemented here.

PostgreSQL is pinned to a tested image digest. The metadata companion is built from a pinned upstream revision with the tested author-catalog fix; its builder, compatibility image, and runtime are pinned in `metadata/Dockerfile`. See [metadata deployment](metadata-deployment.md) for verification, existing-cache backfill, and rollback. Override `METADATA_IMAGE` and `METADATA_DB_IMAGE` deliberately when upgrading, and rerun the real metadata smoke test. Do not change PostgreSQL major versions against an existing volume without a database migration/backup.

## Option A: keep your existing Readarr (recommended for an existing library)

From the repository root:

```sh
python3 scripts/setup-bundle.py
docker compose up -d --build --wait
python3 scripts/verify-metadata.py
```

This starts only `metadata` and `metadata-db`. It does not start a second Readarr or mount your existing library.

After backing up your Readarr application data, open:

```
http://localhost:8787/settings/development
```

Set **Metadata Provider Source** to `http://127.0.0.1:8788`, save, then retry **Add New → camus**. The development page is hidden from the sidebar; `/settings/metadata` is a different page used for file tagging.

To verify the complete Add New API using your local config.xml without displaying its API key:

```sh
python3 scripts/verify-metadata.py \
  --readarr-config /path/to/readarr/config.xml
```

The verification performs actual metadata search, edition hydration and Readarr's `/api/v1/search` operation. It fails on empty/unusable results and does not add authors, books or download jobs.

If Readarr itself is in another container, `127.0.0.1` refers to that container, not the host. Join it to this Compose service network and use `http://metadata:8788`, or explicitly configure a reachable host address. Do not expose the PostgreSQL port to solve this.

## Option B: run this fork and companions together

```sh
python3 scripts/setup-bundle.py
docker compose --profile app up -d --build --wait
```

Open `http://localhost:8787`. The application is built from **this checkout**, including slskd support; it does not use a public stock Readarr image. Complete Readarr's authentication setup normally.

If an existing Readarr is already using port 8787, leave it running and use a separate test port:

```sh
READARR_PORT=8790 docker compose --profile app up -d --build --wait
```

This starts a **separate library/database** in the `readarr-config` named volume. It does not import your native installation's database automatically. Do not mount or copy a live SQLite database into another running instance. Back up and stop the source before any deliberate migration.

The container receives `READARR_METADATA_SOURCE=http://metadata:8788` automatically. A nonempty provider URL already saved in Readarr takes precedence; update `/settings/development` explicitly if reusing a volume with an old setting. Override the environment default using `READARR_METADATA_SOURCE` in your shell or a private `.env` file if you want an external metadata service.

Persistent container locations:

- `/config`: Readarr database, settings and owned slskd job journals.
- `/books`: library storage; configure this as a root folder when setting up the container.
- `/downloads`: completed downloads visible to Readarr. Use a common mount and Remote Path Mappings when connecting a separately managed slskd instance.

Compose uses separate named volumes for those paths. For an existing media collection, add deliberate bind mounts in an override file rather than assuming the empty named volumes contain your files.

## slskd

Both deployment options preserve this branch's slskd integration. Configure an existing slskd instance using [slskd setup](slskd.md). This bundle does not create a Soulseek account, save invented credentials or start downloads. A download client in a container must use an address reachable from that container and have access to the same completed files; `localhost` is not the host machine.

## Security and persistence

- Host ports bind to **127.0.0.1** only. PostgreSQL has no published host port and is on a private internal network; only the metadata service can reach it.
- `setup-bundle.py` creates a random database password under private `.bundle/` storage. Both services consume it as a file secret, not a committed plaintext Compose value. The script preserves an existing password on repeated runs. The secret file is readable by the service's nonroot UID inside the container; its host parent directory is mode 0700.
- `.bundle/` and `.env` are ignored by Git and excluded from the application build context. Back up the secret along with the metadata volume. Do not delete/regenerate it while retaining a database initialized with the old password.
- `docker compose stop` stops services without deleting their data. `docker compose down` preserves named volumes. **Do not run `down -v` unless you intend to delete persisted databases/library/download volumes.**
- Readarr's required authentication is not disabled. The source still targets the legacy .NET 6 runtime; this bundle is not a framework-security modernization. Keep it private and plan a supported-runtime upgrade before exposing it to an untrusted network.

## Verification and limitations

`docker compose ps` shows PostgreSQL's readiness healthcheck and the application's healthcheck when the `app` profile is enabled. Metadata process readiness is not proof of upstream access: run `scripts/verify-metadata.py` to exercise actual search and hydration.

The Goodreads-compatible metadata source preserves the existing Readarr identifier scheme. Do not switch an existing database to the Hardcover variant: that is a separate migration/client-compatibility decision, not a drop-in URL change.

Self-hosting avoids dependence on the shared public deployment but still depends on upstream metadata access, which may change or be rate-limited. Missing books and large-author hydration can take time. A passing Camus lookup does not promise every author or book is available.

Some legacy repository integration tests still call the retired `api.bookinfo.club` service (and its old search dependencies). Their failures do not establish that the local companion is broken; run the targeted unit tests and the live local smoke test, and report their scopes separately rather than claiming the entire historical suite passes.
