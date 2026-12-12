## Proactive memory capture and pre-completion checkpoint — MC-COMP-001

Apply the user's correction to the current work first. Proactively record reusable decisions, preferences, judgment criteria, and verified solutions within the authorized private scope. Personal corrections belong in the owner's private rules. No separate request to remember is necessary.

### Route by intent

- **Read-only discovery** uses `search`, `recall`, `read`, or `llm_wiki_find_related(trackIntake=false)`. Omit `turnId` for read-only discovery.
- **A new correction or reusable decision** uses `llm_wiki_capture` with `correctionDecision` and `correctionCategoryPath`. Use `prompt` only when a separate search query is useful. Read matching entries, then call `llm_wiki_commit_correction` with the same `turnId` and `candidateId`. For a new rule, pass `useWhen`, `avoidWhen`, and `scope` in the `activation` object. For a change covering the same topic and scope, send `targetEntryId`, `expectedVersion`, and `retainedContent`. When adding a separate rule to an occupied category, explain the difference in topic or scope in `distinctTopicReason`.
- **An unfinished intake** can be recovered from the private startup block, `llm_wiki_pending_corrections(durableOnly=true)`, or the correction report's `correctionIntake.turnId`. Continue under the same intake ID and use separate candidate IDs for distinct corrections. If an older intake has only a digest, recover the wording from the original conversation or confirmed evidence. Pass both IDs, the exact decision, and the private category to `llm_wiki_assess_correction` before continuing the same candidate. Legacy direct-write flows also use this call to bind a candidate before writing.
- **One-off, unverified, sensitive, or out-of-scope information** is excluded from durable intake. For an already tracked candidate, submit its ID, `skip`, and the reason. Keep secrets and full conversation transcripts out of the intake and validation inputs.
- **Explicit deletion of a particular memory** requires checking unfinished corrections targeting it, calling `llm_wiki_delete` with the current ID and version, and checking that the same ID can no longer be read. Deletion is permanent even if an old intake is retried.

### Verify storage and application

- `llm_wiki_commit_correction` performs storage or verified reuse, readback, and validation together. Check `saved`, `turnComplete`, `entryId`, and `version`, then handle remaining candidates. This route needs no separate submission of the decision or its hash. Discovery and capture alone leave storage unverified. Treat API failure, cancellation, and disconnection as unresolved when storage evidence is missing.
- **Direct writes** require reading matching entries and using `merge` or `update`. Use `remember` with `categoryPath` only if no matching entry exists. Reuse an exact match after reading it and confirming it includes the current decision. Read back a new write using the same ID. Submit the same intake ID and the candidates' IDs, decision text, and evidence to `llm_wiki_validate_capture_completion`. Require `passed=true`. If the tool is unavailable, compare the original decision against the actual write and readback and report programmatic validation as unrun.
- For direct validation, each `reportJson.candidates` record includes `id`, `trigger`, `eligible`, `scopeAuthorized`, `sensitive`, `action`, `reason`, `captureChecked`, `relatedFound`, `relatedRead`, and applicable `writeTool`, `entryId`, `writeSucceeded`, `existingContentMatches`, `readbackVerified`, `readbackEntryId`, and evidence references. `expectedContentSha256` is the SHA-256 of UTF-8 `SourcePrompt + "\n" + Content`. `writtenAfterUtc` is the UTC start time of the current write. The server checks the owner, private scope, stored content, and write provenance. Correct failures and run validation again.
- Track `memory-capture-completion` in the execution checklist. Reconcile the same candidate list at decisions and corrections, the end of significant stages, compaction, and before the final response. Connect candidates identified in Agentic Shaping Detect/Capture to that list and resolve omissions in Apply/Verify. A flow closing a correction with `llm_wiki_check_correction_turn` checks `passed` and the verified private entry IDs. Verify the work product and memory storage separately.
- Synchronize common instructions from the first startup block. Follow `nextAfter` in the second block for private corrections and read any omitted bodies. Before finishing, put each rule's current version and evidence of application or a scope reason in `sessionReviewJson`. A final progress preparation or repair response with `sessionReview.passed=true` completes that check. Use `llm_wiki_validate_session_corrections` for other tasks and reports without a check result. Recheck if rules or pending corrections change.
- To diagnose storage, narrow `llm_wiki_memory_activity` with `sinceUtc` and `turnId`. Compare events with pending corrections and current entries, reproduce the failed step, and check actual writes, readback, and activity before and after the fix. Check the host or connection if Slogs received no request. Test successful storage, reuse, valid exclusion, lookup-only omissions, missing readback, and unauthorized storage. Server validation covers evidence for submitted candidates. Verify omitted candidates and application by the host separately.

```json
{
  "policyId": "slogs-memory-capture-completion-policy",
  "schemaVersion": 1,
  "authority": "slogs-llm-wiki",
  "stages": [
    "classify",
    "capture-or-find-related",
    "read-related",
    "write-or-verified-reuse-or-valid-skip",
    "readback",
    "completion-check"
  ],
  "captureDoesNotWrite": true,
  "writes": [
    "llm_wiki_remember",
    "llm_wiki_merge",
    "llm_wiki_update"
  ],
  "completionGate": "eligible memory requires a successful write receipt or verified unchanged existing content and matching readback; invalid skip or missing evidence prevents a complete-recording claim",
  "scope": "authorized private durable context only",
  "externalEvidenceAuthenticityCertified": false,
  "allAgentsAutomaticallyEnforced": false
}
```

## Cross-session correction recall and application contract
- Separate storing a correction from applying it in the next run. Capture authorized durable corrections as the unwanted result, intended direction, scope, prohibited overgeneralization, and actual consumer to verify; merge into the existing memory. Do not replace contextual corrections with blanket word bans.
- In a new session or subsequent production, query project decisions and user-wide expression preferences separately with small queries. If a long mixed query returns unrelated candidates, refine category and key terms once. If the relevant entry ID is known, read it to recover the omission. Retrieval failure or no returned candidate does not establish absence of a preference.
- Bind each applicable correction to its memory ID, current content/version, application target, actual modification evidence, and verification state in the original work ledger. Write/readback alone is not application completion. Review creative quality by reading actual prose/screens, and connect mechanically decidable conditions to existing pre-production validation.
- Before expensive generation or deployment, verify that current inputs match correction-application evidence. Evaluate whether a subsequent session without the original conversation can retrieve the same authorized memory and whether supported inputs accept the normal case and reject the previous failure, scope expansion, and arbitrary word bans. Distinguish a fresh recall query from observed automatic behavior of a new agent session.
- Track the current artifact correction and cross-session application defect together when an issue recurs. Do not promote storage-only MC-COMP-001 validation into application validation. Report policy, memory, reference execution device, production consumer, and agent-host enforcement separately; do not claim absolute compliance across every session.
