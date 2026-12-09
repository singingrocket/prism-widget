using Duskmark.Audio;
using Duskmark.Notifications;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;

namespace Duskmark;

/// <summary>
/// The foldable rail and its side panel. Elements tagged "wide" show only when unfolded, "narrow" only when folded.
/// The side panel opens on whichever side of the rail has room, and stays open until its icon is clicked again.
/// </summary>
public sealed partial class MainWindow
{
    private const double RailFoldedWidth = 64;
    private const double RailUnfoldedWidth = 320;
    private const double InlineListMaxHeight = 460;

    private string? _panelSection;
    private int _panelShift;

    private bool PanelOpen => _panelSection is not null;

    private void InitializeRail() => ApplyRailMode();

    private void ApplyRailMode()
    {
        bool wide = _settings.RailExpanded;
        if (wide && PanelOpen)
        {
            ClosePanel();
        }
        Rail.Width = wide ? RailUnfoldedWidth : RailFoldedWidth;
        ApplyTags(Rail, wide);
        PlacePanelContent(inline: wide);

        // Unfolded: only the clock, follow-ups, notifications, settings and battery, so the lists get the room.
        var railRows = wide ? Visibility.Collapsed : Visibility.Visible;
        foreach (var row in new FrameworkElement[]
        {
            TodaySection, NotificationsHeader, FollowUpsButton, HistoryRailButton,
            AudioSection, SpectrumButton, WindowSection, OnTopRailButton, MoveAwayRailButton, ClickThroughRailButton,
        })
        {
            row.Visibility = railRows;
        }
        TodaySection.Visibility = AudioSection.Visibility = WindowSection.Visibility = Visibility.Collapsed;
        SpectrumStrip.Visibility = !wide && _settings.SpectrumSource != AudioSource.Off ? Visibility.Visible : Visibility.Collapsed;
        FoldGlyph.Glyph = wide ? "\uE76B" : "\uE76C";
        ToolTipService.SetToolTip(FoldButton, wide ? "Fold" : "Unfold");
        BatteryBadge.Orientation = wide ? Orientation.Horizontal : Orientation.Vertical;
        BatteryBadge.HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        BatteryBadge.Margin = new Thickness(wide ? 6 : 0, 0, 0, 0);
        ApplySpectrumLayout(narrow: !wide);
        UpdateRailSwitches();
        UpdateRailBadges();
        if (Root.XamlRoot is not null)
        {
            ResizeToContent();
        }
    }

    /// <summary>Moves the follow-ups and notifications between the side panel and the unfolded rail.</summary>
    private void PlacePanelContent(bool inline)
    {
        if (inline && InlineHost.Child != PanelContent)
        {
            SidePanel.Child = null;
            InlineHost.Child = PanelContent;
            PanelScroll.MaxHeight = InlineListMaxHeight;
            PanelContent.Margin = new Thickness(4, 0, 0, 0);
        }
        else if (!inline && SidePanel.Child != PanelContent)
        {
            InlineHost.Child = null;
            SidePanel.Child = PanelContent;
            PanelScroll.ClearValue(FrameworkElement.MaxHeightProperty);
            PanelContent.Margin = new Thickness(0);
        }
        _notificationsExpanded = inline || PanelOpen;
        RenderNotifications();
    }

    private static void ApplyTags(DependencyObject element, bool wide)
    {
        if (element is FrameworkElement fe && fe.Tag is string tag)
        {
            if (tag == "wide")
            {
                fe.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (tag == "narrow")
            {
                fe.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        switch (element)
        {
            case Panel panel:
                foreach (var child in panel.Children)
                {
                    ApplyTags(child, wide);
                }
                break;
            case Border { Child: DependencyObject child }:
                ApplyTags(child, wide);
                break;
            case ContentControl { Content: DependencyObject content }:
                ApplyTags(content, wide);
                break;
        }
    }

    private void FoldButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.RailExpanded = !_settings.RailExpanded;
        _settings.Save();
        ApplyRailMode();
    }

    /// <summary>Counts on the rail: pills when unfolded, small dots on the icons when folded.</summary>
    private void UpdateRailBadges()
    {
        bool wide = _settings.RailExpanded;
        int notifications = _notificationAccess == NotificationAccess.Allowed ? _notifications.Count : 0;
        string notificationsText = notifications > 99 ? "99+" : notifications.ToString();
        NotifCountText.Text = notificationsText;
        NotifDotText.Text = notificationsText;
        NotifCount.Visibility = wide && notifications > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotifDot.Visibility = !wide && notifications > 0 ? Visibility.Visible : Visibility.Collapsed;

        int followUps = _followUps.Items.Count;
        FollowUpDotText.Text = followUps.ToString();
        FollowUpBadge.Visibility = wide && followUps > 0 ? Visibility.Visible : Visibility.Collapsed;
        FollowUpDot.Visibility = !wide && followUps > 0 ? Visibility.Visible : Visibility.Collapsed;
        FollowUpsButton.Background = RailItemBackground("follow");
    }

    private Brush RailItemBackground(string section) => _panelSection == section
        ? (Brush)Application.Current.Resources["RailActiveBrush"]
        : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private void UpdateRailSwitches()
    {
        SetRailSwitch(OnTopSwitch, OnTopIcon, _settings.AlwaysOnTop);
        SetRailSwitch(MoveAwaySwitch, MoveAwayIcon, _settings.MoveAwayFromMouse);
        SetRailSwitch(ClickThroughSwitch, ClickThroughIcon, _settings.ClickThrough);

        var source = _settings.SpectrumSource;
        SpectrumLabel.Text = source switch
        {
            AudioSource.Off => "Spectrum · Off",
            AudioSource.Speakers => "Spectrum · Speakers",
            _ => "Spectrum · Mic",
        };
        SpectrumIcon.Glyph = source == AudioSource.Speakers ? "\uE767" : "\uE720";
        SpectrumLive.Visibility = _settings.RailExpanded && source != AudioSource.Off ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetRailSwitch(Border track, FontIcon icon, bool on)
    {
        var accent = (Brush)Application.Current.Resources["RailAccentBrush"];
        track.Background = on ? accent : new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0, 0, 0));
        if (track.Child is Ellipse knob)
        {
            knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        if (on)
        {
            icon.Foreground = accent;
        }
        else
        {
            icon.ClearValue(IconElement.ForegroundProperty);
        }
    }

    private void OnTopButton_Click(object sender, RoutedEventArgs e) => SetAlwaysOnTop(!_settings.AlwaysOnTop);

    private void MoveAwayButton_Click(object sender, RoutedEventArgs e) => SetMoveAway(!_settings.MoveAwayFromMouse);

    private void ClickThroughButton_Click(object sender, RoutedEventArgs e) => SetClickThrough(!_settings.ClickThrough);

    private void RailSpectrumMenu_Opening(object sender, object e)
    {
        foreach (var item in RailSpectrumMenu.Items.OfType<RadioMenuFlyoutItem>())
        {
            item.IsChecked = (string)item.Tag == _settings.SpectrumSource.ToString();
        }
    }

    private void FollowUpsButton_Click(object sender, RoutedEventArgs e) => TogglePanel("follow");

    /// <summary>Opens the panel at a section, switches sections, or closes it when the open section's icon is clicked.</summary>
    private void TogglePanel(string section)
    {
        if (_panelSection == section)
        {
            ClosePanel();
            return;
        }
        if (!PanelOpen)
        {
            OpenPanel();
        }
        _panelSection = section;
        _notificationsExpanded = true;
        RenderNotifications();
        ScrollPanelTo(section);
    }

    private void OpenPanel()
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        int panelPx = (int)Math.Ceiling(SidePanel.Width * scale);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var position = AppWindow.Position;
        bool openLeft = position.X + AppWindow.Size.Width + panelPx > work.X + work.Width && position.X - panelPx >= work.X;

        Grid.SetColumn(SidePanel, openLeft ? 0 : 2);
        SidePanel.BorderThickness = openLeft ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
        SidePanel.Visibility = Visibility.Visible;
        if (openLeft)
        {
            _panelShift = panelPx;
            AppWindow.Move(new PointInt32(position.X - panelPx, position.Y));
        }
    }

    private void ClosePanel()
    {
        _panelSection = null;
        _notificationsExpanded = false;
        SidePanel.Visibility = Visibility.Collapsed;
        if (_panelShift > 0)
        {
            var position = AppWindow.Position;
            AppWindow.Move(new PointInt32(position.X + _panelShift, position.Y));
            _panelShift = 0;
        }
        RenderNotifications();
        ResizeToContent();
    }

    private void ScrollPanelTo(string section)
    {
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            PanelScroll.UpdateLayout();
            double offset = section == "notif" && NotificationsToolbar.Visibility == Visibility.Visible
                ? NotificationsToolbar.TransformToVisual(NotificationsPanel).TransformPoint(new Point(0, 0)).Y
                : 0;
            PanelScroll.ChangeView(null, offset, null, disableAnimation: true);
        });
    }
}
