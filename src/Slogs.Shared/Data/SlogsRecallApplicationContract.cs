using System.Text.Json;

namespace Slogs.Data;

/// <summary>Checks a declared next decision, not the truth of evidence or a client's future actions.</summary>
public static class SlogsRecallApplicationContract
{
    public const string PolicyId = "slogs-recall-application-policy";

    public const string KoreanPolicyMarkdown = """
        ## 기록·필수 회상·적용 검사 — RA-DIAG-001 보완
        - 도구가 거부되거나 새 제약이 나타나면 막힌 동작과 전역 선호를 좁혀 다시 검색한다. 시작 시 프로젝트 검색이나 이전 저장만으로 충분하다고 보지 않는다. 알려진 관련 ID를 직접 읽어 requiredEntryIds에 연결하고 복구 실행·중단 보고 전에 event=tool-denied 및 toolRejection을 llm_wiki_validate_recall_application에 제출한다. AS-RC-001은 거부·회상 근거, readEntryIds, 대안별 권한·허용 상태, 선택과 원본 보호를 검사한다. 허용되고 승인된 대안이 남았는데 report-blocked로 종료하면 거부한다. 삭제 제한 시 quarantine(삭제 예정 폴더 이동)을 검토하고 이동 자체가 금지되면 우회하지 않는다. 이동 완료에는 실제 실행·검증 근거, manualDeletionPath와 수동 삭제 안내가 필요하며 실제 삭제·공간 회수와 구분한다. 서버는 제출하지 않은 거부를 자동 감지하지 않는다.
        - 기록은 capture/find_related → 관련 항목 read → 현재 결정을 통합한 write → readback → 완료 검사의 순서다. 최신 확정 교정·적용 범위·변경된 판단·실제 소비 경로를 현재 Content 앞부분에 통합하고 과거 이력을 계속 덧붙이는 방식으로 대체하지 않는다. SourcePrompt 12,000자·Content 80,000자를 넘으면 조용히 자르지 않고 쓰기를 거부한다. 기존 항목을 통합할 때 유효한 결정과 원래 검증 범위를 보존한다.
        - 검색 순위와 저장 완료는 필수 회상의 보장이 아니다. 현재 대화·작업 원장·읽은 기억에서 적용이 확정된 항목 ID를 같은 작업의 requiredEntryIds에 연결한다. 프로젝트 결정과 사용자 전체 선호를 따로 조회하고, 알려진 ID는 검색 순위에 없어도 llm_wiki_read로 직접 읽는다. 조회 실패나 후보 0개는 과거 교정 부재를 뜻하지 않는다. 무관한 질의 결과는 범위와 핵심어를 한 번 좁혀 확인한다.
        - compact recall의 fullReadRequired=true이면 뒤의 현재 교정이 생략된 상태다. 해당 ID의 llm_wiki_read로 전체 현재 SourcePrompt·Content를 읽기 전 적용 완료를 주장하거나 이미 답한 질문을 다시 하지 않는다. 필수 항목을 검색 결과의 임의 다른 항목으로 대체하지 않는다.
        - 반복 진단·사용자 질문 전에 llm_wiki_validate_recall_application을 사용한다. requiredEntryIds, facts의 실제 updated UTC인 entryVersion·정확한 원문 인용 statement·적용 범위·usesFactIds를 제출한다. 서버는 인증 소유자의 현재 DB에서 소유권·버전·원문 일치와 필수 항목 누락을 확인하고 기존 SlogsRecallApplicationContract로 다음 행동을 검사한다. 재확인은 해당 changedFactIds와 input-dependencies-changed/direct-contradiction/mandatory-check 이유 및 구체적인 반대 근거가 함께 있어야 한다. 무관한 반대 근거 문자열만으로 재질문을 허용하지 않는다. 실패하면 다음 행동을 수정하고 다시 검사한다.
        - Agentic Shaping의 기존 AS-LW-001은 현재 작업의 requiredMemoryIds가 빠지거나 임의 제외되면 완료를 거부한다. 이 검사와 MCP는 제출되지 않은 기억의 자동 발견, Agent의 실제 읽기·의미 판단, 모든 호스트의 질문·도구 호출 자동 차단을 보장하지 않는다. 도구가 없으면 기존 CLI evaluate-recall-application을 재사용하고 서버 검사 미실행을 명시한다. 저장 검사 MC-COMP-001과 회상 적용 검사를 서로 대체하지 않는다.
        """;

    public const string EnglishPolicyMarkdown = """
        ## Storage, required recall and application checks — RA-DIAG-001 refinement
        - A denied tool or new constraint triggers a fresh narrow search of the failed operation and global preferences; initial project lookup or previous storage is insufficient. Read known relevant IDs directly and bind requiredEntryIds. Before recovery execution or a blocked report submit event=tool-denied and toolRejection to llm_wiki_validate_recall_application. AS-RC-001 checks denial/recall evidence, readEntryIds, each alternative's authorization and availability, selection and protected inputs. Reject report-blocked while an authorized permitted alternative remains. For denied deletion consider quarantine; never bypass a prohibition on movement itself. Completed quarantine requires action and verification evidence, manualDeletionPath and manual-deletion guidance, without claiming deletion or reclaimed space. The server does not automatically detect unsubmitted denials.
        - Store through capture/find_related, related-entry read, consolidated current write, readback and completion validation. Consolidate current confirmed corrections, scope, changed decisions and the actual consumer near the beginning of Content rather than endlessly appending history. Reject writes exceeding 12,000 SourcePrompt or 80,000 Content characters instead of silently truncating them. Preserve valid decisions and original verification scope when consolidating.
        - Search rank and successful storage do not guarantee required recall. Bind known applicable entry IDs from the current conversation, task ledger and read memories to requiredEntryIds in the same task. Search project decisions and global preferences separately; read known IDs directly with llm_wiki_read even when absent from ranked results. Failed retrieval or zero candidates is not absence of prior corrections. Refine unrelated results once using narrower scope and terms.
        - A compact recall with fullReadRequired=true omits current content, including possible late corrections. Read the complete current SourcePrompt and Content with llm_wiki_read before claiming application or repeating an answered question. Never substitute another ranked candidate for a required entry.
        - Before repeated diagnosis or a user question, call llm_wiki_validate_recall_application with requiredEntryIds and facts containing entryVersion (actual updated UTC), an exact source quote as statement, scope and usesFactIds. The server checks authenticated ownership, current database version, source quote and required-entry coverage, then uses the existing SlogsRecallApplicationContract to evaluate the next action. Reconfirmation requires matching changedFactIds, a reason of input-dependencies-changed/direct-contradiction/mandatory-check and concrete contrary evidence. An unrelated evidence string alone cannot authorize repeated questions. Repair the action and revalidate on failure.
        - Existing Agentic Shaping AS-LW-001 rejects missing or arbitrarily excluded requiredMemoryIds. These checks do not discover unsubmitted memories, prove Agent reading or semantic judgment, or intercept every host question or tool call. If the tool is unavailable, reuse the existing evaluate-recall-application CLI and mark server verification unexecuted. Storage completion MC-COMP-001 and recall application are separate checks.
        """;

    public static IReadOnlyList<string> EvaluateJson(string json)
    {
        try { return EvaluateCore(json); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            return ["RECALL_REPORT_INVALID"];
        }
    }

    private static IReadOnlyList<string> EvaluateCore(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var errors = new HashSet<string>(StringComparer.Ordinal);
        bool denialEvent = root.TryGetProperty("event", out var eventName) && eventName.GetString() == "tool-denied";
        bool hasRecovery = root.TryGetProperty("toolRejection", out var recovery);
        if (denialEvent && !hasRecovery) errors.Add("RECOVERY_ASSESSMENT_REQUIRED");
        if (hasRecovery)
        {
            var code = SlogsToolRejectionRecoveryContract.Evaluate(recovery);
            if (code != "RECOVERY_READY") errors.Add(code);
            else
            {
                var bound = root.TryGetProperty("requiredEntryIds", out var recoveryRequired)
                    ? recoveryRequired.EnumerateArray().Select(id => id.GetString()).ToArray() : [];
                if (recovery.GetProperty("readEntryIds").EnumerateArray().Any(id => !bound.Contains(id.GetString(), StringComparer.Ordinal)))
                    errors.Add("RECOVERY_MEMORY_NOT_BOUND");
            }
        }
        if (root.GetProperty("schemaVersion").GetInt32() != 1)
            return ["RECALL_SCHEMA_INVALID"];
        var status = root.GetProperty("retrievalStatus").GetString();
        if (status == "unavailable")
        {
            if (root.GetProperty("claimsNoPriorFeedback").GetBoolean())
                errors.Add("RECALL_UNAVAILABLE_NOT_ABSENCE");
            if (!HasText(root, "retrievalFailureReason")) errors.Add("RECALL_FAILURE_REASON_REQUIRED");
        }
        else if (status != "read-confirmed") errors.Add("RECALL_READ_REQUIRED");

        var facts = root.GetProperty("facts").EnumerateArray().ToArray();
        if (status == "read-confirmed" && facts.Length == 0) errors.Add("RECALL_FACT_INVALID");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fact in facts)
        {
            if (!HasText(fact, "id") || !ids.Add(fact.GetProperty("id").GetString()!)
                || !Guid.TryParse(fact.GetProperty("entryId").GetString(), out _)
                || !HasText(fact, "entryVersion") || !HasText(fact, "statement")
                || !fact.GetProperty("readVerified").GetBoolean()
                || fact.GetProperty("scope").GetString() is not ("exact-current-input" or "analogous" or "superseded"))
                errors.Add("RECALL_FACT_INVALID");
        }
        var action = root.GetProperty("nextAction");
        if (!HasText(action, "kind") || !HasText(action, "target")) errors.Add("RECALL_ACTION_INVALID");
        var active = facts.Where(f => f.GetProperty("scope").GetString() != "superseded").ToArray();
        var used = action.GetProperty("usesFactIds").EnumerateArray().Select(x => x.GetString()).ToArray();
        if (status == "read-confirmed" && (used.Length == 0 || used.Any(id =>
            !active.Any(f => f.GetProperty("id").GetString() == id))))
            errors.Add("RECALL_ACTION_UNBOUND");

        if (root.TryGetProperty("requiredEntryIds", out var required))
        {
            var requiredIds = new HashSet<Guid>();
            foreach (var entry in required.EnumerateArray())
            {
                if (!Guid.TryParse(entry.GetString(), out var requiredId) || !requiredIds.Add(requiredId))
                    errors.Add("RECALL_REQUIRED_ENTRY_INVALID");
                else if (!active.Any(f => Guid.Parse(f.GetProperty("entryId").GetString()!) == requiredId
                    && f.GetProperty("readVerified").GetBoolean() && used.Contains(f.GetProperty("id").GetString())))
                    errors.Add("RECALL_REQUIRED_ENTRY_MISSING");
            }
        }

        var contrary = HasText(action, "contraryEvidenceReference");
        var preferred = active.Where(f => used.Contains(f.GetProperty("id").GetString()))
            .SelectMany(f => f.GetProperty("preferredFirstTargets").EnumerateArray())
            .Select(x => x.GetString()).ToArray();
        if (!contrary && preferred.Length > 0 && !preferred.Contains(action.GetProperty("target").GetString()))
            errors.Add("RECALL_PRIORITY_NOT_APPLIED");
        var asked = action.GetProperty("asksToReconfirmFactIds").EnumerateArray().Select(x => x.GetString()).ToArray();
        if (asked.Length > 0)
        {
            var changed = action.TryGetProperty("changedFactIds", out var changes)
                ? changes.EnumerateArray().Select(x => x.GetString()).ToArray() : [];
            var reason = action.TryGetProperty("reconfirmationReason", out var why) ? why.GetString() : null;
            if (!contrary || reason is not ("input-dependencies-changed" or "direct-contradiction" or "mandatory-check")
                || asked.Any(id => !ids.Contains(id!) || !used.Contains(id) || !changed.Contains(id)))
                errors.Add("RECALL_DUPLICATE_QUESTION");
        }
        if (action.GetProperty("overridesUserWithAutomaticNegative").GetBoolean())
            errors.Add("RECALL_AUTOMATIC_NEGATIVE_NOT_OVERRIDE");
        if (action.GetProperty("expandsBeyondUserScope").GetBoolean()) errors.Add("RECALL_SCOPE_EXPANSION");
        return errors.Order(StringComparer.Ordinal).ToArray();
    }

    private static bool HasText(JsonElement element, string key) => element.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());
}
