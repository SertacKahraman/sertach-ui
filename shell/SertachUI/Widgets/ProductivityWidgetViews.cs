using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using SertachUI.Services;
using static SertachUI.Widgets.WidgetVisualHelper;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

// 17. Matte Editorial Notebook Tasks & Notes (330×158)
internal sealed class TasksNotesWidgetView : BaseWidgetView
{
    public override string WidgetId => "tasks-notes";

    private readonly WidgetDataStore _store;
    private readonly bool _isPreview;
    private readonly TextBlock _headerTitle;
    private readonly Border _countBadge;
    private readonly TextBlock _countText;
    private readonly Button _tasksTabBtn;
    private readonly Button _notesTabBtn;
    private readonly Grid _tasksPane;
    private readonly TextBlock _draftPlaceholder;
    private readonly TextBox _draftBox;
    private readonly StackPanel _tasksList;
    private readonly Grid _notesPane;
    private readonly TextBlock _notesPlaceholder;
    private readonly TextBox _notesBox;
    private readonly System.Windows.Threading.DispatcherTimer _notesSaveTimer;
    private bool _notesDirty;
    private string _tab = "tasks";

    public TasksNotesWidgetView(WidgetDataStore store, bool isPreview)
    {
        _store = store;
        _isPreview = isPreview;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headBorder = new Border
        {
            Background = Solid("#1A1C22"),
            BorderBrush = SolidAlpha(18, 255, 255, 255),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(15, 9, 13, 8),
        };
        var head = new Grid();
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _headerTitle = new TextBlock { FontFamily = UiFont, FontSize = 11.8, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(242, 255, 255, 255) };
        _countText = new TextBlock { FontFamily = UiFont, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Solid("#FFD68A") };
        _countBadge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = SolidAlpha(56, 255, 159, 10),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(6, 0, 0, 0),
            Child = _countText,
        };
        left.Children.Add(_headerTitle);
        left.Children.Add(_countBadge);

        var pillWrap = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Solid("#111216"),
            BorderBrush = SolidAlpha(20, 255, 255, 255),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        _tasksTabBtn = CreatePlainButton(new TextBlock { Text = Loc.T("widgets.tasksTab"), FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = Brushes.White },
            () => SwitchTab("tasks"), radius: new CornerRadius(10), padding: new Thickness(9, 2, 9, 2));
        _notesTabBtn = CreatePlainButton(new TextBlock { Text = Loc.T("widgets.notesTab"), FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(142, 255, 255, 255) },
            () => SwitchTab("notes"), radius: new CornerRadius(10), padding: new Thickness(9, 2, 9, 2));
        pills.Children.Add(_tasksTabBtn);
        pills.Children.Add(_notesTabBtn);
        pillWrap.Child = pills;

        head.Children.Add(left);
        head.Children.Add(pillWrap);
        headBorder.Child = head;
        Grid.SetRow(headBorder, 0);
        root.Children.Add(headBorder);

        // Tasks Pane
        _tasksPane = new Grid { Margin = new Thickness(14, 6, 12, 8) };
        _tasksPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _tasksPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var inputBar = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        inputBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var draftHost = new Grid();
        _draftPlaceholder = new TextBlock
        {
            Text = Loc.T("widgets.taskPlaceholder"),
            FontFamily = UiFont,
            FontSize = 11.2,
            Foreground = SolidAlpha(96, 255, 255, 255),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
            IsHitTestVisible = false,
        };
        _draftBox = new TextBox
        {
            Height = 24,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            BorderThickness = new Thickness(0),
            FontFamily = UiFont,
            FontSize = 11.8,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsReadOnly = _isPreview,
            Tag = NoDragTag,
        };
        _draftBox.TextChanged += (_, _) =>
            _draftPlaceholder.Visibility = string.IsNullOrEmpty(_draftBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        draftHost.Children.Add(_draftPlaceholder);
        draftHost.Children.Add(_draftBox);
        if (!_isPreview)
        {
            _draftBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; AddTask(); }
            };
        }
        var addBtn = CreatePlainButton(MakeFluentGlyph("\uE710", 10, Brushes.White), AddTask,
            bg: Solid("#22252D"), hoverBg: Solid("#2E3340"), borderBrush: SolidAlpha(20, 255, 255, 255), borderThickness: 1,
            radius: new CornerRadius(11), width: 22, height: 22, toolTip: Loc.T("widgets.taskAdd"));
        Grid.SetColumn(draftHost, 0);
        Grid.SetColumn(addBtn, 1);
        inputBar.Children.Add(draftHost);
        inputBar.Children.Add(addBtn);

        var inputWrap = new Border
        {
            BorderBrush = SolidAlpha(20, 255, 255, 255),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 4),
            Child = inputBar,
        };
        Grid.SetRow(inputWrap, 0);
        _tasksPane.Children.Add(inputWrap);

        _tasksList = new StackPanel();
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _tasksList,
            Tag = NoDragTag,
        };
        ApplySlimScrollbarStyle(scroller, dark: true);
        Grid.SetRow(scroller, 1);
        _tasksPane.Children.Add(scroller);
        Grid.SetRow(_tasksPane, 1);
        root.Children.Add(_tasksPane);

        // Notes Pane
        _notesPane = new Grid { Visibility = Visibility.Collapsed };
        _notesPlaceholder = new TextBlock
        {
            Text = Loc.T("widgets.notesPlaceholder"),
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = SolidAlpha(96, 255, 255, 255),
            Margin = new Thickness(17, 10, 15, 9),
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_store.Data.QuickNote) ? Visibility.Visible : Visibility.Collapsed,
        };
        _notesBox = new TextBox
        {
            Text = _store.Data.QuickNote,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            Foreground = SolidAlpha(235, 255, 255, 255),
            CaretBrush = Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(15, 9, 15, 9),
            FontFamily = UiFont,
            FontSize = 11.8,
            IsReadOnly = _isPreview,
            Tag = NoDragTag,
        };
        ApplySlimScrollbarStyle(_notesBox, dark: true);
        _notesSaveTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, _notesBox.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _notesSaveTimer.Tick += (_, _) => FlushPendingNoteSave();
        _notesBox.TextChanged += (_, _) =>
        {
            _notesPlaceholder.Visibility = string.IsNullOrEmpty(_notesBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (!_isPreview)
            {
                _store.Data.QuickNote = _notesBox.Text;
                _notesDirty = true;
                _notesSaveTimer.Stop();
                _notesSaveTimer.Start();
            }
        };
        _notesBox.LostFocus += (_, _) => FlushPendingNoteSave();
        _notesPane.Children.Add(_notesPlaceholder);
        _notesPane.Children.Add(_notesBox);
        Grid.SetRow(_notesPane, 1);
        root.Children.Add(_notesPane);

        var card = CreateCardShell(330, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;
        SwitchTab("tasks");
        RenderTasks();
    }

    private void SwitchTab(string next)
    {
        _tab = next;
        bool isTasks = _tab == "tasks";
        _headerTitle.Text = Loc.T(isTasks ? "widgets.tasksTab" : "widgets.notesTab");
        _tasksTabBtn.Background = isTasks ? Solid("#262932") : Brushes.Transparent;
        ((TextBlock)_tasksTabBtn.Content).Foreground = isTasks ? Brushes.White : SolidAlpha(142, 255, 255, 255);
        _notesTabBtn.Background = !isTasks ? Solid("#262932") : Brushes.Transparent;
        ((TextBlock)_notesTabBtn.Content).Foreground = !isTasks ? Brushes.White : SolidAlpha(142, 255, 255, 255);
        _tasksPane.Visibility = isTasks ? Visibility.Visible : Visibility.Collapsed;
        _notesPane.Visibility = !isTasks ? Visibility.Visible : Visibility.Collapsed;
        UpdateBadge();
    }

    private void AddTask()
    {
        if (_isPreview) return;
        string clean = _draftBox.Text.Trim();
        if (string.IsNullOrEmpty(clean)) return;
        _store.Data.Tasks.Insert(0, new WidgetTaskItem
        {
            Id = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Random.Shared.Next(1000, 9999)}",
            Text = clean,
            Done = false,
        });
        if (_store.Data.Tasks.Count > 30) _store.Data.Tasks.RemoveRange(30, _store.Data.Tasks.Count - 30);
        _store.Save();
        _draftBox.Text = string.Empty;
        RenderTasks();
    }

    private void RenderTasks()
    {
        _tasksList.Children.Clear();
        var tasks = _store.Data.Tasks;
        if (tasks.Count == 0)
        {
            _tasksList.Children.Add(new TextBlock
            {
                Text = Loc.T("widgets.tasksEmpty"),
                FontFamily = UiFont,
                FontSize = 11,
                Foreground = SolidAlpha(90, 255, 255, 255),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 22, 0, 0),
            });
            UpdateBadge();
            return;
        }

        foreach (var t in tasks)
        {
            string id = t.Id;
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var checkBtn = CreatePlainButton(
                t.Done ? MakeFluentGlyph("\uE73E", 9, Solid("#09090B")) : new Border(),
                () =>
                {
                    if (_isPreview) return;
                    var item = _store.Data.Tasks.FirstOrDefault(x => x.Id == id);
                    if (item != null) { item.Done = !item.Done; _store.Save(); RenderTasks(); }
                },
                bg: t.Done ? Solid("#30D158") : Brushes.Transparent,
                borderBrush: t.Done ? Solid("#30D158") : SolidAlpha(82, 255, 255, 255),
                borderThickness: 1,
                radius: new CornerRadius(8),
                width: 16,
                height: 16);
            checkBtn.Margin = new Thickness(0, 0, 9, 0);

            var lbl = new TextBlock
            {
                Text = t.Text,
                FontFamily = UiFont,
                FontSize = 11.8,
                Foreground = t.Done ? SolidAlpha(90, 255, 255, 255) : SolidAlpha(235, 255, 255, 255),
                TextDecorations = t.Done ? TextDecorations.Strikethrough : null,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var delBtn = CreatePlainButton(
                MakeFluentGlyph("\uE711", 8.5, SolidAlpha(160, 255, 255, 255)),
                () =>
                {
                    if (_isPreview) return;
                    _store.Data.Tasks.RemoveAll(x => x.Id == id);
                    _store.Save();
                    RenderTasks();
                },
                hoverBg: SolidAlpha(28, 255, 255, 255),
                radius: new CornerRadius(8),
                width: 16,
                height: 16,
                toolTip: Loc.T("widgets.taskDelete"));
            delBtn.Opacity = 0.45;
            row.MouseEnter += (_, _) => delBtn.Opacity = 1.0;
            row.MouseLeave += (_, _) => delBtn.Opacity = 0.45;

            Grid.SetColumn(checkBtn, 0);
            Grid.SetColumn(lbl, 1);
            Grid.SetColumn(delBtn, 2);
            row.Children.Add(checkBtn);
            row.Children.Add(lbl);
            row.Children.Add(delBtn);
            _tasksList.Children.Add(row);
        }
        UpdateBadge();
    }

    private void UpdateBadge()
    {
        int rem = _store.Data.Tasks.Count(t => !t.Done);
        _countBadge.Visibility = (_tab == "tasks" && rem > 0) ? Visibility.Visible : Visibility.Collapsed;
        _countText.Text = rem.ToString();
    }

    private void FlushPendingNoteSave()
    {
        _notesSaveTimer.Stop();
        if (_notesDirty && !_isPreview)
        {
            _notesDirty = false;
            _store.Save();
        }
    }

    public override void Dispose() => FlushPendingNoteSave();

    public override void OnLocaleOrSettingsUpdated()
    {
        ((TextBlock)_tasksTabBtn.Content).Text = Loc.T("widgets.tasksTab");
        ((TextBlock)_notesTabBtn.Content).Text = Loc.T("widgets.notesTab");
        _headerTitle.Text = Loc.T(_tab == "tasks" ? "widgets.tasksTab" : "widgets.notesTab");
        _draftPlaceholder.Text = Loc.T("widgets.taskPlaceholder");
        _notesPlaceholder.Text = Loc.T("widgets.notesPlaceholder");
        RenderTasks();
    }
}

// 18. Classic Buttercream Yellow Sticky Note (158×158)
internal sealed class StickyNoteWidgetView : BaseWidgetView
{
    public override string WidgetId => "sticky-note";
    private readonly WidgetDataStore _store;
    private readonly bool _isPreview;
    private readonly TextBlock _placeholder;
    private readonly System.Windows.Threading.DispatcherTimer _saveTimer;
    private bool _dirty;

    public StickyNoteWidgetView(WidgetDataStore store, bool isPreview)
    {
        _store = store;
        _isPreview = isPreview;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var adhesiveBand = new Border
        {
            Background = SolidAlpha(36, 180, 83, 9),
            IsHitTestVisible = false,
        };
        Grid.SetRow(adhesiveBand, 0);
        root.Children.Add(adhesiveBand);

        var bodyHost = new Grid();
        _placeholder = new TextBlock
        {
            Text = Loc.T("widgets.notesPlaceholder"),
            FontFamily = UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(115, 120, 53, 15),
            Margin = new Thickness(16, 11, 14, 12),
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(store.Data.StickyNote) ? Visibility.Visible : Visibility.Collapsed,
        };
        var tb = new TextBox
        {
            Text = store.Data.StickyNote,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            Foreground = Solid("#451A03"),
            CaretBrush = Solid("#451A03"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 10, 14, 12),
            FontFamily = UiFont,
            FontSize = 11.8,
            FontWeight = FontWeights.Medium,
            IsReadOnly = isPreview,
            Tag = NoDragTag,
        };
        ApplySlimScrollbarStyle(tb, dark: false);
        _saveTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, tb.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _saveTimer.Tick += (_, _) => FlushPendingSave();
        tb.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (!isPreview)
            {
                store.Data.StickyNote = tb.Text;
                _dirty = true;
                _saveTimer.Stop();
                _saveTimer.Start();
            }
        };
        tb.LostFocus += (_, _) => FlushPendingSave();
        bodyHost.Children.Add(_placeholder);
        bodyHost.Children.Add(tb);
        Grid.SetRow(bodyHost, 1);
        root.Children.Add(bodyHost);

        var bg = MakeAngleGradient(155, (0, "#FEF08A"), (1, "#FDE047"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(140, 255, 255, 255), 26, lightShadow: true);
        card.Child = root;
        Root = card;
    }

    private void FlushPendingSave()
    {
        _saveTimer.Stop();
        if (_dirty && !_isPreview)
        {
            _dirty = false;
            _store.Save();
        }
    }

    public override void Dispose() => FlushPendingSave();

    public override void OnLocaleOrSettingsUpdated() =>
        _placeholder.Text = Loc.T("widgets.notesPlaceholder");
}

// 19. Tactile 36-Segment LED Timer Widget (158×158)
internal sealed class TimerWidgetView : BaseWidgetView
{
    public override string WidgetId => "timer";
    private const int Segments = 36;

    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly TextBlock _title;
    private readonly TextBlock _status;
    private readonly Ellipse _runningDot;
    private readonly UniformGrid _presetsGrid;
    private readonly Grid _activePane;
    private readonly Line[] _ticks = new Line[Segments];
    private readonly TextBlock _clockText;
    private readonly Grid _controlsRow;
    private readonly List<(int Mins, TextBlock Unit)> _presetUnitLabels = new();
    private TimerActivitySnapshot _lastSnap = new(false, false, false, 0, 0, "");

    public TimerWidgetView(ShellController controller, TimerActivitySnapshot initial, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid { Margin = new Thickness(2, 1, 2, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lt = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        lt.Children.Add(new TextBlock { Text = "\uE916", FontFamily = FluentIconFont, FontSize = 11.5, Foreground = Solid("#FF9F0A"), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
        _title = new TextBlock { Text = Loc.T("timer.title"), FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(230, 255, 255, 255), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 82 };
        lt.Children.Add(_title);
        _status = new TextBlock { FontFamily = UiFont, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Solid("#FF9F0A"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 56, TextTrimming = TextTrimming.CharacterEllipsis };
        _runningDot = new Ellipse { Width = 6, Height = 6, Fill = Solid("#FF9F0A"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        Grid.SetColumn(lt, 0);
        Grid.SetColumn(_status, 1);
        Grid.SetColumn(_runningDot, 1);
        head.Children.Add(lt);
        head.Children.Add(_status);
        head.Children.Add(_runningDot);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        // Idle Presets
        _presetsGrid = new UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(0, 8, 0, 0) };
        foreach (int mins in new[] { 1, 5, 15, 25 })
        {
            int m = mins;
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(EnableTabularNums(new TextBlock { Text = m.ToString(), FontFamily = DisplayFont, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center }));
            var unitTb = new TextBlock { Text = Loc.T("timer.minShort", m).Replace(m.ToString(), "").Trim() is { Length: > 0 } u ? u : "m", FontFamily = UiFont, FontSize = 9.2, Foreground = SolidAlpha(122, 255, 255, 255), HorizontalAlignment = HorizontalAlignment.Center };
            _presetUnitLabels.Add((m, unitTb));
            sp.Children.Add(unitTb);
            var btn = CreatePlainButton(sp, () =>
            {
                if (!_isPreview) _controller.IslandTimer.Start(TimeSpan.FromMinutes(m));
            }, bg: Solid("#1C1E24"), hoverBg: Solid("#2A251B"), borderBrush: SolidAlpha(18, 255, 255, 255), borderThickness: 1, radius: new CornerRadius(13));
            btn.Margin = new Thickness(3);
            _presetsGrid.Children.Add(btn);
        }
        Grid.SetRow(_presetsGrid, 1);
        root.Children.Add(_presetsGrid);

        // Active Dial
        _activePane = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
        _activePane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _activePane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dialHost = new Grid { Width = 80, Height = 80, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var dialCanvas = new Canvas { Width = 84, Height = 84 };
        for (int i = 0; i < Segments; i++)
        {
            var ln = new Line
            {
                X1 = 42,
                Y1 = 5,
                X2 = 42,
                Y2 = 10.5,
                StrokeThickness = 2.1,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = new RotateTransform(i * (360.0 / Segments), 42, 42),
            };
            _ticks[i] = ln;
            dialCanvas.Children.Add(ln);
        }
        dialHost.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = dialCanvas });
        _clockText = EnableTabularNums(new TextBlock { FontFamily = DisplayFont, FontSize = 16.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        dialHost.Children.Add(_clockText);
        Grid.SetRow(dialHost, 0);
        _activePane.Children.Add(dialHost);

        _controlsRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        Grid.SetRow(_controlsRow, 1);
        _activePane.Children.Add(_controlsRow);

        Grid.SetRow(_activePane, 1);
        root.Children.Add(_activePane);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;
        OnTimerUpdated(initial);
    }

    private static string FormatClock(double seconds)
    {
        int safe = Math.Max(0, (int)Math.Ceiling(seconds));
        int hrs = safe / 3600;
        int mins = (safe % 3600) / 60;
        int secs = safe % 60;
        return hrs > 0 ? $"{hrs}:{mins:00}:{secs:00}" : $"{mins:00}:{secs:00}";
    }

    public override void OnTimerUpdated(TimerActivitySnapshot snap)
    {
        _lastSnap = snap;
        _presetsGrid.Visibility = snap.IsActive ? Visibility.Collapsed : Visibility.Visible;
        _activePane.Visibility = snap.IsActive ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = !snap.IsActive ? "" : snap.IsFinished ? Loc.T("timer.finished") : snap.IsPaused ? Loc.T("timer.paused") : "";
        _runningDot.Visibility = snap.IsActive && !snap.IsFinished && !snap.IsPaused ? Visibility.Visible : Visibility.Collapsed;

        if (!snap.IsActive) return;

        double fraction = snap.TotalSeconds > 0 ? Math.Clamp(snap.RemainingSeconds / snap.TotalSeconds, 0, 1) : 0;
        int lit = snap.IsFinished ? Segments : (int)Math.Round(fraction * Segments);
        for (int i = 0; i < Segments; i++)
        {
            _ticks[i].Stroke = i < lit ? Solid("#FF9F0A") : SolidAlpha(32, 255, 255, 255);
        }
        _clockText.Text = snap.IsFinished ? "00:00" : FormatClock(snap.RemainingSeconds);

        _controlsRow.Children.Clear();
        _controlsRow.ColumnDefinitions.Clear();

        if (snap.IsFinished)
        {
            var dis = CreatePlainButton(
                new TextBlock { Text = Loc.T("timer.dismiss"), FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Solid("#09090B") },
                () => { if (!_isPreview) _controller.IslandTimer.DismissFinishedAlert(); },
                bg: Solid("#FF9F0A"), hoverBg: Solid("#FFB340"), radius: new CornerRadius(13), height: 25);
            _controlsRow.Children.Add(dis);
        }
        else
        {
            _controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pauseBtn = CreatePlainButton(
                MakeFluentGlyph(snap.IsPaused ? "\uE768" : "\uE769", 10, Solid("#FFD68A")),
                () => { if (!_isPreview) _controller.IslandTimer.TogglePause(); },
                bg: SolidAlpha(56, 255, 159, 10), hoverBg: SolidAlpha(88, 255, 159, 10),
                borderBrush: SolidAlpha(78, 255, 159, 10), borderThickness: 1, radius: new CornerRadius(13), height: 25,
                toolTip: Loc.T(snap.IsPaused ? "timer.resume" : "timer.pause"));
            var addBtn = CreatePlainButton(
                new TextBlock { Text = Loc.T("timer.addOneMin"), FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(225, 255, 255, 255) },
                () => { if (!_isPreview) _controller.IslandTimer.AddMinutes(1); },
                bg: Solid("#202229"), hoverBg: Solid("#2B2E38"),
                borderBrush: SolidAlpha(20, 255, 255, 255), borderThickness: 1, radius: new CornerRadius(13),
                padding: new Thickness(9, 0, 9, 0), height: 25);
            addBtn.Margin = new Thickness(5, 0, 5, 0);
            var cancelBtn = CreatePlainButton(
                MakeFluentGlyph("\uE711", 9, SolidAlpha(190, 255, 255, 255)),
                () => { if (!_isPreview) _controller.IslandTimer.Cancel(); },
                bg: Solid("#202229"), hoverBg: SolidAlpha(82, 244, 63, 94),
                borderBrush: SolidAlpha(20, 255, 255, 255), borderThickness: 1, radius: new CornerRadius(13), width: 25, height: 25,
                toolTip: Loc.T("timer.cancel"));

            Grid.SetColumn(pauseBtn, 0);
            Grid.SetColumn(addBtn, 1);
            Grid.SetColumn(cancelBtn, 2);
            _controlsRow.Children.Add(pauseBtn);
            _controlsRow.Children.Add(addBtn);
            _controlsRow.Children.Add(cancelBtn);
        }
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _title.Text = Loc.T("timer.title");
        foreach (var (m, tb) in _presetUnitLabels)
        {
            tb.Text = Loc.T("timer.minShort", m).Replace(m.ToString(), "").Trim() is { Length: > 0 } u ? u : "m";
        }
        OnTimerUpdated(_lastSnap);
    }
}

// 20. Matte Obsidian 7-Day Habit Streak Tracker (330×158)
internal sealed class HabitTrackerWidgetView : BaseWidgetView
{
    public override string WidgetId => "habit-tracker";

    private readonly WidgetDataStore _store;
    private readonly bool _isPreview;
    private readonly TextBlock _title;
    private readonly StackPanel _dayHeaders;
    private readonly StackPanel _rowsPanel;

    public HabitTrackerWidgetView(WidgetDataStore store, bool isPreview)
    {
        _store = store;
        _isPreview = isPreview;

        var root = new Grid { Margin = new Thickness(15, 14, 15, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _title = new TextBlock { Text = Loc.T("widgetLib.habitTracker.title"), FontFamily = UiFont, FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(220, 255, 255, 255), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_title, 0);
        head.Children.Add(_title);
        _dayHeaders = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_dayHeaders, 1);
        head.Children.Add(_dayHeaders);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _rowsPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(_rowsPanel, 1);
        root.Children.Add(_rowsPanel);

        var card = CreateCardShell(330, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;
        RenderDayHeaders();
        RenderRows();
    }

    private void RenderDayHeaders()
    {
        _dayHeaders.Children.Clear();
        var cul = GetCurrentCulture();
        var monday = new DateTime(2024, 1, 1);
        int todayCol = ((int)DateTime.Today.DayOfWeek + 6) % 7;
        for (int i = 0; i < 7; i++)
        {
            string wd = monday.AddDays(i).ToString("ddd", cul);
            if (wd.Length > 1) wd = wd[..1].ToUpper(cul);
            bool isToday = i == todayCol;
            _dayHeaders.Children.Add(new TextBlock
            {
                Text = wd,
                Width = 20,
                TextAlignment = TextAlignment.Center,
                FontFamily = UiFont,
                FontSize = 9,
                FontWeight = isToday ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = isToday ? Solid("#34D399") : SolidAlpha(110, 255, 255, 255),
                Margin = new Thickness(4.5, 0, 0, 0),
            });
        }
    }

    private void RenderRows()
    {
        _rowsPanel.Children.Clear();
        int todayCol = ((int)DateTime.Today.DayOfWeek + 6) % 7;
        foreach (var h in _store.Data.Habits.Take(3))
        {
            string hid = h.Id;
            var row = new Grid { Margin = new Thickness(0, 5.5, 0, 5.5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var nameBox = new TextBox
            {
                Text = h.Name,
                Background = Brushes.Transparent,
                Foreground = SolidAlpha(240, 255, 255, 255),
                CaretBrush = Brushes.White,
                BorderThickness = new Thickness(0),
                FontFamily = UiFont,
                FontSize = 11.2,
                FontWeight = FontWeights.Medium,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsReadOnly = _isPreview,
                Tag = NoDragTag,
            };
            if (!_isPreview)
            {
                nameBox.LostFocus += (_, _) =>
                {
                    var item = _store.Data.Habits.FirstOrDefault(x => x.Id == hid);
                    if (item != null && item.Name != nameBox.Text) { item.Name = nameBox.Text; _store.Save(); }
                };
            }
            Grid.SetColumn(nameBox, 0);
            row.Children.Add(nameBox);

            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            for (int d = 0; d < 7; d++)
            {
                int dayIdx = d;
                bool done = d < h.Days.Length && h.Days[d];
                bool isToday = d == todayCol;
                var dotBtn = CreatePlainButton(
                    done ? MakeFluentGlyph("\uE73E", 9.5, Solid("#09090B")) : new Border(),
                    () =>
                    {
                        if (_isPreview) return;
                        var item = _store.Data.Habits.FirstOrDefault(x => x.Id == hid);
                        if (item != null && dayIdx < item.Days.Length)
                        {
                            item.Days[dayIdx] = !item.Days[dayIdx];
                            _store.Save();
                            RenderRows();
                        }
                    },
                    bg: done ? Solid("#30D158") : Solid("#1C1F26"),
                    hoverBg: done ? Solid("#4ADE80") : Solid("#262A34"),
                    borderBrush: done ? Solid("#30D158") : isToday ? SolidAlpha(110, 48, 209, 88) : SolidAlpha(26, 255, 255, 255),
                    borderThickness: 1,
                    radius: new CornerRadius(10),
                    width: 20,
                    height: 20);
                dotBtn.Margin = new Thickness(4.5, 0, 0, 0);
                dots.Children.Add(dotBtn);
            }
            Grid.SetColumn(dots, 1);
            row.Children.Add(dots);
            _rowsPanel.Children.Add(row);
        }
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _title.Text = Loc.T("widgetLib.habitTracker.title");
        RenderDayHeaders();
    }
}

// 21. Apple Mini Calculator Widget (158×158)
internal sealed class CalculatorWidgetView : BaseWidgetView
{
    public override string WidgetId => "calculator";

    private readonly TextBlock _display;
    private readonly Dictionary<string, Button> _opButtons = new();
    private string _text = "0";
    private double? _acc;
    private string? _op;
    private bool _resetNext;

    public CalculatorWidgetView(bool isPreview)
    {
        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _display = EnableTabularNums(new TextBlock
        {
            Text = "0",
            FontFamily = DisplayFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 2, 4, 6),
        });
        Grid.SetRow(_display, 0);
        root.Children.Add(_display);

        var pad = new UniformGrid { Columns = 4, Rows = 4 };
        string[] keys = { "7", "8", "9", "÷", "4", "5", "6", "×", "1", "2", "3", "-", "C", "0", "=", "+" };
        foreach (string k in keys)
        {
            string key = k;
            bool isOp = key is "÷" or "×" or "-" or "+" or "=";
            bool isClear = key == "C";
            var btn = CreatePlainButton(
                new TextBlock
                {
                    Text = key,
                    FontFamily = DisplayFont,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Foreground = isOp ? Solid("#09090B") : Brushes.White,
                },
                () => { if (!isPreview) OnKey(key); },
                bg: isOp ? Solid("#FF9F0A") : isClear ? Solid("#3A3D4A") : Solid("#22242C"),
                hoverBg: isOp ? Solid("#FFB340") : isClear ? Solid("#494D5C") : Solid("#2C2F3A"),
                radius: new CornerRadius(9.5));
            btn.Margin = new Thickness(1.8);
            if (key is "÷" or "×" or "-" or "+") _opButtons[key] = btn;
            pad.Children.Add(btn);
        }
        Grid.SetRow(pad, 1);
        root.Children.Add(pad);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;
    }

    private void UpdateOpHighlight()
    {
        foreach (var (sym, btn) in _opButtons)
        {
            bool active = _resetNext && _op == sym;
            btn.Background = active ? Brushes.White : Solid("#FF9F0A");
            if (btn.Content is TextBlock tb)
            {
                tb.Foreground = active ? Solid("#D97706") : Solid("#09090B");
            }
        }
    }

    private void OnKey(string k)
    {
        if (k == "C")
        {
            _text = "0"; _acc = null; _op = null; _resetNext = false;
        }
        else if (k == "=")
        {
            ApplyOp(null);
        }
        else if (k is "÷" or "×" or "-" or "+")
        {
            ApplyOp(k);
        }
        else
        {
            if (_resetNext) { _text = k; _resetNext = false; }
            else _text = _text == "0" ? k : (_text + k);
            if (_text.Length > 9) _text = _text[..9];
        }
        _display.Text = _text;
        UpdateOpHighlight();
    }

    private void ApplyOp(string? nextOp)
    {
        if (_resetNext && nextOp != null)
        {
            _op = nextOp;
            return;
        }
        double cur = double.TryParse(_text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        double res = cur;
        if (_acc.HasValue && _op != null)
        {
            res = _op switch
            {
                "+" => _acc.Value + cur,
                "-" => _acc.Value - cur,
                "×" => _acc.Value * cur,
                "÷" => cur == 0 ? 0 : _acc.Value / cur,
                _ => cur,
            };
            res = Math.Round(res * 1e6) / 1e6;
            string s = res.ToString(CultureInfo.InvariantCulture);
            _text = s.Length > 9 ? res.ToString("G7", CultureInfo.InvariantCulture) : s;
        }
        _acc = nextOp != null ? res : null;
        _op = nextOp;
        _resetNext = true;
    }
}

// 22. Apple Stocks / Finance Style Currency Widget (158×158)
internal sealed class CurrencyWidgetView : BaseWidgetView
{
    public override string WidgetId => "currency";
    private static readonly string[] Targets = { "TRY", "USD", "EUR" };
    private static readonly string[] Codes = { "USD", "EUR", "GBP", "TRY" };

    private readonly CurrencyService _currency;
    private readonly WidgetDataStore _store;
    private readonly bool _isPreview;
    private readonly TextBlock _targetText;
    private readonly RotateTransform _spinRot = new(0);
    private readonly Grid _rowsGrid;

    public CurrencyWidgetView(CurrencyService currency, WidgetDataStore store, bool isPreview)
    {
        _currency = currency;
        _store = store;
        _isPreview = isPreview;

        var root = new Grid { Margin = new Thickness(12, 11, 12, 10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid { Margin = new Thickness(1, 0, 1, 3) };
        var targetStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _targetText = new TextBlock { FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = SolidAlpha(235, 255, 255, 255) };
        targetStack.Children.Add(_targetText);
        var chev = MakeFluentGlyph("\uE70D", 7.5, SolidAlpha(165, 255, 255, 255));
        chev.Margin = new Thickness(3.5, 1, 0, 0);
        targetStack.Children.Add(chev);
        var targetBtn = CreatePlainButton(targetStack, CycleTarget,
            bg: SolidAlpha(18, 255, 255, 255), hoverBg: SolidAlpha(34, 255, 255, 255),
            radius: new CornerRadius(7), padding: new Thickness(6, 2, 5, 2));
        targetBtn.HorizontalAlignment = HorizontalAlignment.Left;
        head.Children.Add(targetBtn);

        var refreshGlyph = MakeFluentGlyph("\uE72C", 8.5, SolidAlpha(160, 255, 255, 255));
        refreshGlyph.RenderTransformOrigin = new Point(0.5, 0.5);
        refreshGlyph.RenderTransform = _spinRot;
        var refreshBtn = CreatePlainButton(refreshGlyph, () =>
        {
            if (_isPreview) return;
            _spinRot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(_spinRot.Angle, _spinRot.Angle + 360, TimeSpan.FromMilliseconds(500)));
            _ = _currency.ForceRefreshAsync(_store.Data.CurrencyTarget);
        }, bg: SolidAlpha(20, 255, 255, 255), hoverBg: SolidAlpha(42, 255, 255, 255), radius: new CornerRadius(9), width: 18, height: 18, toolTip: Loc.T("common.refresh"));
        refreshBtn.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(refreshBtn);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _rowsGrid = new Grid();
        _rowsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _rowsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _rowsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_rowsGrid, 1);
        root.Children.Add(_rowsGrid);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;

        _currency.RatesChanged += OnRatesChanged;
        Render(_currency.Current);
        if (!_isPreview) _ = _currency.EnsureFreshAsync(_store.Data.CurrencyTarget);
    }

    private void CycleTarget()
    {
        if (_isPreview) return;
        int idx = Array.IndexOf(Targets, _store.Data.CurrencyTarget);
        string next = Targets[(idx + 1) % Targets.Length];
        _store.Data.CurrencyTarget = next;
        _store.Save();
        Render(_currency.Current);
        _ = _currency.ForceRefreshAsync(next);
    }

    private void OnRatesChanged(CurrencyRatesCache cache) => Render(cache);

    private void Render(CurrencyRatesCache cache)
    {
        string target = string.IsNullOrWhiteSpace(_store.Data.CurrencyTarget) ? "TRY" : _store.Data.CurrencyTarget;
        bool targetMatches = string.Equals(cache.Target, target, StringComparison.OrdinalIgnoreCase);
        _targetText.Text = target;
        _rowsGrid.Children.Clear();

        var display = Codes.Where(c => !string.Equals(c, target, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        for (int i = 0; i < display.Count; i++)
        {
            string code = display[i];
            var s = targetMatches && cache.Series.TryGetValue(code, out var found) ? found : new CurrencyTickerSeries();
            bool pos = s.DeltaPct >= 0;
            var lineBrush = !targetMatches ? SolidAlpha(72, 255, 255, 255) : (pos ? Solid("#30D158") : Solid("#FF453A"));
            var pillBg = !targetMatches ? SolidAlpha(28, 255, 255, 255) : (pos ? Solid("#163322") : Solid("#3B161E"));
            var pillFg = !targetMatches ? SolidAlpha(150, 255, 255, 255) : (pos ? Solid("#4ADE80") : Solid("#FB7185"));

            var row = new Grid { Margin = new Thickness(0, 1, 0, 1), VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sym = new TextBlock { Text = code, FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(sym, 0);
            row.Children.Add(sym);

            var chart = BuildMiniChart(targetMatches ? s.History : Array.Empty<double>(), lineBrush);
            Grid.SetColumn(chart, 1);
            row.Children.Add(chart);

            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(EnableTabularNums(new TextBlock
            {
                Text = !targetMatches || s.Rate <= 0
                    ? "—"
                    : (s.Rate >= 10 ? s.Rate.ToString("0.00", CultureInfo.InvariantCulture) : s.Rate.ToString("0.000", CultureInfo.InvariantCulture)),
                FontFamily = DisplayFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Right,
            }));
            right.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = pillBg,
                Padding = new Thickness(4.5, 1, 4.5, 1),
                Margin = new Thickness(0, 1.5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = EnableTabularNums(new TextBlock
                {
                    Text = !targetMatches ? "—" : $"{(pos ? "+" : "")}{s.DeltaPct:0.00}%",
                    FontFamily = UiFont,
                    FontSize = 8.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = pillFg,
                }),
            });
            Grid.SetColumn(right, 2);
            row.Children.Add(right);

            var rowWrap = new Border
            {
                BorderBrush = i < display.Count - 1 ? SolidAlpha(20, 255, 255, 255) : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, i < display.Count - 1 ? 1 : 0),
                Child = row,
            };
            Grid.SetRow(rowWrap, i);
            _rowsGrid.Children.Add(rowWrap);
        }
    }

    private static Viewbox BuildMiniChart(double[] values, System.Windows.Media.Brush stroke)
    {
        var pts = values is { Length: >= 2 } ? values : new[] { 1.0, 1.0 };
        double min = pts.Min(), max = pts.Max();
        double span = max - min;
        if (span < 1e-9) span = 1.0;
        const double w = 34, h = 16;
        var cv = new Canvas { Width = w, Height = h };
        cv.Children.Add(new Line { X1 = 0, Y1 = h / 2, X2 = w, Y2 = h / 2, Stroke = SolidAlpha(46, 255, 255, 255), StrokeThickness = 0.7, StrokeDashArray = new DoubleCollection { 1.5, 2 } });
        var pl = new Polyline { Stroke = stroke, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        for (int i = 0; i < pts.Length; i++)
        {
            double x = (double)i / (pts.Length - 1) * w;
            double y = 2 + (h - 4) * (1.0 - (pts[i] - min) / span);
            pl.Points.Add(new Point(x, y));
        }
        cv.Children.Add(pl);
        return new Viewbox { Width = 34, Height = 16, Stretch = Stretch.Uniform, Child = cv, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    public override void Dispose() => _currency.RatesChanged -= OnRatesChanged;
}
