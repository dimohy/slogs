using Microsoft.AspNetCore.Components;
using Slogs.Data;

namespace Slogs.Components;

public abstract class LocalizedComponent : ComponentBase
{
    [CascadingParameter]
    protected UiText Ui { get; set; } = UiText.Default;
}
