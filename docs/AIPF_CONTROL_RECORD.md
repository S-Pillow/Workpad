# Workpad 2.x — AIPF Project Control Record

Framework: Neutral AIPF v8.10.1. Governing product doc: `Workpad_2x_Product_Requirements_Document.docx` (owner-supplied PRD, Oct 29 2026).

## Routing (Section 8, deterministic)
- Order 1 baseline: **Chapter 12** — existing application (`S-Pillow/Workpad`, WPF/.NET).
- Order 2 form: **Chapter 16** — standalone packaged desktop executable (self-contained win-x64).
- Order 3 behavior: **Chapter 14** — UI/operator readiness; shell redesign = "Visual direction / substantial redesign" under the approved PRD (not silently changing workflow semantics). **Chapter 15** light activation: XML/URL validation produces user-facing findings (honest error reporting, no invented confidence).
- Order 4 execution: **Chapter 19** — remote CI build/test on GitHub `windows-latest` runners.
- Order 5 release: **Chapter 20** — PR merge + tagged release are release transitions; evidence ledger below.
- Chapter 21: N/A — single-agent direct execution (derivation partition/transport/handoff = N/A).
- Chapter 17: update delivery decided = **manual "Check for Updates"** against GitHub Releases (read-only compare + link). No auto-download, no installer, no self-replacement.

## Treatment: Managed
Section 9.2 fails: new persistence (recovery snapshots), new release boundary changes, operator-readiness evidence not fully deterministic on this build host. Full preflight + chapter artifacts apply.

## Phase -2 existing-system baseline
- Project root: `~/repos/Workpad` → github.com/S-Pillow/Workpad, main @ 4fd40f0. Work branch: `devin/workpad-2x`.
- Stack: WPF, .NET 8 (`net8.0-windows`), AvalonEdit source editor + RichTextBox formatted editor; xUnit tests; GitHub Actions build/test on windows-latest; tag-driven single-file self-contained release.
- Existing relevant behavior: tab strip + context menu + reopen-closed-tab; session.json restores **file paths only** (untitled/dirty content lost); split view = two-doc side-by-side; link detection + confirm dialog; spellcheck; bionic; themes; settings.json in %LocalAppData%\WorkNotes.
- Durability: FileHelper.AtomicWriteText (temp+rename) — reuse for recovery snapshots.
- Push remote: confirmed (Devin git proxy). Build host: Linux VM — compile check only via `EnableWindowsTargeting=true`; WPF runtime/tests require Windows (CI or Windows session).

## Risk & Decision Register (T2)
| Finding | Severity | Disposition | Note |
|---|---|---|---|
| WPF cannot run on Linux VM; UI/operator evidence not observable here | Medium | Accepted — mitigation | CI (windows-latest) runs build+tests on PR; packaged-exe smoke added to workflows; rendered/operator evidence marked pending for Windows observation |
| `Get Domains` needs real eTLD+1; Nager.PublicSuffix has no offline list (violates local-first) | Medium | Accepted temporary limitation — resolve before 2.0 release | Self-contained `RegistrableDomain` resolver with curated embedded public-suffix set; exotic suffixes fall back to last-two-labels; must bundle a pinned full Public Suffix List locally (still no runtime network) |
| Unsaved-content restore could surprise users expecting prompts | Low | Resolved — PRD | PRD P-04/TAB-02 explicitly approves silent session persistence; explicit dirty-tab close still prompts |
| Recovery snapshot retention/disk growth | Low | Resolved | Conservative retention, orphan cleanup, Settings "Clear session/recovery data" |

## Authorization units
**AU-1 Foundation** — .NET 10 migration; session v2 persisting untitled+dirty tabs via SessionRecoveryService; tab locking; shell toolbar removal (opt-in restore); Tools menu; ExternalFileMonitor + conflict banner; Close All/Start Fresh.
- Allowed: csproj, workflows, Models/, Services/, MainWindow, AppSettings, SettingsWindow, docs.
- Forbidden: public plugin SDK, workspace mode, XML→JSON, AI features, auto-update machinery.
- Acceptance: TAB-01..06, LOCK-01..06, RECOV-01..06, AC-01..04, shell has no permanent toolbar; conflict banner per §13.2; compile clean.
- Stop: after commit + compile check; merge/release not authorized in-unit.

**AU-2 Transform pipeline + tools** — TextTransformService contract (selection-first, validate→compute→replace, one undo); TechnicalIndicatorService; URL tools (Sanitize/Unsanitize/Get Domains/Get Hosts); XML tools (Beautify/Minify/Validate, DTD/entity disabled, line-col errors); CommandRegistry + Ctrl+Shift+P palette; menu/context wiring.
- Acceptance: URL-01..08, XML-01..06, REC-06, §16.1 contract, AC-06..10; adversarial inputs covered by tests.

**AU-3 Compare + polish** — CompareService line diff; secondary-pane host; Compare with Saved / Another Tab / XML-normalized; source line numbers; separate source font; Settings additions; Help→Check for Updates (Ch17 manual model); accessibility (lock glyph non-color, automation names); README parity (Ch13).
- Acceptance: CMP-01..06, AC-11, P1 font/line-number items, README truthful.

**AU-4 Tests + PR** — unit tests (incl. adversarial: XXE/DTD, already-sanitized, co.uk, malformed XML, empty/binary-ish input); compile; PR open with evidence map; Windows CI green = gate for merge (merge/release NOT self-authorized).

## Evidence ledger (Ch 20, claims → observer)
- Compile clean (net10): `dotnet build WorkNotes.sln` 0 warnings/0 errors — Devin/Linux (source-level only). Verified after each AU commit.
- Unit tests: 96 cases incl. adversarial — PASSED 96/96 on windows-latest CI at PR head, plus win-x64 publish + packaged-EXE launch smoke.
- Packaged exe smoke: workflow publish + launch check — remote runner.
- UI rendered/operator evidence (shell, palette, banners, lock glyph): **pending** — requires Windows operator observation; not claimed. Packaged-exe smoke step present in workflow.
- Recovery perf: no synchronous UI-thread disk I/O (writer thread); unchanged buffers emit no capture/write (version gating + hash reuse); forced-crash consistency covered at service level (manifest-orphan + manifest-deleted tests) — full process-kill and UI-thread latency measurement under load **pending** Windows observation; formatted-editor sync audit measurement-only, not yet executed.
- Recovery behavioral matrix rows needing a running app (external-edit conflict prompts, Don't-Save-twice cleanup, sanitize→restart, killed-process vs clean exit): **pending** Windows operator observation; service-level and monitor-level facts covered by unit tests.

## Unit status
- AU-6 Recovery performance redesign: COMPLETE (3c00237→head — approved-order implementation: instrumentation, revision/version gating, AvalonEdit immutable snapshots, one latest-wins background writer, immutable revisioned content files + atomic manifest-last commit, 2s idle / 30s ceiling scheduling, deterministic shutdown flush; crash-consistency, surrogate-boundary, dedup, 10×2MB perf smoke tests; monitor behind IFileMonitor with injected-event tests; Keep-unsaved greyed when Restore off; explicit "Don't Save" excluded from manifest + snapshot deleted; SecondaryPaneHost persists through split transitions; approved by user)
- AU-5 Review remediation: COMPLETE (0c7a740 — 8 Devin Review findings fixed: pane-aware conflicts, split-pane recovery, formatted-view transforms, monitor coverage, xml:space/CDATA; approved by user)
- AU-1 Foundation: COMPLETE (b9d55e4, aec2c53 — pushed)
- AU-2 Transform pipeline + tools: COMPLETE (aec2c53 — pushed)
- AU-3 Compare + polish: COMPLETE (2a8f522 — pushed; pending final CI)
- AU-4 Tests + PR: COMPLETE (PR #6 open; CI green at b65cb3c; merge NOT authorized — owner decides)

## Assumption labels (owner may override)
- "Established safe/defanged representation" implemented as `hXXp(s)://host[.]tld` (scheme + host dots defanged, path preserved); Unsanitize accepts both `hXXps://x[.]y` and `hXXps[://]x[.]y` forms per URL-03. — ASSUMED, flag if reference app differs.
- Public-suffix coverage = curated common set (co.uk, com.au, etc.); exotic suffixes document as limitation. — ASSUMED.
- "Close All / Start Fresh" skips locked tabs per LOCK-03 precedence. — ASSUMED.

## Phase 2 authorization units (PRD v1.1, branch devin/workpad-phases, baseline main @ 1178132)

**PAU-1 Performance & scale** — WP-01 formatted-editor perf, WP-04 bounded cancellable compare, WP-05 full offline PSL.
- Status: COMPLETE — commits 1a8a79d, 9ae9ac4, f7dc617. WP-01: keystroke path no longer serializes the FlowDocument (400ms idle debounce; authoritative FlushFormattedSync at save/view-switch/recovery/transform/compare); word count debounced off content change; allocation-free empty check. WP-04: patience-diff engine replaces full-matrix LCS (Stack worklist, unique-anchor LIS, ≤512×512 small-seg LCS, 200k-item bound → CompareTooLargeException); CompareAsync off UI thread with Cancel + stale-result guards. WP-05: pinned full PSL (16,584 lines; wildcard/exception/IDN rules; PRIVATE section included per DEC-02).
- Pending evidence: WP-01-AC01 measured p50/p95/p99 latency budget vs baseline — Windows session (DEC-01 requires owner-approved budget AFTER measurement).

**PAU-2 Experience** — WP-06 tab colors, WP-07 curated themes, WP-08 markdown round-trip, WP-09 context Tools submenu, WP-12 reopen closed tab, WP-13 context resume.
- Status: COMPLETE — commits 39edc44, f35a53c, 6c6bd15, 040cdc3, 67afbe7 (WP-09 pre-existing). WP-13 shipped as DEC-05 proposed default: persisted last-edit tab+pane + explicit "Resume Last Edit" command; no dashboards/summaries/history.

**PAU-3 Inspectors** — WP-10 XML Tree Inspector, WP-11 EPP Inspector.
- Status: COMPLETE — commit aa06f60. Shared safe parser (DTD prohibited, resolver null, ceilings); navigable tree incl. attributes/namespaces/comments/CDATA with line-info jump-to-source (Source view only, honestly disabled otherwise); EPP summary read-only with opaque unknown extensions; cancellable, stale-guarded, pane-host preserved in split view (WP-10-AC05 via AU-6 pane-host fix).

**PAU-4 Presentation** — WP-15 branding, WP-16 GitHub presentation, WP-14 seam extraction.
- Status: COMPLETE — commit b6e23f9. Public name Workpad; WorkNotes namespace/exe/LocalAppData unchanged (DEC-06 exe rename deferred). README feature/release sections added; SmartScreen + SHA-256 + release docs already present. WP-14: no further extraction justified — new logic already isolated behind testable services (CompareService, XmlTreeService, EppInspectorService) and the SecondaryPaneHost seam; coordinator stays in MainWindow per "justified only" gate.

**PAU-5 Windows operator verification** — WP-02 recovery matrix, WP-03 external-file conflicts, packaged visual evidence + WP-01 latency measurement + screenshots for WP-16.
- Status: IN PROGRESS — first pass complete on Windows session (devin-68797bcdedf04bd79875b48d0e86cc30), packaged app driven end-to-end @ c5f300f: real taskkill /F kills, real external edits (incl. atomic temp+rename), on-disk recovery-dir inspection, annotated recording.
- WP-02 PASS: dirty untitled restore after kill; split bottom-buffer restore; Sanitize→exit→restart restores transformed text; Don't-Save leaves zero bytes + no resurrection. One FAIL found and fixed (6e1f560): dirty file-backed tab + external edit while closed now raises the conflict banner on restore (mtime compare) — retest dispatched.
- WP-03 PASS: live external modify → conflict banner; Save-As → old-path edit → no banner; atomic replace detected as change not delete; external delete → defined behavior; same file in both panes → one banner.
- WP-01 perf sanity PASS on 1.7MB note (typing responsive; word count ~2s debounce; save/view-switch flush correct). Formal p50/p95/p99 budget for DEC-01 still pending owner approval of measured numbers.
- Feature smoke PASS: tab color persists, 3 theme packs render, XML Tree (jump-to-source, cancel, truncation cap), Reopen Closed Tab incl. split, Resume Last Edit. EPP Inspector FAIL found and fixed (6e1f560): parses real <trID> element — retest dispatched.
- Caveats recorded: 28MB file open blocks UI ~35s (no async/cancel — known limitation for WP-01 scope discussion); "Unsaved" chip may linger after save; Ctrl+T occasionally swallowed with split-pane focus; large XML tree materialization ~10s freeze + render artifact at 90k nodes; same-file-both-panes leaves clean pane stale until restart.
- Screenshots captured on the Windows box for WP-16 (main tabs, XML tree, EPP inspector, themes, conflict/deleted banners).

## Assumption labels (phase 2)
- DEC-01 latency budget: measured-then-approved — pending Windows numbers, owner approval required. — GATED.
- DEC-02 PSL private-section = include all rules. — ADOPTED (proposed default).
- DEC-03 theme names Ocean/Forest/WarmNeutral. — ADOPTED (proposed default).
- DEC-05 context resume = Resume Last Edit command only. — ADOPTED (proposed default).
- DEC-07 reopen existing file → focus existing tab, no overwrite. — ADOPTED (proposed default).
- XML tree "jump to source" offered only in Source view (Formatted-view node↔glyph mapping not reliable). — ASSUMED, honest-disable per WP-10-AC02.

**PAU-6 Post-review hardening round** — external review list + Devin Review findings, commits f8d9970..0b26b86.
- Fix-before-merge items: pane-cancel freeze/crash closed (busy overlay closes on cancel, cancel callback cleared + disposal-safe, app-level DispatcherUnhandledException/AppDomain handlers flush a best-effort snapshot before death); ReopenClosedTab data-loss paths closed (missing top file no longer discards bottom state, bottom-only restore marks dirty, reopen-onto-existing-tab no longer stomps the live bottom pane, empty pane not marked dirty); IDN rules loaded in punycode space (Unicode PSL rules now match; regression test added); FlushFormattedSync inserted before the four stale canonical-text reads; RecordLastEdit gated on EditorControl.IsProgrammaticUpdate.
- Improvements taken: XML tree skips whitespace-only text nodes and enforces the node cap on attributes; EPP Inspector reports the object name and recognizes real extension namespaces (secDNS/rgp/launch/fee-*/etc.); compare LCS bound is by matrix cells and the work cap raised to 2M.
- Hygiene: .gitattributes added (CRLF convention preserved verbatim); ~3,400 phantom diff lines removed; 36MB dead dictionary files deleted.
- Devin Review rounds on this branch: 12 findings resolved, 1 rejected (dismissed conflict banner must stay dismissed — contradicts the prior round's own finding).

## PAU-7 PR #9 targeted acceptance verification (2026-11-09) — request issuecomment-6732585403

**Build under test:** branch `devin/workpad-phases` @ `fb4f0d5` (baseline `5fe80ed` + same-file fix below). Packaged EXE = CI artifact `WorkNotes-win-x64` from run 42569532220 (pull_request merge ref `da5ce8b` = `fb4f0d5` merged onto main `1178132`), ProductVersion `1.7.6+da5ce8b`, EXE SHA-256 `727B09C3E1D90A0EBE217C84497FDDB8DE751CB8DFA0A5B6B77C758FCB415CF0`.
**Observer / evidence source:** Claude (Opus) via Claude Desktop computer use + local PowerShell on the owner's Windows 11 PC (borg-cube, 2560x1440), packaged EXE run from a disposable folder (`%USERPROFILE%\WorkpadQA-20261109`). Owner's real `%LocalAppData%\WorkNotes` was renamed aside before testing and renamed back after (2,282 bytes, timestamps unchanged); the throwaway test profile was left as `WorkNotes.qa-testprofile-20261109` for the owner to delete. Screenshots: `docs/evidence/pr9-acceptance/`.

**Reused evidence (not repeated):** prior PAU-5 WP-02/WP-03/feature-smoke passes; Windows CI. Re-run only because code changed: CI windows-latest @ fb4f0d5 — build OK, **168/168 tests pass** (164 prior + 4 new), packaged-exe smoke PASS.

| # | Check | Result | Evidence |
|---|---|---|---|
| 1 | Recovery after external change (fix 6e1f560): dirty file-backed tab, snapshot taken, process force-killed, file modified on disk while closed, relaunch | **PASS** — buffer restored with the unsaved edit (not overwritten); conflict banner "recovery-conflict.md changed on disk while you have unsaved edits"; disk untouched by restore; Compare shows correct disk-vs-tab diff; Keep My Version dismisses banner and leaves disk untouched; explicit Save then writes the kept buffer | screenshots 07–09; PowerShell disk reads before/after each step |
| 2 | EPP Inspector trID (fix 6e1f560), realistic domain:info response with secDNS-1.1 extension and `<trID><clTRID/><svTRID/></trID>` | **PASS** — clTRID `QA-CLIENT-TRID-0001`, svTRID `QA-SERVER-TRID-54321`, result 1000, name `example-qa.com`, extension secDNS-1.1 shown | screenshots 01–02 |
| 3 | Same-file split panes | **DEFECT CONFIRMED + FIXED (fb4f0d5) + PASS on Windows** — see below | screenshots 03–06; disk reads |
| 4 | WP-01 typing latency p50/p95/p99 | **NO MEASUREMENTS EXIST** — see below | repo/PR search |

**Check 3 finding (data-loss, safety-critical):** the same file opened in both split panes is two independent `Document` copies. External-change handling acted only on the first matching copy (`FindTabForPath`), and our own save is suppressed as a watcher echo. Demonstrated paths before the fix: (a) save in one pane → other pane stays stale and "clean" → editing and saving it silently overwrites the newer file; (b) external change with clean top copy and dirty bottom copy → top quietly reloads and the dirty bottom copy gets **no** conflict banner, so its later save overwrites the external edit. **Fix:** `SameFileCopies.Plan` decides per open copy (saving copy → none, clean → reload its own pane, dirty → conflict banner); `ApplyDiskChangeToCopies` applies it on external change/delete and after single-editor and split-pane saves. 4 regression tests (SameFileCopiesTests). **Windows retest PASS:** A — save in right pane → clean left pane refreshed ("saved from another pane"), disk correct; B — left pane dirty, right pane saves → left keeps its unsaved text + banner "was saved from another pane while this copy has unsaved edits", disk = right's save; Reload from Disk then syncs left; C — left clean, right dirty, external PowerShell write → left reloads, right keeps unsaved text + conflict banner (the pre-fix silent path).

**Check 4 (WP-01) — measured vs assumed:**
- Measured: none. No p50/p95/p99 keystroke latency exists in this record, the PR thread, CI, or the code (recovery-service Stopwatch instrumentation measures snapshot capture, not typing). Only qualitative evidence: PAU-5 "typing responsive on a 1.7 MB note"; this session's GUI typing on small files had no observable lag (not a measurement).
- Proposed budget (assumption, for owner approval under DEC-01): keystroke → rendered frame in Formatted view p95 ≤ 16 ms, p99 ≤ 33 ms for notes ≤ 1 MB; debounced idle flush (400 ms) ≤ 100 ms p95 at 1 MB; files > 10 MB and the 28 MB open freeze excluded (separate limitation). Method: instrument PreviewTextInput → next CompositionTarget.Rendering timestamp in a diagnostic build, 500 keystrokes per size (10 KB / 500 KB / 1.7 MB), report p50/p95/p99 + machine spec.
- Recommendation: do not block PR #9 on DEC-01 if the owner accepts the qualitative evidence and schedules the instrumented measurement before the combined release; otherwise measure first.

**New minor observation (non-blocking):** after crash-restore, an empty Untitled tab is restored marked "Unsaved" (empty buffer; only consequence is an unnecessary save prompt).

**Disposition of existing caveats:** same-file-both-panes stale pane — RESOLVED (fb4f0d5). Still open, non-blocking, documented: 28 MB open blocks UI ~35 s; Ctrl+T swallowed with split-pane focus (reproduced this session); large XML tree ~10 s freeze at 90k nodes; empty-Untitled-restored-dirty (new). "Unsaved chip lingers after save" — not re-checked this session (status unchanged: open, non-blocking).

**Conclusion: READY TO MERGE** — all functional acceptance checks pass on the packaged Windows build, the one safety-critical defect found is fixed with regression coverage and Windows retest, CI 168/168 green. Owner decision still required at merge: DEC-01 (accept proposed WP-01 budget/measurement plan or require measurement first). Not done (out of scope / not authorized): merge, PR #10 changes, tag, release.

## WP-17 Structured Markdown rendering (branch feature/wp17-markdown-render, baseline devin/workpad-phases @ 5fe80ed)

**Authorization unit AU-WP17** — separately traceable from PR #9 (draft PR targets devin/workpad-phases; merge/release NOT authorized in-unit).
- Owner decisions (design checkpoint): native Formatted editing of structured blocks (table row/column add/remove via Source view); Markdig as block parser; verbatim preservation applied to every line, plain lines included; dedicated branch + draft PR.
- Dependency: Markdig 1.5.1 (BSD-2-Clause, no transitive dependencies, net10.0 target), pinned. Used only for block line ranges — never to regenerate text. Rejected alternative: hand-written scanner (owner chose Markdig).
- Mechanism: each rendered block carries a SourceAnchor (exact source slice + own terminator + render-time fingerprint of text/formatting with presentation-only run splits merged). Serializer emits unchanged blocks verbatim and regenerates only edited blocks from their own syntax (heading marker, list item prefix, table row with pipes escaped + alignment row, code fences). Scanner guarantees every line is covered exactly once (fuzz-tested); unsupported/malformed shapes render as literal plain lines.
- Editing: Enter in code -> line break; Enter in table cell swallowed (GFM cells are single-line); Enter in heading -> heading + plain paragraph; paste into code/cells as plain text; Formatted transforms refuse selections spanning structured blocks; re-nested list items (Tab) take the new indent.
- Defects found and fixed on the path (pre-existing): serializer dropped Shift+Enter LineBreaks; Bionic tokenizer deleted non-ASCII letters (café -> caf) in editable text; FlowDocumentPositionMapper counted list bullets, shifting the caret in list items.
- Evidence (source-level, CI windows-latest): 215/215 tests pass @ ba89f99 incl. round-trip byte-exact, edit isolation, undo/redo through a live RichTextBox, Bionic non-leak, operator fixture; packaged-exe launch smoke PASS.
- Perf (CI windows-latest, warm, median of 3; parse/serialize ms): baseline @5fe80ed 10KB 49/26, 500KB 531/434, 3MB 2885/2433; WP-17 @ba89f99 10KB 33/1, 500KB 1905/78, 3MB 11636/469. Runner-to-runner variance observed up to ~2x. Parse regressed ~3.5-4x on medium/large documents (affects open, view switch, Bionic refresh and the formatted link-detection re-parse); serialize improved ~5x. **Risk — owner decision required** before merge (DEC-01-style budget).
- Pending: Windows operator acceptance (spec section 9 checks 1-11, screenshots) — not claimed.

## AU-WP17-PERF — Markdown responsiveness mitigation (2026-11-09)

**Scope:** WP-17 performance only, on draft PR #10. No merge to main, no release or runtime data access. Preserve source anchors/serializer and the PR #9 same-file-copy data-loss fix. Base after PR #9 integration: `c037e8c`.

**Discovery (CI Windows runner, source-level):**
- Initial WP-17 `4aea9c8` warm median-of-three: parse 500 KB **1,318 ms**, 3 MB **8,169 ms**; separate scanner 500 KB **73 ms**, 3 MB **385 ms**. Thus most time is WPF document construction rather than Markdig block scanning on the mixed fixture. Per-construct ~200 KB full parse: lists 591 ms, tables 983 ms, headings 276 ms; instrumented results vary significantly between hosted Windows runners.
- WPF `BlockCollection.AddRange` batch experiment `6b3507d` was slower in its independent CI sample (500 KB 1,465 ms, 3 MB 9,513 ms) and **reverted**; do not claim a batching win.
- A guarded simple-text inline fast path retained at `94ebcc0` because it skips unnecessary regex for text with no possible inline Markdown/URL markers; current cross-run measurements do not isolate a statistically reliable *single-render* performance gain.

**Corrective implementation and evidence:**
- `f6bc860`: `FormattedRefreshPolicy` detects whether the changed source line could affect supported Markdown syntax, URLs/emails, or newline/block structure. For ordinary prose, the existing 500 ms Formatted link-detection timer now **skips reparsing and replacing the entire FlowDocument**; both unchanged live RichTextBox content and source serializer remain authoritative. Syntax, links, multiline changes retain the old reparse path. The timer flushes pending Formatted edits to canonical SourceEditor before comparison. 17 new policy regression cases cover both bypass and mandatory-rebuild cases, including a 3 MB plain note. No WPF document is replaced during the bypass.
- `8a4b1c8`: On document load, `LoadDocumentIntoEditor` already constructs Formatted content; `SwitchViewMode(formattedAlreadyLoaded: true)` now reuses that exact build rather than immediately parsing/building it a second time. Actual Source-to-Formatted switches still rebuild normally.
- Windows CI `42582991921` after the timer guard: **236/236 tests PASS**, packaged EXE smoke PASS. Windows CI `42583275114` after duplicate-load elimination: **236/236 PASS**, Release build 0 errors, win-x64 publish and packaged EXE launch PASS.
- Most recent stand-alone 3 MB parse at `8a4b1c8` was **10,377 ms** and 500 KB **1,627 ms** on its runner. A stand-alone rich render is **not yet demonstrably faster** than the previous baseline; do not infer user-facing open/idle speedups directly from isolated CI parse numbers. The benefit from eliminating an extra render per Formatted load is proven by source control flow, not yet measured with GUI timings.

**Remaining acceptance gate:** The true Windows packaged-app UI must be exercised with realistic 500 KB / 3 MB structured Markdown, plus normal typing, link insertion, multiline paste, Bionic Reading, view switching, save/reload, and untouched-source preservation. Record wall-clock open/rebuild times and check for UI freeze; compare to the prior WP-17 build if available. The underlying single-pass multi-megabyte WPF construction cost remains material, so **WP-17 performance is mitigated but not fully accepted**. No automatic release/merge.

### AU-WP17-PERF follow-up — structured-content editing (2026-11-09)

- `3dee4a4` improves the idle-refresh test so editing ordinary characters *inside an existing* heading, list item, GFM table row, blockquote or inline-code-containing paragraph does not cause a whole-document WPF rebuild solely because structural markers are present elsewhere on that line. It compares changed marker spans, block-prefix classification, table delimiter lines, and URL/email match signatures. Actual changes to Markdown delimiters, list/heading prefixes, table separators, URLs/emails, whitespace-sensitive block roles, or multiline structure retain the original reparse behavior.
- 15 additional targeted pure-policy test cases cover unchanged-structure edits and required refreshes when prefix/URL/structure changes; source/round-trip regression suite retained.
- [Windows CI run 42584031007](https://github.com/S-Pillow/Workpad/actions/runs/42584031007) at `3dee4a4`: **251/251 tests PASS**, 0 build errors, self-contained win-x64 publish PASS, packaged EXE launch smoke PASS. The single-parse 500 KB/3 MB samples in that run were 1,576 ms / 9,403 ms (different hosted runner); no numerical claim of intrinsic full-render improvement.
- Result: routine content editing within *already-rendered* Markdown blocks is no longer required to reconstruct the entire 500 KB/3 MB document on each idle timer. Measured GUI latency, caret/undo behavior and loaded-document wall time still require packaged Windows operator acceptance. PR #10 stays draft/unmerged.

## AU-WP17-CLIPBOARD-VERSION — Excel/CSV plain-text paste and displayed build version (2026-12-06)

**Operator reports:** Copying from a spreadsheet or CSV into Workpad displayed no text although Notepad pasted normally. About Workpad showed an incorrect old version. These were reported against an existing Windows EXE; exact view/clipboard formats from the running process have not been independently captured. PR #10 remains draft; the fixes below are not yet installed or published.

**Code investigation:**
- In Formatted view, `RichTextBox` was left to select its own format from multi-format clipboard data. Excel/CSV sources can provide RTF/HTML, UnicodeText (often tab-separated cell data), Text, and CSV. WP-17's structured code/table paste override only recognized UnicodeText, cancelling otherwise. This could result in blank or incorrect pasted content. This is a source-supported likely cause, not a reproduced user clipboard trace.
- `WorkNotes.csproj` retained `Version`, `AssemblyVersion`, and `FileVersion` = 1.7.6 even on Git tag `v2.0.1`; About read the stale assembly version directly. Existing packaged/tagged artifacts cannot be retroactively altered by a source change.

**Bounded correction on `feature/wp17-markdown-render`:**
- `796c2ce`: Formatted view now accepts plain-text representations in priority order (UnicodeText, Text, CSV), preserving all tabs/newlines. It supplies only a UnicodeText DataObject to native WPF paste, avoiding rich table/RTF imports. Existing code/table cells retain the structure-safe insertion transaction. No clipboard mutation. Four WPF DataObject regression cases cover Excel multi-format priority, CSV-only, Text-only, and unsupported HTML-only payloads.
- `1f0f3f6`: Unreleased branch artifacts use `2.0.1-dev` as an explicit development identity, with assembly/file versions derived from the SDK `Version` property. About now displays the informational version without a machine-specific `+SHA` suffix. The release workflow was updated to derive `Version` from an approved `vMAJOR.MINOR.PATCH` tag; no tag was pushed.
- **Correction recurrence caught:** The first edit to `.github/workflows/release.yml` was malformed, producing a failed no-job GitHub workflow validation run `47726108303`. `6d9852c` restored a single complete release workflow and removed duplicate/corrupt YAML. Subsequent normal branch CI was accepted; tagged release workflow logic has not been live-executed.

**Verification:** [Windows CI 47726295668](https://github.com/S-Pillow/Workpad/actions/runs/47726295668) at `6d9852c` **PASS**, 264/264 tests, 0 build errors, self-contained win-x64 publish and packaged EXE launch smoke passed. Uploaded `WorkNotes-win-x64` artifact `16019074814`; this is a test artifact, **not an official release**. Tests cover clipboard format extraction and version formatting, not an actual Microsoft Excel clipboard or released-EXE metadata.

**Operator acceptance pending:** With the artifact in a separate test folder/profile, paste multiple Excel cells and CSV rows into Workpad **Formatted and Markdown Source** views using Ctrl+V and context Paste; verify visible tabs/rows, selection replacement, Ctrl+Z/Ctrl+Y, view switches, save/reopen, and unchanged source text. Verify About identifies a development artifact as `2.0.1-dev`. Release-tag build metadata must be verified before an authorized release. No PR merge, release tag, or existing installation change.

### AU-WP17-CLIPBOARD-VERSION — operator acceptance (2026-12-06)

- **Operator confirmation:** Both reported symptoms are resolved: pasting CSV/Excel clipboard content now displays text in Workpad, and About Workpad no longer shows the previously incorrect version number. This is operator acceptance of those two observed defects, not a claim that the entire clipboard/view-mode regression matrix or future tagged-release metadata has been exercised.
- **Supporting automation:** Both Windows CI runs for documentation head `0d00d28`, [47726630306](https://github.com/S-Pillow/Workpad/actions/runs/47726630306) and [47726624977](https://github.com/S-Pillow/Workpad/actions/runs/47726624977), completed successfully. Previous code build [47726295668](https://github.com/S-Pillow/Workpad/actions/runs/47726295668) recorded 264/264 tests and packaged EXE launch pass.
- **Evidence boundary:** Exact operator test build SHA, test matrix (Source/Formatted, Ctrl+V/context Paste), undo/redo observations and release-tag metadata check were not supplied in the confirmation. Do not infer those additional cases as passed.
- **Disposition:** Close the two observed defect reports as operator-confirmed resolved. PR #10 as a whole remains draft/unmerged; separate WP-17 structured Markdown GUI/performance and technical-command Undo acceptance requirements are not automatically waived. No release authorization.

## AU-WP17-MERGE-RELEASE-PREP — Explicit integration request and version decision (2026-12-06)

**Owner authorization:** Update documentation of accepted Excel/CSV paste and About version fixes; merge draft PR #10 into `main`; prepare, but do not publish, the newest combined Workpad release. No release tag was requested. Minor version **v2.1.0** chosen for WP-17 structured Markdown feature (rather than another v2.0.x patch).

**State at preflight:** PR #10 head `3ce62386586936917305889879b1eb16c2246e8c`, targeting `main` `808138631e7dd9a8731b8b75f50e7af2a15e5d30`; GitHub reported clean mergeability. Two green Windows CI runs at that head (`47729781383`, `47729775114`). Existing `2.0.1-dev` development label must become **`2.1.0-dev`**. The actual official v2.1.0 release build derives version from its tag; About reads the embedded informational version.

**Scope:** Version property, release version-check test, release workflow test environment, user-facing README, release-preparation note, and this control record only. Preserve all accepted code, data, and PR #9 safety fixes. The existing operator-confirmed Excel/CSV paste and About symptom corrections remain accepted; no blanket claim of all possible clipboard matrices or WP-17 GUI behavior. Merge authorization does not automatically waive release gates.

**Acceptance boundaries:** CI + packaged launch before merging, then `main` CI; selected-text Sanitize/Unsanitize Undo in Formatted view and WP-17 structured Markdown GUI still lack full operator attestation; large structured 3 MB WPF cold render has a known multi-second limitation. Document these as release follow-ups instead of inventing passes. No tag, published release, installation replacement, or end-user distribution in this authorization unit.

**Release preparation reference:** `docs/releases/v2.1.0-preparation.md`. Final merge SHA, new `main` CI, and release authorization to be recorded as observed.

### AU-WP17-MERGE-RELEASE-PREP — Verified integration state (2026-12-06 local / 2026-12-07 UTC)

- **PR #10 merged** into `main` by GitHub, merge commit `83fff4f28482e5accbbf24c73dd1441cbb44239f`; GitHub confirmed PR `closed/merged` and `main` HEAD matching the merge commit. Parent branch PR #9 data-safety fixes and WP-17 features are both present.
- **Pre-merge verification:** Windows run [47732581633](https://github.com/S-Pillow/Workpad/actions/runs/47732581633) for source head `09b9598` passed **265/265 tests**, 0 build errors, self-contained win-x64 publish and packaged EXE launch smoke; CI artifact `WorkNotes-win-x64` ID `16021857755`. The second same-head Windows run was not needed to authorize integration once the first passed; its later result can be recorded independently.
- **Version state:** merged source defaults to `2.1.0-dev` for non-release builds, About renders informational version; release workflow requires an approved `v2.1.0` tag to compile `2.1.0` and checks that version during release tests. **No v2.1.0 tag or published ZIP created** in this authorization.
- **Remaining release-only gates:** source identity/actual release artifact check, Formatted selected-text Undo after idle, structured Markdown GUI edits and round-trip, and disposition of the measured large-file cold-render delay. Ordinary small Markdown files and the original Excel/CSV paste + About-version symptoms were reported satisfactory by the operator; this does not certify untested cases.
- **Post-merge main CI:** [47732913178](https://github.com/S-Pillow/Workpad/actions/runs/47732913178) started on merge commit; final result pending at this documentation write. This documentation-only closure commit also requires a final main-state check before release.

## AU-WP17-UNDO-FIX — Final release blocker correction (2026-12-06 local)

**Operator attestation:** All remaining v2.1.0 functional checks pass except the ability to Undo a Sanitize or Unsanitize transformation. Expected contract: after an actual change, Ctrl+Z / Edit → Undo restores the exact original text in one step, and Ctrl+Y re-applies the transform. No-change actions do not create undo steps. This is explicitly a **release blocker**, not a confirmation of current Undo behavior.

**Root cause (code-verified):** The previous whole-document Formatted-mode correction switches to AvalonEdit Source view, but the selected-text Formatted path still used RichTextBox Undo. URL/link changes trigger a Formatted FlowDocument replacement after the idle reparse timer, losing WPF Undo history.

**Scoped implementation:** PR [#11](https://github.com/S-Pillow/Workpad/pull/11), branch `fix/wp17-sanitize-undo` based on `main` `af72b7a`:
- `ec1a04f`: successful selected Sanitize/Unsanitize in Formatted view serializes the updated Markdown, guards against a stale canonical source, cancels pending Formatted sync/rebuild timers, and commits only the changed source span as one native AvalonEdit Undo transaction before switching to Source view. Surrounding Markdown and other tools are unchanged.
- `b03df12`: WPF editor integration tests added for selected Sanitize and Unsanitize followed by Source Undo and Redo. Separate canonical TextDocument transaction tests exercise preservation and stale-edit rejection.
- Historical whole-document Source Undo path remains in place, not changed here.

**CI evidence and limitations:** Windows [run 47747319052](https://github.com/S-Pillow/Workpad/actions/runs/47747319052) at `ec1a04f` **PASS 268/268 tests**, zero build errors, self-contained win-x64 publish and packaged EXE launch. The follow-up CI at `b03df12`, which adds end-to-end WPF tests, was still in progress at the time of this record; do not infer it passed. No live Windows operator confirmation of Ctrl+Z/Redo after selected transformations on the new package. Release tag/package not published.

**Release stop:** Do not merge PR #11 or tag/publish v2.1.0 until the new WPF test suite passes, and a real packaged Windows operator confirms one-step Ctrl+Z and Ctrl+Y for selected and whole-document Sanitize/Unsanitize, including after idle. Carry prior acceptance of clipboard, version display, and structured Markdown without reopening unrelated gates.

### AU-WP17-UNDO-UX — Formatted view retention correction (2026-12-07)

**Observed:** Operator explicitly confirmed Undo now works in the previous test build, but Sanitize unexpectedly changed the current view from Formatted to Markdown Source. The previous forced switch was an engineering workaround, not accepted behavior; view retention is now an additional release acceptance condition. This supersedes the prior proposed post-command Source-view UX while preserving prior historical evidence.

**Implementation:** Draft PR #11 `fix/wp17-sanitize-undo`, commit `1f8a137`: Sanitize/Unsanitize keep the current Formatted or Source view. Formatted selected and whole-document transforms use one canonical AvalonEdit source transaction; the Formatted keyboard Ctrl+Z/Ctrl+Y and main Edit menu Undo/Redo route tool undo history to the canonical source while regenerating the formatted representation without changing view mode. The history retains bounded changed spans (not duplicate whole files) and clears safely after unrelated edits. No changes to Get Domains, pasted text, or Markdown source semantics intended.

**Test correction:** The WPF-hosted editor test on `b03df12` blocked the Windows test stage until its 15-minute timeout and was **cancelled**, not passed; it has been deleted. `FormattedToolUndoHistoryTests.cs` now covers URL transform Undo/Redo, sequential transformations, Markdown/tab preservation, invalidation after subsequent edits and rejecting wrong native stack top. A new actual packaged Windows operator smoke is still required to validate view retention and keyboard/menu routing.

**Status:** Implementation pending latest GitHub CI result and operator acceptance; not merged, tagged or released. v2.1.0 release remains blocked until Formatted view is retained and tool Undo/Redo works in real usage.


## AU-WP17-RELEASE — Release-owner acceptance and authorization (2026-12-22)

- Operator reports that the latest manual test passed and requests release of the newest version. This closes the reported release-blocking Sanitize/Unsanitize Undo/view-retention issue for the release decision. The earlier line-spacing report was attributed by the operator to Shift+Enter instead of Enter; no additional defect fix or root-cause proof is claimed. A per-case GUI matrix was not supplied.
- Accepted candidate: PR #11 head `26b8a283e92474fdce0d4bf0fb26c4833369d121` (implementation `1f8a137ec365bf88ab35026944abcda9c3170b84`). Windows CI [47757581373](https://github.com/S-Pillow/Workpad/actions/runs/47757581373): **273/273 tests passed**, build and packaged win-x64 startup smoke passed. Candidate artifact `WorkNotes-win-x64`, ID `16032294974`, ZIP SHA256 `cac41fefc63f2dad98f702202a6a43accfe702f1ddd42be329c2ffcbefb062e3`. The cancelled WPF-hosted test is not counted as a pass; the UI acceptance is operator evidence.
- The owner authorizes proceeding with v2.1.0; preserve the documented multi-second render limitation for very large rich Markdown notes, with no claim it was fixed or separately retested. Previous stable v2.0.1 remains the rollback download.
- This entry authorizes integration and the tag-driven release subject to green final-source CI. At entry time the tag and release do not exist; published ZIP/hash, release-version checks and operator verification of the downloaded final package remain pending. No prior tag or release asset may be overwritten.


## AU-WP17-RELEASE — Published release verification (2026-12-22 local / 2026-12-23 UTC)

**Status: v2.1.0 published and verified on GitHub; final downloaded-package operator smoke pending.**

- [PR #11](https://github.com/S-Pillow/Workpad/pull/11) merged at `974084820549d50b0eaf481266f24035230d3921`, tree `043d4c42fc862739510811d4dc52cc7040822082`, identical to the accepted documentation-closure candidate tree. [Post-merge Windows CI 51223487899](https://github.com/S-Pillow/Workpad/actions/runs/51223487899) passed 273/273 tests, zero build errors, packaged executable startup and artifact upload.
- Release owner created the lightweight `refs/tags/v2.1.0` via authenticated GitHub CLI; independently read back the tag targeting exactly `974084820549d50b0eaf481266f24035230d3921`. [Release run 51227397387](https://github.com/S-Pillow/Workpad/actions/runs/51227397387), job `158232079424`, completed successfully. Build and publish used `Version=2.1.0`; `WORKPAD_EXPECTED_VERSION=2.1.0` was set and `TaggedReleaseBuildMatchesExpectedVersionWhenProvided` passed. **273/273 tests passed**, zero build errors, self-contained Windows x64 EXE launched and stayed running, packaging and publication passed.
- [Work Notes v2.1.0](https://github.com/S-Pillow/Workpad/releases/tag/v2.1.0), release ID `493904331`, published `2026-12-23T02:24:42Z`; GitHub's latest-release endpoint reports v2.1.0, not draft or prerelease.
- ZIP: [`WorkNotes-v2.1.0-win-x64.zip`](https://github.com/S-Pillow/Workpad/releases/download/v2.1.0/WorkNotes-v2.1.0-win-x64.zip), asset `925250803`, 73,059,949 bytes. SHA256 `53b35e2bd8a10d007fd4c0d8d489b5f829307a98ca0377beefad834fd67ef0e5` matches the CI package log, published release body and GitHub's uploaded asset digest.
- Checksum asset `925250808`, `WorkNotes-v2.1.0-win-x64.zip.sha256`, 96 bytes; GitHub digest `132ebe1dcbc7daa56e89933e96c7e42c03465e8cd574f309f6a3c838234b1cc9` matches the independently computed digest of the expected uppercase ZIP SHA256, two spaces, filename and CRLF. This verifies consistency with GitHub's stored asset digests, not an independent binary download or on-device execution.
- Previous stable v2.0.1 release and both asset digests are preserved. The v2.1.0 tag must not be moved and its release ZIP must not be overwritten. This unsigned build retains the documented very-large-rich-note rendering limitation; no additional UI matrix is claimed.
- Remaining operator check: download the actual release ZIP, compare SHA256, extract into a separate folder, run WorkNotes.exe, verify About shows 2.1.0 and briefly check the accepted Sanitize/Unsanitize behavior. Record outcome separately; prior candidate acceptance and release CI do not substitute for that downloaded-package check.
