using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TermFold.Data;

namespace TermFold.Desktop;

internal sealed class RegionLaunchCancelledException : OperationCanceledException { }

public partial class MainWindow
{
    internal sealed class ToolRegionDraft(ToolProfile tool, bool isDiscovered)
    {
        public ToolProfile Tool { get; } = tool;
        public bool IsDiscovered { get; } = isDiscovered;
        public bool Enabled { get; set; } = RegionGuard.IsCheckEnabled(tool);
        public List<string> AllowedRegions { get; } = [.. RegionGuard.GetAllowedRegions(tool)];

        public ToolProfile? GetUpdate()
        {
            var regions = AllowedRegions.Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim().ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var toggleChanged = Enabled != RegionGuard.IsCheckEnabled(Tool);
            var regionsChanged = !regions.SequenceEqual(RegionGuard.GetAllowedRegions(Tool));
            if (!toggleChanged && !regionsChanged)
            {
                return null;
            }

            // Leave untouched overrides null so they still follow the preset.
            var updated = Tool.Clone();
            if (toggleChanged)
            {
                updated.RegionCheckEnabled = Enabled;
            }
            if (regionsChanged)
            {
                updated.AllowedRegions = regions;
            }
            return updated;
        }
    }

    private Task VerifyRegionForLaunchAsync(TermFold.Protocol.LaunchSpec spec) =>
        VerifyRegionForLaunchAsync(RegionGuard.ResolveTool(_tools, spec.ToolId, spec.Executable), spec.Environment);

    private async Task VerifyRegionForLaunchAsync(ToolProfile? tool, IReadOnlyDictionary<string, string> environment)
    {
        try
        {
            await RegionGuard.VerifyLaunchAsync(tool, environment, _windowClosedCts.Token);
        }
        catch (RegionCheckException error)
        {
            // A launch can originate in a modal tool, layout or worktree dialog.
            Window owner = OwnedWindows.OfType<FormDialog>().LastOrDefault(w => w.IsVisible) ?? (Window)this;
            var dialog = new FormDialog(Localization.Strings.T("RegionGuard.BlockedTitle"), 520);
            var reason = error.Failure switch
            {
                RegionCheckFailure.EmptyAllowlist => Localization.Strings.T("RegionGuard.EmptyAllowlist"),
                RegionCheckFailure.InvalidProxy => Localization.Strings.T("RegionGuard.InvalidProxy"),
                RegionCheckFailure.Timeout => Localization.Strings.T("RegionGuard.Timeout"),
                RegionCheckFailure.NotAllowed => Localization.Strings.F("RegionGuard.NotAllowed",
                    error.DetectedRegion, string.Join(", ", error.AllowedRegions)),
                _ => Localization.Strings.T("RegionGuard.ProbeFailed")
            };
            dialog.Note(Localization.Strings.F("RegionGuard.Blocked", error.ToolName, reason));

            var cancel = new Button { Content = Localization.Strings.T("Dialog.Cancel") };
            var skip = new Button { Content = Localization.Strings.T("RegionGuard.SkipOnce") };
            var settings = new Button
            {
                Content = Localization.Strings.T("RegionGuard.OpenSettings"), ButtonType = ButtonType.Primary
            };
            var openSettings = false;
            cancel.Click += (_, _) => dialog.Close(false);
            skip.Click += (_, _) => dialog.Close(true);
            settings.Click += (_, _) =>
            {
                openSettings = true;
                dialog.Close(false);
            };
            dialog.Add(new StackPanel
            {
                Spacing = 8, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { cancel, skip, settings }
            });

            if (await dialog.ShowDialog<bool>(owner))
            {
                return;
            }
            if (openSettings)
            {
                await ShowRegionSettingsAsync(owner);
            }
            // Unwind multi-pane launches through their existing partial-session cleanup.
            throw new RegionLaunchCancelledException();
        }
    }

    private async void RegionGuardClick(object? s, RoutedEventArgs e) => await Guard(() => ShowRegionSettingsAsync(this));

    private async Task ShowRegionSettingsAsync(Window owner)
    {
        var d = new FormDialog(Localization.Strings.T("RegionGuard.Title"), 620);
        var expBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 250, 173, 20)),
            Background = new SolidColorBrush(Color.FromArgb(35, 250, 173, 20)),
            Padding = new Thickness(8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = Localization.Strings.T("RegionGuard.ExperimentalBadge"),
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#FAAD14"))
            }
        };
        d.Add(expBadge);
        d.Note(Localization.Strings.T("RegionGuard.Description"));

        var english = string.Equals(_settings.Language, "en-US", StringComparison.OrdinalIgnoreCase);
        var discoveredTools = RegionGuard.DiscoverMissingAiClis(_tools);
        var drafts = _tools.Select(t => new ToolRegionDraft(t, false))
            .Concat(discoveredTools.Select(t => new ToolRegionDraft(t, true))).ToList();

        if (drafts.Count == 0)
        {
            d.Note(Localization.Strings.T("RegionGuard.EmptyTools"));
        }
        else
        {
            var cardList = new StackPanel { Spacing = 12 };
            foreach (var draft in drafts)
            {
                cardList.Children.Add(BuildRegionGuardCard(draft, english));
            }
            var scroll = new ScrollViewer
            {
                MaxHeight = 460,
                Content = cardList
            };
            d.Add(scroll);
        }

        d.Actions(() =>
        {
            var added = false;
            foreach (var draft in drafts)
            {
                if (draft.GetUpdate() is not { } updated)
                {
                    continue;
                }
                _store.SaveTool(updated);
                var idx = _tools.FindIndex(x => x.Id == updated.Id);
                if (idx >= 0)
                {
                    _tools[idx] = updated;
                }
                else
                {
                    _tools.Add(updated);
                    added = true;
                }
            }
            if (added)
            {
                RenderNavigation();
            }
            if (drafts.Count > 0)
            {
                Notice(Localization.Strings.T("RegionGuard.Saved"));
            }
            return Task.CompletedTask;
        }, Localization.Strings.T("Dialog.Save"));

        await d.ShowDialog<bool>(owner);
    }

    private static Control BuildRegionGuardCard(ToolRegionDraft draft, bool english)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(44, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(16, 128, 128, 128)),
            Padding = new Thickness(14, 12)
        };

        var root = new StackPanel { Spacing = 8 };

        // Header: color dot + tool name on left, toggle switch + label on right
        var header = new DockPanel { LastChildFill = true };
        var toggle = new AtomUI.Desktop.Controls.ToggleSwitch
        {
            IsChecked = draft.Enabled,
            VerticalAlignment = VerticalAlignment.Center
        };
        var toggleLabel = new TextBlock
        {
            Text = Localization.Strings.T("RegionGuard.DetectToggle"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        var rightToggle = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { toggle, toggleLabel }
        };
        DockPanel.SetDock(rightToggle, Dock.Right);
        header.Children.Add(rightToggle);

        var dotColor = Color.TryParse(draft.Tool.Color, out var parsed) ? parsed : Color.Parse("#7C8CFF");
        var sourceBadge = new TextBlock
        {
            Text = Localization.Strings.T(draft.IsDiscovered ? "RegionGuard.SourceDiscovered" : "RegionGuard.SourcePreset"),
            FontSize = 11,
            Classes = { "secondary", "status" },
            VerticalAlignment = VerticalAlignment.Center
        };
        var leftTitle = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(dotColor), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = draft.Tool.Name, FontWeight = FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center },
                sourceBadge
            }
        };
        header.Children.Add(leftTitle);
        root.Children.Add(header);

        // Chips + search input + suggestions container
        var chipsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        var suggestionsPanel = new WrapPanel { Orientation = Orientation.Horizontal, IsVisible = false };
        var searchBox = new LineEdit
        {
            PlaceholderText = Localization.Strings.T("RegionGuard.SearchHint"),
            InnerLeftContent = ThemeTokens.Icon(AntDesignIconKind.SearchOutlined)
        };

        var disclosure = new TextBlock
        {
            Text = Localization.Strings.T("RegionGuard.Providers"),
            TextWrapping = TextWrapping.Wrap,
            Classes = { "secondary", "status" },
            IsVisible = draft.Enabled
        };
        var bodyStack = new StackPanel
        {
            Spacing = 8,
            IsEnabled = draft.Enabled,
            Opacity = draft.Enabled ? 1.0 : 0.55,
            Children = { disclosure, chipsPanel, searchBox, suggestionsPanel }
        };

        void RefreshChips()
        {
            chipsPanel.Children.Clear();
            chipsPanel.IsVisible = draft.AllowedRegions.Count > 0;
            foreach (var code in draft.AllowedRegions.ToList())
            {
                var removeBtn = new Button
                {
                    Content = "×",
                    ButtonType = ButtonType.Text,
                    SizeType = CustomizableSizeType.Small,
                    Padding = new Thickness(4, 0),
                    MinWidth = 18,
                    VerticalAlignment = VerticalAlignment.Center
                };
                removeBtn.Click += (_, _) =>
                {
                    draft.AllowedRegions.RemoveAll(r => string.Equals(r, code, StringComparison.OrdinalIgnoreCase));
                    RefreshChips();
                    RefreshSuggestions();
                };

                var chipContent = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = RegionGuard.DisplayLabel(code, english),
                            FontSize = 12,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        removeBtn
                    }
                };

                var chip = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(90, 56, 132, 255)),
                    Background = new SolidColorBrush(Color.FromArgb(40, 56, 132, 255)),
                    Padding = new Thickness(8, 2, 4, 2),
                    Margin = new Thickness(0, 0, 6, 4),
                    Child = chipContent
                };
                chipsPanel.Children.Add(chip);
            }
        }

        void RefreshSuggestions()
        {
            suggestionsPanel.Children.Clear();
            var query = searchBox.Text?.Trim();
            if (string.IsNullOrEmpty(query))
            {
                suggestionsPanel.IsVisible = false;
                return;
            }
            var matches = RegionGuard.Search(query)
                .Where(r => !draft.AllowedRegions.Contains(r.Code, StringComparer.OrdinalIgnoreCase))
                .Take(8)
                .ToList();
            suggestionsPanel.IsVisible = matches.Count > 0;
            foreach (var entry in matches)
            {
                var addBtn = new Button
                {
                    Content = RegionGuard.DisplayLabel(entry.Code, english),
                    SizeType = CustomizableSizeType.Small,
                    Margin = new Thickness(0, 0, 6, 4)
                };
                addBtn.Click += (_, _) =>
                {
                    if (!draft.AllowedRegions.Contains(entry.Code, StringComparer.OrdinalIgnoreCase))
                        draft.AllowedRegions.Add(entry.Code);
                    searchBox.Text = "";
                    RefreshChips();
                    RefreshSuggestions();
                };
                suggestionsPanel.Children.Add(addBtn);
            }
        }

        searchBox.TextChanged += (_, _) => RefreshSuggestions();
        toggle.IsCheckedChanged += (_, _) =>
        {
            draft.Enabled = toggle.IsChecked == true;
            disclosure.IsVisible = draft.Enabled;
            bodyStack.IsEnabled = draft.Enabled;
            bodyStack.Opacity = draft.Enabled ? 1.0 : 0.55;
        };

        RefreshChips();
        root.Children.Add(bodyStack);

        // Preset default hint
        var (presetEnabled, presetRegions) = RegionGuard.GetPresetDefault(draft.Tool);
        var presetText = presetEnabled
            ? Localization.Strings.F("RegionGuard.PresetOnFmt", string.Join(", ", presetRegions.Select(c => RegionGuard.DisplayLabel(c, english))))
            : Localization.Strings.T("RegionGuard.PresetOff");
        root.Children.Add(new TextBlock
        {
            Text = presetText,
            FontSize = 12,
            Classes = { "secondary", "status" }
        });

        card.Child = root;
        return card;
    }
}
