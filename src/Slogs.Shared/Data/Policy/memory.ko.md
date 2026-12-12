## 능동적 기억 기록과 완료 전 검사 — MC-COMP-001

현재 작업에 사용자의 교정을 먼저 반영한다. 앞으로도 적용할 결정·선호·판단 기준과 검증된 해결 방법은 허용된 비공개 범위에 기록한다. 별도 저장 요청을 기다리지 않는다. 개인의 교정은 해당 사용자의 기준에 반영한다.

### 요청에 맞는 처리

- **일반 조회**는 `search`, `recall`, `read` 또는 `llm_wiki_find_related(trackIntake=false)`를 사용한다. 읽기 전용 조회에는 `turnId`를 보내지 않는다.
- **새 교정과 재사용할 결정**은 `llm_wiki_capture`에 `correctionDecision`과 `correctionCategoryPath`를 보낸다. 별도 검색문이 필요하면 `prompt`를 쓴다. 관련 항목을 읽고 같은 `turnId`와 `candidateId`로 `llm_wiki_commit_correction`을 호출한다. 새 기준에는 `activation` 객체로 `useWhen`·`avoidWhen`·`scope`를 보낸다. 같은 주제와 범위의 기준을 바꿀 때는 `targetEntryId`, `expectedVersion`, `retainedContent`를 사용한다. 이미 항목이 있는 분류에 별개 기준을 추가할 때는 `distinctTopicReason`에 주제나 범위의 차이를 적는다.
- **미완료 접수**는 시작 응답의 비공개 블록, `llm_wiki_pending_corrections(durableOnly=true)` 또는 교정 보고의 `correctionIntake.turnId`에서 확인하고 기존 번호로 이어 간다. 한 접수에서 별개 교정은 후보 ID로 구분한다. 예전 접수에 판단 문장이 남아 있지 않으면 원래 대화나 확인 가능한 근거에서 복구해 `llm_wiki_assess_correction`에 두 ID, 정확한 판단 문장, 비공개 분류 경로를 보낸 뒤 같은 후보를 처리한다. 이 도구는 기존 직접 저장 절차에서 쓰기 전에 후보를 확정할 때도 사용한다.
- **일회성·미검증·민감 정보·범위 밖 내용**은 지속 접수에서 제외한다. 추적 중인 기존 후보를 제외할 때는 해당 ID와 `skip` 사유로 대조한다. 비밀값이나 대화 원문 전체를 접수나 검사 자료에 보내지 않는다.
- **특정 기억 삭제 요청**은 해당 기억을 대상으로 하는 미완료 교정을 확인한 뒤 현재 ID와 버전으로 `llm_wiki_delete`를 호출한다. 같은 ID를 다시 읽어 삭제를 확인한다. 삭제는 영구적이며 기존 접수 재시도로 되돌릴 수 없다.

### 저장과 적용 확인

- `llm_wiki_commit_correction`은 저장 또는 기존 내용 재사용, 저장 항목 재조회와 검증을 함께 수행한다. `saved`·`turnComplete`·`entryId`·`version`을 확인하고 남은 후보를 처리한다. 이 절차에서 판단 문장이나 해시를 다시 제출할 필요는 없다. 조회와 접수만 끝났거나 실패·취소·연결 끊김으로 저장 근거가 없으면 미해결이다.
- **직접 저장 절차**에서는 관련 항목을 읽고 `merge` 또는 `update`를 사용한다. 일치하는 항목이 없을 때만 `categoryPath`와 함께 `remember`를 쓴다. 현재 결정까지 내용이 일치하면 재조회 근거를 남기고 재사용한다. 쓴 항목은 같은 ID로 다시 읽는다. `llm_wiki_validate_capture_completion`에 같은 접수 번호와 후보별 ID·판단 문장·저장 근거를 보내고 `passed=true`를 확인한다. 도구를 쓸 수 없으면 원문과 실제 쓰기·재조회를 대조하고 프로그램 검사를 실행하지 않았다고 밝힌다.
- 직접 검사에 보내는 `reportJson.candidates`는 `id`·`trigger`·`eligible`·`scopeAuthorized`·`sensitive`·`action`·`reason`·`captureChecked`·`relatedFound`·`relatedRead`와 해당하는 `writeTool`·`entryId`·`writeSucceeded`·`existingContentMatches`·`readbackVerified`·`readbackEntryId` 및 근거 참조를 담는다. `expectedContentSha256`은 UTF-8 `SourcePrompt + "\n" + Content`의 SHA-256이다. 새 쓰기의 `writtenAfterUtc`는 쓰기 시작 시각(UTC)이다. 서버가 소유자, 비공개 범위, 저장 내용과 출처 이력을 검사한다. 실패를 고친 뒤 다시 검사한다.
- 실행 목록에서 `memory-capture-completion`을 관리한다. 결정이나 교정이 생겼을 때, 중요한 단계 종료·문맥 압축·최종 응답 전에 같은 후보 목록을 대조한다. 에이전틱 셰이핑의 Detect/Capture에서 확인한 후보를 이 목록에 연결하고 Apply/Verify에서 빠진 처리를 끝낸다. 교정을 마칠 때 `llm_wiki_check_correction_turn`을 사용하는 경로는 `passed`와 검증된 비공개 항목 ID를 확인한다. 산출물의 변경과 기억의 저장 결과는 각각 검증한다.
- 시작 응답 중 첫 블록으로 공통 지침을 동기화한다. 비공개 교정은 두 번째 블록의 `nextAfter`를 따라 확인하고 생략된 항목 본문은 직접 읽는다. 종료 전 `sessionReviewJson`에 각 기준의 현재 버전과 적용 근거 또는 범위 밖인 이유를 넣는다. 최종 진행 보고의 준비·수정 응답에서 `sessionReview.passed=true`를 확인했으면 같은 검사가 끝난 것이다. 일반 작업과 검사 결과가 없는 보고는 `llm_wiki_validate_session_corrections`를 쓴다. 규칙이나 미처리 접수가 바뀌면 다시 검사한다.
- 저장 문제를 진단할 때 `llm_wiki_memory_activity`를 `sinceUtc`와 `turnId`로 좁혀 접수부터 검증까지 살핀다. 미처리 접수와 현재 항목을 대조하고 실패 단계를 재현한 뒤 수정 전후의 실제 저장·재조회·처리 내역을 비교한다. 서버가 받은 요청이 없으면 호스트나 연결 상태를 확인한다. 정상 저장·재사용·정당한 제외, 조회만 끝난 사례, 재조회 누락과 범위를 벗어난 저장을 각각 검사한다. 서버 검사는 접수된 후보의 근거를 다룬다. 빠진 후보를 찾는 일과 호스트가 실제 결과에 기준을 적용하는 일은 별도로 확인한다.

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

## 세션 간 교정의 회상·적용 계약
- 교정의 저장과 다음 실행의 적용을 구분한다. 허용된 영구 교정은 원치 않은 결과·원하는 방향·적용 범위·과잉 일반화 금지·확인할 실제 소비 경로로 포착하고 기존 기억에 병합한다. 단어 하나의 금지로 맥락 교정을 대체하지 않는다.
- 새로운 세션 또는 후속 제작은 현재 프로젝트 결정과 사용자 전체의 표현 선호를 각각 작은 질의로 조회한다. 긴 혼합 질의가 무관한 결과를 반환하면 범주와 핵심어를 좁혀 한 번 정제한다. 기존 항목 ID를 알고 있으면 해당 항목을 읽어 누락을 복구한다. 조회 실패·미반환을 선호 없음으로 해석하지 않는다.
- 적용할 교정마다 기억 ID·최신 내용/버전·적용 대상·실제 수정 근거·검증 상태를 원래 작업 원장에 연결한다. 기억 write/readback만으로 적용 완료를 보고하지 않는다. 창의적인 품질 판단은 실제 원고·화면을 읽어 검토하고, 기계 판정 가능한 조건은 기존 제작 전 검증에 연결한다.
- 생성·배포 등 고비용 실행 전에 현재 입력과 교정 적용 근거가 일치하는지 검사한다. 다음 세션이 원래 대화 없이도 같은 공개 범위 안의 기억을 조회하고 지원 입력에서 정상 사례를 통과하며 이전 실패·권한 확대·자의적 단어 금지를 거부하는지 평가한다. 새 세션 자동 실행을 관측하지 않았다면 새 세션 회상 조회와 실제 자동 준수를 구분한다.
- 재발 시 현재 산출물 수정과 세션 간 적용 결함 수정을 함께 추적한다. 저장 후보만 검사하는 MC-COMP-001을 적용 검증이라고 확대하지 않는다. 정책·기억·참조 실행 장치·실제 제작 경로와 Agent 호스트의 강제 적용 범위를 각각 보고하며 모든 세션의 절대 준수를 주장하지 않는다.
