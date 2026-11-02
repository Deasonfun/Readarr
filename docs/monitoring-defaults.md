# Monitoring defaults

This fork defaults to **None / unmonitored** for new root folders, add-author and add-book dialogs, and newly discovered books. A catalog can be visible without being wanted for acquisition.

Both frontend initial state and backend/API defaults use None. The add-book helper no longer forces the selected book to monitored when the user chose None. Explicit All or Specific Book choices still work, as do explicit search requests.

The Add New Book dialog checks **Start search for new book** by default. Clicking Add therefore requests a one-time search for only that selected book; it does not enable author-wide searches or monitor the author's other books. Users can uncheck the box to add without searching. Non-dialog/API callers that omit the search flag retain the safe no-search behavior.

No migration rewrites existing root folders, authors, or book monitoring. Saved browser choices also remain intact; existing installations can select None in their root-folder/add dialog settings if desired. These are defaults for builds containing this change, not a change to previously published binaries.

## Verification

- `node --test frontend/tests/monitoringDefaults.test.cjs`
- Backend `MonitoringDefaultsFixture` covers omitted fields and explicit existing All choices; related root-folder, monitoring, add-book/add-author and slskd tests are also exercised.
- A separate fresh Readarr data directory was used to POST a root folder with monitoring fields omitted. Read-back returned `defaultMonitorOption: none` and `defaultNewItemMonitorOption: none`. An explicit update to All persisted, and the smoke-test root was deleted and verified absent afterward.

Monitoring is not the same as an immediate search. Monitored books can be acquired when a supported automatic source finds a release or a search is requested. Unmonitored defaults are intended to make that acquisition opt-in.
