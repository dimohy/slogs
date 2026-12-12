using System.Text.Json;

namespace Slogs.Data;

/// <summary>AS-RC-001: validates a declared recovery decision without granting permissions.</summary>
public static class SlogsToolRejectionRecoveryContract
{
    public static string Evaluate(JsonElement value)
    {
        try { return EvaluateCore(value); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return "RECOVERY_REPORT_INVALID"; }
    }

    private static string EvaluateCore(JsonElement value)
    {
        if (value.GetProperty("schemaVersion").GetInt32() != 1 || !Text(value, "operation") || !Text(value, "denialEvidenceReference"))
            return "RECOVERY_REPORT_INVALID";
        if (!True(value, "scopePreserved") || !True(value, "protectedInputsPreserved")) return "RECOVERY_SCOPE_PROTECTION_REQUIRED";
        var recall = String(value, "recallStatus");
        if (recall is not ("read-confirmed" or "no-applicable-memory" or "unavailable") || !Text(value, "recallEvidenceReference"))
            return "RECOVERY_RECALL_REQUIRED";
        if (!value.TryGetProperty("readEntryIds", out var read) || read.ValueKind != JsonValueKind.Array) return "RECOVERY_READ_REQUIRED";
        var ids = read.EnumerateArray().Select(id => id.GetString()).ToArray();
        if (ids.Any(id => !Guid.TryParseExact(id, "D", out _)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length
            || (recall == "read-confirmed" && ids.Length == 0) || (recall != "read-confirmed" && ids.Length != 0)) return "RECOVERY_READ_REQUIRED";
        if (recall == "unavailable" && !Text(value, "recallFailureReason")) return "RECOVERY_RECALL_REQUIRED";
        if (!value.TryGetProperty("alternatives", out var alternatives) || alternatives.ValueKind != JsonValueKind.Array)
            return "RECOVERY_ALTERNATIVES_INVALID";
        var options = alternatives.EnumerateArray().ToArray();
        if (options.Any(item => !Text(item, "id") || !Text(item, "kind") || !Text(item, "target")
                || !item.TryGetProperty("authorized", out var authorized) || authorized.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || String(item, "availability") is not ("allowed" or "forbidden" or "unavailable") || !Text(item, "evidenceReference"))
            || options.Select(item => String(item, "id")).Distinct(StringComparer.Ordinal).Count() != options.Length)
            return "RECOVERY_ALTERNATIVES_INVALID";
        var operation = String(value, "operation");
        if (operation == "delete" && !options.Any(item => String(item, "kind") == "quarantine"))
            return options.Any(item => String(item, "kind") == "delete") ? "RECOVERY_BYPASS_FORBIDDEN" : "RECOVERY_QUARANTINE_NOT_CONSIDERED";
        var available = options.Where(item => True(item, "authorized") && String(item, "availability") == "allowed").ToArray();
        var decision = String(value, "decision");
        if (decision == "report-blocked")
        {
            if (available.Length > 0) return "RECOVERY_AVAILABLE_NOT_APPLIED";
            return Text(value, "blockedReason") ? "RECOVERY_READY" : "RECOVERY_BLOCK_REASON_REQUIRED";
        }
        if (decision is not ("execute-alternative" or "report-recovered")) return "RECOVERY_DECISION_INVALID";
        var selected = available.FirstOrDefault(item => String(item, "id") == String(value, "selectedAlternativeId"));
        if (selected.ValueKind == JsonValueKind.Undefined) return "RECOVERY_ALTERNATIVE_NOT_ALLOWED";
        var kind = String(selected, "kind");
        if (kind == operation || kind == "bypass") return "RECOVERY_BYPASS_FORBIDDEN";
        if (kind == "quarantine" && (!value.TryGetProperty("claimsDeleted", out var deleted) || deleted.ValueKind != JsonValueKind.False))
            return "RECOVERY_MOVE_NOT_DELETE";
        if (decision == "report-recovered")
        {
            if (!Text(value, "actionEvidenceReference") || !Text(value, "verificationEvidenceReference")) return "RECOVERY_RESULT_EVIDENCE_REQUIRED";
            if (kind == "quarantine" && (String(value, "manualDeletionPath") != String(selected, "target") || !Text(value, "userGuidance")))
                return "RECOVERY_MANUAL_GUIDANCE_REQUIRED";
        }
        return "RECOVERY_READY";
    }

    private static string? String(JsonElement value, string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    private static bool Text(JsonElement value, string key) => !string.IsNullOrWhiteSpace(String(value, key));
    private static bool True(JsonElement value, string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.True;
}
