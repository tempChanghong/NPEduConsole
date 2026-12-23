using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class TeacherAllocationView
{

    private static int[] RequiredRetryPins(PendingRequest request)
    {
        if (request.Draft.Mode != "LOCAL_PIN" || request.Draft.ArchivedCorrection) return [];
        var newAccounts = request.Preview.Changes.Where(row => row.Action == "ADD" && row.WorkspaceId is null)
            .Select(row => row.Path).ToHashSet(StringComparer.Ordinal);
        return Enumerable.Range(0, request.Draft.Teachers.Length).Where(index => newAccounts.Contains($"teachers[{index}]")).ToArray();
    }

    private async Task RetryOriginalAsync(PendingRequest request)
    {
        if (_inline is not null) return;
        var pinRows = RequiredRetryPins(request);
        if (pinRows.Length == 0)
        {
            await SubmitAsync(request, request.Draft);
            return;
        }
        // A late original response may have become authoritative since the previous check.
        await RunAsync(() => VerifyAsync(request));
        if (_closed || !_retryMissingReceipt || Pending?.Id != request.Id) return;

        if (_inline is not null || !IsEffectivelyVisible) return;
        var original = request.Draft;
        var inputs = new List<(int Index, TextBox Input)>();
        OpenInline(AllocationSave, "补填初始 PIN", "请重新填写以下新账号的初始 PIN。若原请求已生效，学校会返回原回执，先前的 PIN 仍然有效。",
            "按原编号重试", RetryAsync);
        foreach (var index in pinRows)
        {
            var teacher = original.Teachers[index];
            var name = $"{teacher.Name}（{teacher.Username}）";
            var input = new TextBox { PasswordChar = '●', MaxLength = 8, PlaceholderText = "4 至 8 位数字" };
            AutomationProperties.SetName(input, $"重新输入 {name} 的初始 PIN");
            AllocationInlineFields.Children.Add(new TextBlock { Text = name, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            AllocationInlineFields.Children.Add(input);
            inputs.Add((index, input));
        }

        FocusLater(inputs[0].Input);

        async Task RetryAsync()
        {
            if (_closed || _busy || !_retryMissingReceipt || Pending?.Id != request.Id) return;
            foreach (var (_, input) in inputs)
            {
                if (input.Text is { Length: >= 4 and <= 8 } pin && pin.All(char.IsAsciiDigit)) continue;
                AllocationInlineIssue.Text = "请为每个新账号填写 4 至 8 位数字的初始 PIN。";
                input.BringIntoView();
                input.Focus();
                return;
            }
            var teachers = original.Teachers.ToArray();
            foreach (var (index, input) in inputs) teachers[index] = teachers[index] with { Pin = input.Text };
            DismissInline(restoreFocus: false);
            await SubmitAsync(request, original with { Teachers = teachers });
            if (_closed || _inline is not null || _discard) return;
            if (Pending?.Id == request.Id) FocusLater(_retryMissingReceipt ? AllocationSave : AllocationVerify);
            else if (_stage == Stage.Review) FocusLater(AllocationEdit);
        }
    }
}
