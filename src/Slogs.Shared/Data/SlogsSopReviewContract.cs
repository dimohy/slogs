using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Slogs.Data;

public sealed record SlogsSopReviewDecision(bool Allowed, string Code);

/// <summary>AS-SOP-001 checks submitted snapshots and records, never semantic quality.</summary>
public static class SlogsSopReviewContract
{
    public const string KoreanPolicyMarkdown = """
        ## 매뉴얼 기반 단계 실행과 검토 근거 — AS-SOP-001
        - 반복되는 품질 실패는 해당 작업의 SOP(표준 작업 절차)에 입력·단계·확인 근거·중단/되돌림 조건을 정해 처리한다. 문구나 체크 표시만 추가하지 않고 실제 생성·배포 전 소비 경로에 연결한다. 간단한 일회성 작업에 새 프레임워크나 검사기를 강제하지 않는다.
        - 품질 검토 순서는 실제 초안 보존 → 현재 문장별 직접 검토와 수정/유지 이유 → 실제 알려진 오류 검사 → 원문·수정본·검토·검사 결과의 동일성 확인이다. 필수 단계가 미완료면 다음 단계와 완료 주장을 막는다. 입력·SOP·도구·규칙이 바뀌면 관련 검토/검사를 다시 수행하고 이전 결과를 재사용하지 않는다.
        - 수정 예시는 실제 보존한 초안에 있어야 하고, 모든 현재 문장에는 실제 표현을 짚은 판단이 있어야 한다. 동일 총평 반복이나 초안에 없던 예시로 검토를 대체하지 않는다. 의미·문체는 Agent가 직접 판단하며 키워드·해시·형식 검사는 그 판단의 정답을 인증하지 않는다.
        - 알려진 회귀 규칙 검사, 편집자의 의미 판단, 독립 검토, 사용자 승인을 구분한다. 실행하지 않은 검사·청취·독립 검토를 완료로 기록하지 않고 알려진 표현 검사 통과를 전체 자연스러움·정확성·품질 통과로 보고하지 않는다.
        - llm_wiki_validate_sop_review는 AS-SOP-001의 원문/수정본 지문, 문장별 근거, 단계 순서, 검사 입력/범위와 과장된 주장을 검사한다. 지원 도구가 없으면 기존 Slogs.PolicyEvaluation evaluate-sop-review를 사용하고 서버 검사는 미실행으로 밝힌다. 민감정보/비밀값을 제출하지 않는다.
        - 서버는 제출한 사본과 기록만 검사한다. 실제 로컬 파일·실행 진위·Agent의 실제 읽기·의미 품질·누락된 교정의 자동 발견·모든 호스트의 강제 적용을 보장하지 않는다. 프로젝트의 물리 파일/실행 결과 검증, 서버 정책 배포, 실제 거부/통과를 구분해 보고한다.
        """;
    public const string EnglishPolicyMarkdown = """
        ## SOP-guided execution and review evidence — AS-SOP-001
        - For recurring quality failures, define inputs, steps, evidence and stop/rework conditions in a task SOP and connect it to the real pre-generation/deployment consumer. Wording and checkboxes alone are insufficient. Do not impose a new framework or checker on simple one-off tasks.
        - Follow actual draft capture, direct sentence-by-sentence review with keep/revise reasons, execution of known-error checks, and identity verification across source, revision, review and check results. Incomplete mandatory stages block advancement and completion claims. Revalidate affected stages when inputs, SOP, tools or rules change.
        - Before examples must occur in the captured draft. Every current sentence needs an observation anchored to its actual wording. Repeated blanket praise and fabricated examples cannot replace review. Agents judge meaning and style; keyword, hash and shape checks do not certify that judgment.
        - Distinguish known-pattern checks, editorial judgment, independent review and user approval. Never claim unexecuted checks/listening/review, or promote narrow pattern-check success to overall naturalness, correctness or quality certification.
        - llm_wiki_validate_sop_review checks AS-SOP-001 snapshot hashes, sentence evidence, step order, check input/scope and overclaims. If unavailable, reuse Slogs.PolicyEvaluation evaluate-sop-review and mark server validation unexecuted. Do not submit secrets or sensitive data.
        - The server checks submitted copies and records only. It does not prove local files, execution authenticity, actual Agent reading, semantic quality, omitted correction discovery or enforcement across hosts. Report project file/execution verification, deployed policy and actual pass/rejection separately.
        """;

    public static SlogsSopReviewDecision EvaluateJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Evaluate(doc.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return Fail("INVALID-REPORT"); }
    }

    public static string Serialize(SlogsSopReviewDecision decision)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("allowed", decision.Allowed); writer.WriteString("code", decision.Code);
            writer.WriteString("validationScope", "submitted-snapshots-and-records");
            writer.WriteBoolean("semanticQualityCertified", false); writer.WriteBoolean("agentReadingProven", false);
            writer.WriteBoolean("allAgentsAutomaticallyEnforced", false); writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static SlogsSopReviewDecision Evaluate(JsonElement root)
    {
        if (root.GetProperty("schemaVersion").GetInt32() != 1 || Value(root, "contractId") != "AS-SOP-001") return Fail("INVALID-REPORT");
        if (!root.TryGetProperty("sop", out var sop) || !Text(sop, "id") || !Digest(Value(sop, "sha256"))) return Fail("SOP-REFERENCE");
        var a = root.GetProperty("artifact"); var before = Value(a, "beforeText"); var after = Value(a, "afterText");
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after)
            || Value(a, "beforeSha256") != Hash(before) || Value(a, "afterSha256") != Hash(after)) return Fail("ARTIFACT-HASH");
        if (!root.TryGetProperty("review", out var review) || Value(review, "method") != "agent-close-reading"
            || !review.TryGetProperty("units", out var unitsNode) || unitsNode.ValueKind != JsonValueKind.Array || unitsNode.GetArrayLength() == 0)
            return Fail("REVIEW-UNITS");
        var units = unitsNode.EnumerateArray().ToArray();
        var expected = Regex.Split(DisplayTrim(after), @"\r?\n\s*\r?\n").Select(DisplayTrim).ToArray();
        if (units.Length != expected.Length || units.Where((u, i) => u.GetProperty("index").GetInt32() != i + 1 || Value(u, "after") != expected[i]).Any())
            return Fail("AFTER-COVERAGE");
        if (units.Any(u => !Text(u, "before") || !before.Contains(Value(u, "before"), StringComparison.Ordinal))
            || Compact(string.Concat(units.Select(u => Value(u, "before")))) != Compact(before)) return Fail("BEFORE-COVERAGE");
        var observations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var u in units)
        {
            var decision = Value(u, "decision"); var current = Value(u, "after");
            if (!Text(u, "observation") || decision is not ("keep" or "revise") || (decision == "keep") != (Value(u, "before") == current))
                return Fail("UNIT-DECISION");
            var key = Compact(Value(u, "observation"));
            if (observations.TryGetValue(key, out var old) && old != current) return Fail("REPEATED-ASSESSMENT");
            observations[key] = current;
            var sentences = Sentences(current);
            if (!u.TryGetProperty("sentences", out var sentenceNode) || sentenceNode.ValueKind != JsonValueKind.Array) return Fail("SENTENCE-COVERAGE");
            var rows = sentenceNode.EnumerateArray().ToArray();
            if (rows.Length != sentences.Count || rows.Where((s, i) => Value(s, "text") != sentences[i]).Any()) return Fail("SENTENCE-COVERAGE");
            foreach (var s in rows)
                if (!Text(s, "focus") || !Value(s, "text").Contains(Value(s, "focus"), StringComparison.Ordinal)
                    || !Text(s, "observation") || !Value(s, "observation").Contains(Value(s, "focus"), StringComparison.Ordinal))
                    return Fail("SENTENCE-OBSERVATION");
        }
        if (!root.TryGetProperty("claims", out var claims) || new[] { "semanticQualityCertified", "independentReviewPerformed", "allAgentsAutomaticallyEnforced" }
            .Any(k => !claims.TryGetProperty(k, out var v) || v.ValueKind != JsonValueKind.False)) return Fail("CLAIM-OVERREACH");
        if (root.GetProperty("scopePreserved").ValueKind != JsonValueKind.True) return Fail("SCOPE-EXPANDED");
        var steps = root.GetProperty("steps").EnumerateArray().ToArray(); var ids = new[] { "capture", "review", "check", "verify" };
        if (steps.Length != ids.Length || steps.Where((s, i) => Value(s, "id") != ids[i] || Value(s, "status") != "completed").Any()) return Fail("STEP-ORDER");
        if (Value(steps[0], "evidenceSha256") != Value(a, "beforeSha256") || Value(steps[1], "evidenceSha256") != Value(a, "afterSha256")) return Fail("STEP-EVIDENCE");
        if (!root.TryGetProperty("mechanical", out var m) || m.GetProperty("executed").ValueKind != JsonValueKind.True
            || m.GetProperty("exitCode").GetInt32() != 0 || !Text(m, "command")) return Fail("MECHANICAL-NOT-EXECUTED");
        if (Value(m, "inputSha256") != Value(a, "afterSha256")) return Fail("MECHANICAL-STALE");
        if (Value(m, "scope") != "known-patterns-only" || new[] { "toolSha256", "rulesSha256", "stdoutSha256", "stderrSha256" }.Any(k => !Digest(Value(m, k))))
            return Fail("MECHANICAL-EVIDENCE");
        if (Value(steps[2], "evidenceSha256") != Value(m, "stdoutSha256") || Value(steps[3], "evidenceSha256") != Value(a, "afterSha256")) return Fail("STEP-EVIDENCE");
        return new(true, "AS-SOP-001-RECORD-VALID");
    }

    private static List<string> Sentences(string value)
    {
        var result = new List<string>(); var start = 0;
        foreach (var end in Regex.Matches(value, "[.!?。？！][”’\"']*(?=\\s|$)").Select(m => m.Index + m.Length).Append(value.Length))
        { var part = value[start..end].Trim(); if (part.Length > 0) result.Add(part); start = end; }
        return result;
    }
    private static string Value(JsonElement node, string key) => node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static bool Text(JsonElement node, string key) => !string.IsNullOrWhiteSpace(Value(node, key));
    private static bool Digest(string value) => Regex.IsMatch(value, "^[a-f0-9]{64}$");
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string DisplayTrim(string text) => text.Trim().Trim('\ufeff').Trim();
    private static string Compact(string text) => Regex.Replace(text, @"\s+", "").Replace("\ufeff", "");
    private static SlogsSopReviewDecision Fail(string suffix) => new(false, "AS-SOP-001-" + suffix);
}
