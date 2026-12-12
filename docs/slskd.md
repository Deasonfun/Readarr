# Soulseek support through slskd

Readarr can search Soulseek for ebooks and audiobooks using a **slskd indexer**, then enqueue and monitor the selected files using a **slskd download client**. Soulseek is a separate protocol: it is not routed through torrent or Usenet clients.

## Requirements

- A running [slskd](https://github.com/slskd/slskd) instance. This integration targets the batch-transfer REST API in **slskd 0.26.2**; older releases without that API are not supported.
- slskd must be connected and logged into Soulseek for searches and downloads. Readarr does not manage your Soulseek account.
- An slskd API key with permission to create/cancel searches, browse user directories and enqueue/remove downloads. The **download client requires an Administrator key** because it reads `GET /api/v0/options` before enqueueing to validate the completed root and destination isolation. The search-only indexer can use a ReadWrite key. Configure credentials in provider settings, not in the URL.
- Keep `transfers.download.destination.subdirectory` at its default `${SOURCE_DIRECTORY}` (or another nonempty value other than `{}`). In slskd 0.26.2 the legacy `{}` layout bypasses explicit batch destinations; Readarr rejects it rather than importing from the global download root.
- Readarr must be able to access slskd's completed download directory. Use a shared volume or a Remote Path Mapping when the two applications see different paths.

## Configure

1. In **Settings → Download Clients → + → Soulseek**, select **slskd**. Enter the slskd URL (for example `http://localhost:5030`, including a reverse-proxy base path if used), API key and completed download directory. Test and save.
2. In **Settings → Indexers → + → Soulseek**, select **slskd**. Use the same server URL and API key. Choose **Ebook**, **Audiobook**, or **Both**, and a search timeout between 5 and 120 seconds. Test and save.
3. If more than one slskd instance is configured, select the matching download client on the indexer. The download client rejects releases from a different slskd server.
4. Open a book's interactive search, review the Soulseek results, then grab the desired release. Normal quality profiles, book matching and other release decisions still apply.

The provider is search-only: there is no RSS feed. Automatic search is disabled by default; interactive search is the recommended mode. Soulseek does not inherit the Usenet/Torrent enable switches or delays from delay profiles, and has no protocol-specific delay setting in this implementation.

## How releases are constructed

- Ebooks are individual supported files. The actual filename determines the format; peers' extension hints are not trusted.
- Audiobook search hits are expanded through the peer's directory listing. The complete direct-folder audio manifest is required before presenting a result. Separate encodings are separate alternatives; auxiliary files are excluded.
- Locked files, malformed paths, traversal components, obvious samples and generic disc/chapter directories are not offered as whole-book downloads.
- Peer filenames and folder names supply the display title. Readarr does not replace arbitrary search results with the requested author or book title.
- A directory listing proves which files were listed, **not that the files contain an entire book**. Multi-disc layouts and incomplete shares may be skipped or require manual review. Review the result before grabbing.
- Soulseek supplies no publication timestamp. The displayed release age is **discovery time**, not book publication age.
- Stable release identities depend on the peer and exact file manifest, not the temporary search ID. Peer/file manifests survive pending-release persistence; a blocked failed release does not block a different peer merely for using the same title.

## Downloads and safety

Each grab uses an isolated batch destination below slskd's download directory. Readarr keeps durable ownership/job information in its application data so it can track jobs after a restart. A grouped download completes only when every selected file succeeds. Partial enqueue, missing transfers and terminal errors must not be reported as a completed book.

Readarr only monitors/removes its own jobs and transfers. It does not invoke slskd's global “remove all completed” endpoint. Preserve the job records and slskd's transfer history until Readarr has imported the download. Removing a provider or deleting its application data is not a way to recover transfer ownership.

Keep the slskd API private, use HTTPS across untrusted networks, and use a minimally privileged key. Download only material you have permission to obtain.

## Queue visibility

- Grabs started from a known book stay associated with that book and author even when the peer's release title does not contain the author name (for example `The Castle [M4B]`). The association is taken from the grab's recorded book, not re-parsed from the release title, so the download is visible on the Queue page while it transfers.
- Items that genuinely cannot be attributed — no grab record and a title that cannot be parsed — are not returned by `GET /api/v1/queue` with default parameters. They can still be surfaced with `includeUnknownAuthorItems=true`; on the Queue page this is the **Show Unknown Author Items** toggle, which is enabled by default.

## Limits and troubleshooting

- A successful connection test verifies API authentication, not a Soulseek network search. An offline slskd instance can pass this test while searches fail.
- Check slskd's server connection, API-key permissions and logs if no results appear. Slskd HTTP 409 commonly means it is not connected/logged into Soulseek.
- Search time is bounded; slow peer directory browsing can cause audiobook results to be skipped rather than exposing unverified chapter-only releases.
- The underlying retired Readarr metadata service may prevent adding or matching books independently of slskd. This integration does not repair Readarr's metadata service.
- No live Soulseek search/download is claimed by the automated unit tests; mocked API contracts exercise deterministic behavior without acquiring books.
