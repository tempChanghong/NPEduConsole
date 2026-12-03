using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NPEduConsole.Core;

namespace NPEduConsole.App;

public sealed partial class WebsitePolicyView
{
    private enum RuleMode { NoLocalRule, CustomList, NoRestriction }

    private RuleMode _ruleMode;

    private bool NeedsDomain => _ruleMode == RuleMode.CustomList && DraftHostLines().Length == 0;
    private bool KeepEmptyGradeDraft => _ruleMode == RuleMode.NoLocalRule &&
        _scope is { ScopeKind: "GRADE", BeforeHosts.Length: 0 };
    private bool CanEditDomains => _scope is not null && !_reading && !_posting && !_closing &&
        _pending.Value is null && !_downgradeBlocked;

    private string[]? DraftHosts() => _ruleMode switch
    {
        RuleMode.CustomList => DraftHostLines(),
        RuleMode.NoRestriction => [],
        _ => KeepEmptyGradeDraft ? [] : null
    };

    private void SetRuleMode(RuleMode mode)
    {
        _ruleMode = mode;
        InheritRuleMode.IsChecked = mode == RuleMode.NoLocalRule;
        CustomRuleMode.IsChecked = mode == RuleMode.CustomList;
        NoRestrictionRuleMode.IsChecked = mode == RuleMode.NoRestriction;
    }

    private void RuleModeClicked(object? sender, RoutedEventArgs args)
    {
        if (!CanEditDomains) return;
        var mode = sender == CustomRuleMode ? RuleMode.CustomList :
            sender == NoRestrictionRuleMode && _scope?.ScopeKind == "CLASS" ? RuleMode.NoRestriction : RuleMode.NoLocalRule;
        if (mode == _ruleMode) return;
        SetRuleMode(mode);
        EditChanged();
    }

    private void AddDomainClicked(object? sender, RoutedEventArgs args)
    {
        if (!CanEditDomains) return;
        if (GradeDraftToCopy() is { } fromGrade)
            UseGradeDraft(fromGrade);
        else
        {
            SetRuleMode(RuleMode.CustomList);
            EditChanged();
        }

        // Keep bulk paste and individual additions on the same editor.
        if (!string.IsNullOrEmpty(Hosts.Text) && !Hosts.Text.EndsWith('\n') && !Hosts.Text.EndsWith('\r') &&
            Hosts.Text.Length + Environment.NewLine.Length <= Hosts.MaxLength)
            Hosts.Text += Environment.NewLine;
        FocusDomains();
    }

    private void CopyGradeDomainsClicked(object? sender, RoutedEventArgs args)
    {
        if (!CanEditDomains || GradeDraftToCopy() is not { } draft) return;
        UseGradeDraft(draft);
        FocusDomains();
    }

    private void FocusDomains()
    {
        Hosts.BringIntoView();
        Hosts.Focus(NavigationMethod.Tab);
        Hosts.CaretIndex = Hosts.Text?.Length ?? 0;
    }

    private WebsitePolicyEffective? EffectiveClassRule() =>
        _scope is { ScopeKind: "CLASS", Rows: [{ } room] } ? room.Before : null;

    private WebsitePolicyDraft? GradeDraftToCopy()
    {
        if (_ruleMode != RuleMode.NoLocalRule || DraftHostLines().Length != 0) return null;
        if (EffectiveClassRule() is not { Source: "GRADE", BlockedHosts.Length: > 0 } grade) return null;
        var draft = new WebsitePolicyDraft(grade.Rules ?? grade.BlockedHosts.Select(host =>
            new WebsitePolicyRule(host, WebsitePolicyTiming.PeriodAlways)).ToArray(),
            WebsitePolicyTiming.NormalizeUnavailable(grade.UnavailableBehavior));
        return _scope?.TimingSupported == true || !WebsitePolicyTiming.HasTimedContent(draft) ? draft : null;
    }

    private void UseGradeDraft(WebsitePolicyDraft draft)
    {
        _updating = true;
        _hostPeriods.Clear();
        foreach (var rule in draft.Rules)
            _hostPeriods[rule.Host] = WebsitePolicyTiming.TryNormalizePeriod(rule.Period);
        _unavailableBehavior = draft.UnavailableBehavior;
        SetRuleMode(RuleMode.CustomList);
        Hosts.Text = string.Join(Environment.NewLine, draft.Rules.Select(rule => rule.Host));
        _updating = false;
        EditChanged();
    }

    private void UpdateDomainEditor(bool editable)
    {
        bool hasScope = _scope is not null;
        bool isClass = _scope?.ScopeKind == "CLASS";
        bool showsList = _ruleMode == RuleMode.CustomList;
        InheritRuleMode.Content = isClass ? "跟随年级" : "不设年级默认";
        CustomRuleMode.Content = isClass ? "设置本班清单" : "设置年级清单";
        NoRestrictionRuleMode.IsVisible = isClass;
        InheritRuleMode.IsEnabled = CustomRuleMode.IsEnabled = NoRestrictionRuleMode.IsEnabled = AddDomainButton.IsEnabled = hasScope && editable;
        Hosts.IsVisible = HostTips.IsVisible = showsList;
        Hosts.IsEnabled = editable && showsList;
        CopyGradeDomainsButton.IsVisible = GradeDraftToCopy() is not null;
        CopyGradeDomainsButton.IsEnabled = editable;
        RuleModeSummary.Text = _ruleMode switch
        {
            RuleMode.NoRestriction => "本班会覆盖年级规则，清除本项网站访问限制。",
            RuleMode.CustomList when NeedsDomain && isClass => "至少添加一个域名。此清单会替代年级清单。",
            RuleMode.CustomList when NeedsDomain => "至少添加一个域名。",
            RuleMode.CustomList when isClass => "此清单会替代年级清单。",
            RuleMode.CustomList => "",
            _ when !isClass => "当前选择不下发年级默认限制，可点「添加域名」设置。",
            _ when EffectiveClassRule() is { Source: "GRADE" } grade => $"当前跟随年级 · {grade.BlockedHosts.Length} 个禁止域名。",
            _ => "发布后由本班所在年级决定，实际清单可在预览中核对。"
        };
        RuleModeSummary.IsVisible = RuleModeSummary.Text.Length > 0;
    }
}
