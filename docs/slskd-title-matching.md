# Single-book Soulseek title matching

Single-book Soulseek search decisions now require a conservative title match before automatic selection. A series name appearing in a peer's filename is not sufficient: `Diary of a Wimpy Kid 16 - Big Shot` must not satisfy a request for the first `Diary of a Wimpy Kid` book. Similarly, a title mentioning `A Game of Thrones` as background is not automatically that novel.

The decision specification strips bracketed/parenthetical descriptors and normalizes punctuation, accents and optional leading articles, then removes the searched author's prefix/suffix (including surname-first order). The remaining title must equal the requested title. Ambiguous subtitles, volume labels or alternate names can be rejected even if legitimate; they remain available for deliberate interactive review. Torrent/Usenet behavior is unchanged. This gate applies to single-book search criteria, not a general bibliographic verifier.

A matching filename does not establish the actual EPUB contents or correct embedded metadata. Import identification remains a separate stage. If a known downloaded file is assigned to a collection incorrectly, inspect its embedded title/creator/identifiers, back up the file/database, and use supported ManualImport with the intended book/edition to correct the association rather than repeatedly downloading it.

Search-on-add troubleshooting must distinguish the UI request, queued BookSearch command, release decisions, actual client job, and import association. `BookAddedService` consumes `SearchForNewBook`, so a saved false flag alone does not prove the browser sent false. Check command history and last-search time too. A tab loaded before a frontend deployment can retain the old unchecked default; refresh it and inspect the checkbox.

Validation:14 title-gate regression cases pass, including the observed wrong-volume release and correct target titles.225 focused acquisition/monitoring tests pass. The wider decision-engine selection has an unrelated existing unparsable-search fixture failure (`Parser` logs an exception for a missing monitored edition); the whole wider suite is not claimed green.
