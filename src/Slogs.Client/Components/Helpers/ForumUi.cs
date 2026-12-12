using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.JSInterop;
using Slogs.Data;

namespace Slogs.Components.Helpers;

internal static class ForumUi
{
    public static async Task<ForumWriteResult> SendAsync<T>(
        IJSRuntime js, string path, T value, JsonTypeInfo<T> typeInfo)
    {
        var input = JsonSerializer.Serialize(value, typeInfo);
        string result;
        try
        {
            result = await js.InvokeAsync<string>("slogsForum.send", path, input);
        }
        catch (JSDisconnectedException)
        {
            return new(null, "requestFailed");
        }
        return JsonSerializer.Deserialize(result, SlogsJsonSerializerContext.Default.ForumWriteResult)
            ?? throw new InvalidOperationException("The forum returned an empty command result.");
    }

    public static string Error(UiText ui, string? error) => ui[error switch
    {
        "unauthenticated" => "로그인한 뒤 다시 시도해 주세요.",
        "forbidden" => "이 작업을 할 권한이 없습니다.",
        "closed" => "운영팀이 닫은 대화입니다.",
        "editConflict" => "다른 곳에서 이 글을 수정했습니다. 지금 입력한 내용을 복사한 뒤 다시 열어 주세요.",
        "missing" => "글이나 답글을 찾을 수 없습니다.",
        "invalidReply" => "이 글의 다른 답글을 선택해 주세요.",
        "invalidLog" => "연결할 공개 슬로그의 주소를 확인해 주세요.",
        "invalidBoard" => "올릴 게시판을 선택해 주세요.",
        "invalidText" => "제목과 본문을 입력하고 글자 수를 확인해 주세요.",
        _ => "요청을 처리하지 못했습니다. 잠시 후 다시 시도해 주세요."
    }];

    public static string BoardTitle(UiText ui, string key) =>
        ui[ForumBoards.Find(key)?.Title ?? "운영 공지"];

    public static string Time(UiText ui, DateTime value)
    {
        var local = value.ToUniversalTime().AddHours(9);
        var days = (DateTime.UtcNow.AddHours(9).Date - local.Date).Days;
        var (recent, older) = ui.Language switch
        {
            PostLanguages.Korean => ("M월 d일", "yyyy년 M월 d일"),
            PostLanguages.Japanese or PostLanguages.SimplifiedChinese => ("M月d日", "yyyy年M月d日"),
            _ => ("MMM d", "MMM d, yyyy")
        };
        return local.ToString(days == 0 ? "HH:mm" : days < 365 ? recent : older, CultureInfo.InvariantCulture);
    }
}
