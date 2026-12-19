using HaTray.Ha;
using HaTray.Model;
using HaTray.Ui;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace HaTray;

/// <summary>设置窗口里的「通知」页：本机开关、测试通知、已订阅列表、选来源与条件设置。</summary>
internal sealed partial class SettingsWindow
{
    private sealed record Choice(string Value, string Text)
    {
        public override string ToString() => Text;
    }

    private enum NotifPage
    {
        List,
        Source,
        Condition,
    }

    private static readonly Brush ClearBrush = new SolidColorBrush(Colors.Transparent);

    private readonly HashSet<string> _selectedValues = new(StringComparer.Ordinal);
    private readonly List<string> _notifDebugRows = [];
    private NotifPage _notifPage = NotifPage.List;
    private Entity? _notifEntity;
    private string _notifKind = "state";
    private string? _notifError;
    private bool _notifSaving;

    private WrapPanel? _valuesPanel;
    private TextBox? _otherBox;
    private NumberBox? _thresholdBox;
    private NumberBox? _resetBox;
    private AutoSuggestBox? _attributeBox;
    private TextBox? _attributeValueBox;
    private ToggleSwitch? _enabledSwitch;
    private Button? _saveNotifButton;
    private Button? _removeNotifButton;
    private TextBlock? _currentStateText;

    /// <summary>直接跳到通知页的某个实体条件（从主面板详情页或系统通知点击进入）。</summary>
    public void OpenNotificationEntity(Entity entity)
    {
        _tab = SettingsTab.Notifications;
        _notifEntity = entity;
        _notifError = null;
        _notifPage = NotifPage.Condition;
        RenderNav();
        RenderCurrentTab();
    }

    /// <summary>调试用：切到通知页的 list 或 source。</summary>
    public void ShowNotificationsPage(string page)
    {
        _tab = SettingsTab.Notifications;
        _notifPage = page == "source" ? NotifPage.Source : NotifPage.List;
        _notifEntity = null;
        RenderNav();
        RenderCurrentTab();
    }

    /// <summary>条件的一句话表达：= 值、&lt; 阈值、&gt; 阈值、发生 事件。</summary>
    public static string ReminderSummary(Entity e, Presenter? presenter = null)
    {
        var r = e.Tray.Reminder;
        if (r is null)
        {
            return L.T("未订阅", "Not subscribed");
        }

        if (!r.Enabled)
        {
            return L.T("已暂停", "Paused");
        }

        var unit = e.Str("unit_of_measurement") is { Length: > 0 } u ? " " + u : "";
        return r.Kind switch
        {
            "below" => "< " + r.Threshold?.ToString(L.Culture) + unit,
            "above" => "> " + r.Threshold?.ToString(L.Culture) + unit,
            "event" => L.T("发生 ", "Occurs ") + string.Join("、", r.Values.Select(v => FormatValue(e, r.Kind, v, presenter))),
            _ => "= " + string.Join("、", r.Values.Select(v => FormatValue(e, r.Kind, v, presenter))),
        };
    }

    public object NotificationDebugReport => new
    {
        page = _notifPage.ToString(),
        entity = _notifEntity?.EntityId,
        error = FooterStatus.Text,
        current = _currentStateText?.Text,
        kind = _notifKind,
        options = _selectedValues.ToArray(),
        rows = _notifDebugRows,
        subscriptions = _home.Entities.Values.Where(e => e.Tray.Reminder is not null)
            .Select(e => new { e.EntityId, rule = e.Tray.Reminder }),
    };

    private void SubscribeNotifications()
    {
        _home.StructureChanged += OnNotifStructure;
        _home.StatesChanged += OnNotifStates;
        if (_service() is { } svc)
        {
            svc.Changed += UpdateNotifStatus;
        }
    }

    private void UnsubscribeNotifications()
    {
        _home.StructureChanged -= OnNotifStructure;
        _home.StatesChanged -= OnNotifStates;
        if (_service() is { } svc)
        {
            svc.Changed -= UpdateNotifStatus;
        }
    }

    private void RenderNotificationsPage()
    {
        switch (_notifPage)
        {
            case NotifPage.Source:
                ShowNotifSource();
                break;
            case NotifPage.Condition when _notifEntity is { } entity:
                BuildNotifCondition(entity);
                UpdateNotifStatus();
                break;
            default:
                ShowNotifList();
                break;
        }
    }

    private void ShowNotifList()
    {
        _notifPage = NotifPage.List;
        _notifEntity = null;
        _notifKind = "state";
        _selectedValues.Clear();
        _valuesPanel = null;
        _saveNotifButton = _removeNotifButton = null;
        _currentStateText = null;
        _notifDebugRows.Clear();

        var page = PageContainer(L.T("通知", "Notifications"));

        page.Children.Add(SectionTitle(L.T("Windows 通知", "Windows notifications")));
        var receive = InlineToggle(_settings.RemindersEnabled, on =>
        {
            var old = _settings.RemindersEnabled;
            try
            {
                _settings.RemindersEnabled = on;
                _settings.Save();
                _notifError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _settings.RemindersEnabled = old;
                _notifError = L.T("保存失败：", "Couldn't save: ") + ex.Message;
            }

            UpdateNotifStatus();
        });
        page.Children.Add(SettingRow(L.T("接收通知", "Receive notifications"), receive));

        var test = new Button { Content = L.T("发送", "Send"), MinWidth = 88 };
        test.Click += (_, _) =>
        {
            _service()?.Test();
            UpdateNotifStatus();
        };
        page.Children.Add(SettingRow(L.T("测试通知", "Test notification"), test));

        page.Children.Add(SectionDivider());

        var subHead = new Grid();
        subHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        subHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var subTitle = SectionTitle(L.T("已订阅", "Subscriptions"));
        subTitle.VerticalAlignment = VerticalAlignment.Center;
        subHead.Children.Add(subTitle);
        var add = new Button
        {
            Content = L.T("添加提醒", "Add notification"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        add.Click += (_, _) => ShowNotifSource();
        Grid.SetColumn(add, 1);
        subHead.Children.Add(add);
        page.Children.Add(subHead);

        var subscribed = new StackPanel { Spacing = 2 };
        var rows = _home.Entities.Values.Where(e => e.Tray.Reminder is not null)
            .OrderBy(e => Presenter.FullName(e), StringComparer.Create(L.Culture, true)).ToArray();
        var presenter = new Presenter(_home);
        foreach (var e in rows)
        {
            var name = Presenter.FullName(e);
            var summary = ReminderSummary(e, presenter);
            subscribed.Children.Add(ListRow(name, summary, null, () => OpenNotificationEntity(e)));
            _notifDebugRows.Add(name + " " + summary);
        }

        if (rows.Length == 0)
        {
            subscribed.Children.Add(new TextBlock
            {
                Text = L.T("暂无订阅。", "No subscriptions yet."),
                FontSize = 13,
                Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        page.Children.Add(subscribed);
        PageHost.Content = page;
        UpdateNotifStatus();
    }

    private void ShowNotifSource()
    {
        _notifPage = NotifPage.Source;
        _notifEntity = null;
        _saveNotifButton = _removeNotifButton = null;
        _currentStateText = null;

        var page = new StackPanel { Padding = new Thickness(32, 12, 32, 28), Spacing = 12 };
        page.Children.Add(SubpageHeader(L.T("选择设备", "Choose a device"), ShowNotifList));

        var list = new StackPanel { Spacing = 2 };
        var search = new TextBox { PlaceholderText = L.T("搜索设备或实体", "Search devices or entities") };
        search.TextChanged += (_, _) => FillSource(list, search.Text.Trim());
        page.Children.Add(search);
        page.Children.Add(list);
        FillSource(list, "");
        PageHost.Content = page;
        UpdateNotifStatus();
        search.Focus(FocusState.Programmatic);
    }

    private void BuildNotifCondition(Entity e)
    {
        var r = e.Tray.Reminder;
        _selectedValues.Clear();
        if (r is not null)
        {
            foreach (var v in r.Values)
            {
                _selectedValues.Add(v);
            }
        }

        var page = new StackPanel { Padding = new Thickness(32, 12, 32, 28), Spacing = 14 };
        page.Children.Add(SubpageHeader(Presenter.FullName(e), ShowNotifList));

        _currentStateText = new TextBlock
        {
            FontSize = 13,
            Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
            Margin = new Thickness(0, -8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        page.Children.Add(_currentStateText);

        var enabledState = new TextBlock
        {
            Text = (r?.Enabled ?? true) ? L.T("开", "On") : L.T("关", "Off"),
            FontSize = 14,
            Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _enabledSwitch = new ToggleSwitch { IsOn = r?.Enabled ?? true, OnContent = "", OffContent = "", MinWidth = 0 };
        _enabledSwitch.Toggled += (_, _) => enabledState.Text = _enabledSwitch.IsOn ? L.T("开", "On") : L.T("关", "Off");
        page.Children.Add(SettingRow(L.T("启用", "Enabled"), new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { enabledState, _enabledSwitch },
        }));

        var kinds = e.Domain == "event"
            ? new[] { new Choice("event", L.T("事件发生", "Event occurs")) }
            : new[]
            {
                new Choice("state", L.T("= 等于", "= equals")),
                new Choice("below", L.T("< 小于", "< below")),
                new Choice("above", L.T("> 大于", "> above")),
            };
        _notifKind = r?.Kind is { } saved && kinds.Any(k => k.Value == saved)
            ? saved
            : e.Domain == "event" ? "event" : ReminderRule.TryNumber(e.State, out _) ? "below" : "state";

        var kindChips = new WrapPanel();
        void RenderKinds()
        {
            kindChips.Children.Clear();
            foreach (var k in kinds)
            {
                var value = k.Value;
                kindChips.Children.Add(Chip(k.Text, value == _notifKind, () =>
                {
                    _notifKind = value;
                    RenderKinds();
                    ShowConditionFields();
                }));
            }
        }

        RenderKinds();
        page.Children.Add(new StackPanel { Spacing = 6, Children = { FieldLabel(L.T("提醒时机", "Notify when")), kindChips } });

        _valuesPanel = new WrapPanel();
        _otherBox = new TextBox();
        page.Children.Add(new StackPanel { Spacing = 6, Children = { FieldLabel(L.T("值", "Values")), _valuesPanel, _otherBox } });

        _thresholdBox = new NumberBox { Value = r?.Threshold ?? double.NaN };
        _resetBox = new NumberBox { Value = r?.ResetThreshold ?? double.NaN };
        page.Children.Add(new StackPanel { Spacing = 8, Children = { _thresholdBox, _resetBox } });

        _attributeBox = new AutoSuggestBox { PlaceholderText = L.T("不限", "Any") };
        _attributeBox.ItemsSource = e.Attributes
            .Where(a => a.Key is not ("event_type" or "friendly_name" or "icon") && ReminderRule.Scalar(a.Value) is not null)
            .Select(a => a.Key).ToArray();
        _attributeBox.Text = r?.Attribute ?? "";
        _attributeBox.TextChanged += (_, _) =>
        {
            if (_attributeValueBox is not null)
            {
                _attributeValueBox.PlaceholderText = ReminderRule.Scalar(e.Attributes[_attributeBox.Text]) ?? "";
            }
        };
        _attributeValueBox = new TextBox { Text = r?.AttributeValue ?? "" };
        page.Children.Add(new StackPanel { Spacing = 6, Children = { _attributeBox, _attributeValueBox } });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        _saveNotifButton = new Button
        {
            Content = L.T("保存", "Save"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            MinWidth = 92,
        };
        _saveNotifButton.Click += async (_, _) => await SaveNotifAsync(false);
        _removeNotifButton = new Button { Content = L.T("取消订阅", "Unsubscribe"), MinWidth = 92 };
        _removeNotifButton.Click += async (_, _) => await SaveNotifAsync(true);
        buttons.Children.Add(_saveNotifButton);
        buttons.Children.Add(_removeNotifButton);
        page.Children.Add(buttons);

        PageHost.Content = page;
        ShowConditionFields();
    }

    private StackPanel SubpageHeader(string title, Action onBack)
    {
        var p = Palette.For(Root.ActualTheme);
        var back = new Button
        {
            Style = (Style)Application.Current.Resources["MacButtonStyle"],
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Content = Mdi.Icon("arrow-left", 18, p.Text1),
        };
        ToolTipService.SetToolTip(back, L.T("返回", "Back"));
        back.Click += (_, _) => onBack();

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(-6, 0, 0, 4),
            Children =
            {
                back,
                new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    private IEnumerable<Entity> VisibleNotifEntities() =>
        _home.Entities.Values.Where(e => e.InRegistry && !e.Hidden && (!e.Disabled || e.Tray.Reminder is not null));

    private void FillSource(StackPanel into, string filter)
    {
        into.Children.Clear();
        _notifDebugRows.Clear();
        var areas = _home.Areas.ToDictionary(a => a.Id);
        var presenter = new Presenter(_home);
        var searching = filter.Length > 0;
        var matching = VisibleNotifEntities()
            .Select(e => (Entity: e, Area: AreaNameOf(e.AreaId, areas)))
            .Where(x => MatchesFilter(x.Entity, x.Area, filter))
            .ToArray();

        foreach (var area in matching.GroupBy(x => x.Area).OrderBy(g => g.Key, StringComparer.Create(L.Culture, true)))
        {
            var content = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 10) };
            foreach (var device in area.GroupBy(x => x.Entity.Device)
                         .OrderBy(g => g.Key is null ? 1 : 0)
                         .ThenBy(g => g.Key?.Name ?? "", StringComparer.Create(L.Culture, true)))
            {
                var entities = device.Select(x => x.Entity)
                    .OrderBy(e => Presenter.EntityName(e) ?? "", StringComparer.Create(L.Culture, true)).ToArray();
                if (entities.Length == 1)
                {
                    var e = entities[0];
                    var name = Presenter.EntityName(e) ?? Presenter.FullName(e);
                    content.Children.Add(ListRow(name, device.Key?.Name, presenter.StateText(e), () => OpenNotificationEntity(e)));
                    _notifDebugRows.Add(area.Key + " / " + name);
                    continue;
                }

                var rows = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 6) };
                foreach (var e in entities)
                {
                    var name = Presenter.EntityName(e) ?? Presenter.FullName(e);
                    rows.Children.Add(ListRow(name, null, presenter.StateText(e), () => OpenNotificationEntity(e)));
                    _notifDebugRows.Add(area.Key + " / " + (device.Key?.Name ?? "") + " / " + name);
                }

                content.Children.Add(new Expander
                {
                    Header = GroupHeader(device.Key?.Name ?? L.T("没有设备", "No device"), entities.Length, 13, 0.9),
                    Content = rows,
                    IsExpanded = searching,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 1, 0, 1),
                });
            }

            _notifDebugRows.Add("区域 " + area.Key + "（" + area.Count() + "）");
            into.Children.Add(new Expander
            {
                Header = GroupHeader(area.Key, area.Count(), 14, 1),
                Content = content,
                IsExpanded = searching,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4),
            });
        }

        if (matching.Length == 0)
        {
            into.Children.Add(new TextBlock
            {
                Text = L.T("没有匹配的设备。", "No matching devices."),
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private void ShowConditionFields()
    {
        if (_notifEntity is not { } e || _valuesPanel is null)
        {
            return;
        }

        var numeric = _notifKind is "below" or "above";
        var events = _notifKind == "event";
        _valuesPanel.Visibility = numeric ? Visibility.Collapsed : Visibility.Visible;
        SetVisible(_otherBox, _notifKind == "state");
        SetVisible(_thresholdBox, numeric);
        SetVisible(_resetBox, numeric);
        SetVisible(_attributeBox, events);
        SetVisible(_attributeValueBox, events);
        _notifDebugRows.Clear();

        if (numeric)
        {
            var unit = e.Str("unit_of_measurement") is { Length: > 0 } u ? "（" + u + "）" : "";
            _thresholdBox!.Header = L.T("阈值", "Threshold") + unit;
            _resetBox!.Header = _notifKind == "below" ? L.T("恢复 ≥", "Reset ≥") : L.T("恢复 ≤", "Reset ≤");
            _notifDebugRows.Add(_notifKind + " " + _thresholdBox.Value);
            return;
        }

        _otherBox!.Header = events ? null : L.T("其他状态值（可选）", "Other state value (optional)");
        _attributeBox!.Header = L.T("事件属性（可选）", "Event attribute (optional)");
        _attributeValueBox!.Header = L.T("属性值", "Attribute value");

        _valuesPanel.Children.Clear();
        IEnumerable<string> options = events ? e.EventTypes : e.StateOptions;
        if (!events && e.Domain is "binary_sensor" or "switch" or "input_boolean" or "update")
        {
            options = options.Concat(["on", "off"]);
        }

        if (!events && e.HasState && e.State is not ("unknown" or "unavailable"))
        {
            options = options.Append(e.State);
        }

        var presenter = new Presenter(_home);
        foreach (var value in options.Concat(_selectedValues).Distinct(StringComparer.Ordinal))
        {
            var v = value;
            var text = events ? presenter.AttrText(e, "event_type", v) : presenter.StateText(e, v);
            _valuesPanel.Children.Add(Chip(text, _selectedValues.Contains(v), () =>
            {
                if (!_selectedValues.Remove(v))
                {
                    _selectedValues.Add(v);
                }

                ShowConditionFields();
            }));
            _notifDebugRows.Add(text);
        }

        if (_valuesPanel.Children.Count == 0)
        {
            _valuesPanel.Children.Add(new TextBlock
            {
                Text = L.T("这个实体没有可选的值，可以填在下面。", "This entity has no listed values. Enter one below."),
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private async Task SaveNotifAsync(bool remove)
    {
        if (_notifSaving || _notifEntity is not { } e || _backend() is not { IsAdmin: true, Status: ConnectionStatus.Connected } backend)
        {
            return;
        }

        _notifError = null;
        ReminderRule? rule = null;
        if (!remove)
        {
            var kind = _notifKind;
            var numeric = kind is "below" or "above";
            var values = _selectedValues.ToList();
            if (kind == "state" && _otherBox?.Text.Trim() is { Length: > 0 } other)
            {
                values.Add(other);
            }

            var threshold = _thresholdBox?.Value ?? double.NaN;
            var reset = _resetBox?.Value ?? double.NaN;
            if ((numeric && !double.IsFinite(threshold)) || (!numeric && values.Count == 0))
            {
                _notifError = L.T("请选择目标状态或填写有效阈值。", "Select target states or enter a valid threshold.");
            }

            if (numeric && !double.IsNaN(reset) && (!double.IsFinite(reset) ||
                (kind == "below" ? reset < threshold : reset > threshold)))
            {
                _notifError = L.T("恢复阈值必须在阈值的另一侧。", "The reset threshold must be on the recovery side of the threshold.");
            }

            var attribute = kind == "event" && _attributeBox?.Text.Trim() is { Length: > 0 } field ? field : null;
            if (attribute is not null && _attributeValueBox?.Text is not { Length: > 0 })
            {
                _notifError = L.T("请填写事件属性值。", "Enter the event attribute value.");
            }

            if (_notifError is not null)
            {
                UpdateNotifStatus();
                return;
            }

            rule = new ReminderRule(kind, [.. values.Distinct(StringComparer.Ordinal)], numeric ? threshold : null,
                numeric && double.IsFinite(reset) ? reset : null, attribute,
                attribute is not null ? _attributeValueBox!.Text : null, _enabledSwitch?.IsOn ?? true);
        }

        _notifSaving = true;
        UpdateNotifStatus();
        try
        {
            var options = e.Tray with { Reminder = rule };
            await backend.SetTrayOptionsAsync(e.EntityId, options);
            e.Tray = options;
            _home.NotifyStructureChanged();
        }
        catch (Exception ex) when (ex is HaCommandException or IOException or TimeoutException or InvalidOperationException)
        {
            _notifError = L.T("保存订阅失败：", "Couldn't save subscription: ") + ex.Message;
        }
        finally
        {
            _notifSaving = false;
        }

        if (_notifError is null)
        {
            ShowNotifList();
        }
        else
        {
            UpdateNotifStatus();
        }
    }

    private void OnNotifStructure()
    {
        if (_tab != SettingsTab.Notifications)
        {
            return;
        }

        if (_notifPage == NotifPage.List)
        {
            ShowNotifList();
        }
        else
        {
            UpdateNotifStatus();
        }
    }

    private void OnNotifStates(IReadOnlyCollection<string> ids)
    {
        if (_tab == SettingsTab.Notifications && _notifEntity is not null && ids.Contains(_notifEntity.EntityId))
        {
            UpdateNotifStatus();
        }
    }

    private void UpdateNotifStatus()
    {
        if (_tab != SettingsTab.Notifications)
        {
            return;
        }

        var backend = _backend();
        var editable = !_notifSaving && _notifEntity?.InRegistry == true && backend is { IsAdmin: true, Status: ConnectionStatus.Connected };
        if (_saveNotifButton is not null)
        {
            _saveNotifButton.IsEnabled = editable;
        }

        if (_removeNotifButton is not null)
        {
            _removeNotifButton.IsEnabled = editable && _notifEntity?.Tray.Reminder is not null;
        }

        if (_currentStateText is not null && _notifEntity is { } e)
        {
            _currentStateText.Text = new Presenter(_home).StateText(e);
        }

        var msg = _notifError ?? _service()?.Error ?? (backend?.Status != ConnectionStatus.Connected
            ? L.T("未连接到 Home Assistant", "Not connected to Home Assistant")
            : backend.IsAdmin ? "" : L.T("保存提醒需要 Home Assistant 管理员权限。", "Saving notifications requires Home Assistant administrator access."));
        SetFooterStatus(msg, error: _notifError is not null || _service()?.Error is not null);
    }

    private static Border ListRow(string title, string? subtitle, string? trailing, Action click)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (subtitle is { Length: > 0 })
        {
            text.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap });
        }

        grid.Children.Add(text);
        if (trailing is { Length: > 0 })
        {
            var value = new TextBlock
            {
                Text = trailing,
                FontSize = 12,
                Opacity = 0.6,
                MaxWidth = 150,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
        }

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 1, 0, 1),
            CornerRadius = new CornerRadius(6),
            Background = ClearBrush,
        };
        row.Tapped += (_, _) => click();
        row.PointerEntered += (_, _) => row.Background = ResourceBrush("SubtleFillColorSecondaryBrush", 0x14FFFFFF);
        row.PointerExited += (_, _) => row.Background = ClearBrush;
        return row;
    }

    private static Border Chip(string text, bool selected, Action click)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (selected)
        {
            content.Children.Add(Mdi.Icon("check", 12, ResourceBrush("TextOnAccentFillColorPrimaryBrush", 0xFFFFFFFF)));
        }

        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = selected ? ResourceBrush("TextOnAccentFillColorPrimaryBrush", 0xFFFFFFFF) : ResourceBrush("TextFillColorPrimaryBrush", 0xFF000000),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var chip = new Border
        {
            Child = content,
            Padding = new Thickness(10, 5, 12, 5),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = selected ? ResourceBrush("AccentFillColorDefaultBrush", 0xFF0067C0) : ResourceBrush("ControlFillColorDefaultBrush", 0x11000000),
            BorderBrush = selected ? ResourceBrush("AccentFillColorDefaultBrush", 0xFF0067C0) : ResourceBrush("ControlStrokeColorDefaultBrush", 0x22000000),
        };
        chip.Tapped += (_, _) => click();
        return chip;
    }

    private static StackPanel GroupHeader(string text, int count, double size, double opacity)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Opacity = opacity, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = count.ToString(L.Culture), FontSize = 12, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
        return header;
    }

    private static TextBlock FieldLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
    };

    private static void SetVisible(UIElement? control, bool visible)
    {
        if (control is not null)
        {
            control.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static string AreaNameOf(string? id, Dictionary<string, Area> areas) =>
        id is { Length: > 0 } && areas.TryGetValue(id, out var area) ? area.Name : L.T("未分配区域", "Unassigned");

    private static bool MatchesFilter(Entity e, string area, string filter) =>
        filter.Length == 0 || new[] { Presenter.EntityName(e), Presenter.FullName(e), e.Device?.Name, area, e.EntityId }
            .Any(v => v is { Length: > 0 } && v.Contains(filter, StringComparison.CurrentCultureIgnoreCase));

    private static string FormatValue(Entity e, string kind, string value, Presenter? presenter) => presenter is null
        ? value
        : kind == "event" ? presenter.AttrText(e, "event_type", value) : presenter.StateText(e, value);
}
