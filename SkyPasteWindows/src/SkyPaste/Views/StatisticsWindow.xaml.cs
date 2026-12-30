using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SkyPaste.Core.Core;
using SkyPaste.Core.Data;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Core.Services;

using SkyPaste.Services;
using SkyPaste.Views.Controls;

namespace SkyPaste;

/// <summary>
/// Clipboard Insights (mac ClipboardStatisticsView/Charts): 5 time ranges,
/// hand-drawn trend bars, category donut with legend, source-app ranking.
/// </summary>
public partial class StatisticsWindow : Window
{
    private readonly App _app;
    private StatisticsPeriod _period = StatisticsPeriod.Today;
    private int _reloadGeneration;
    private DateTime _requestedDay;
    private readonly DispatcherTimer _dayTimer = new() { Interval = TimeSpan.FromMinutes(1) };

    private enum StatisticsPeriod { Today, Week, Month, HalfYear, Year }

    private sealed record Snapshot(long Total, Dictionary<StatisticsCategory, long> Categories,
        IReadOnlyList<(DateTime Bucket, long Count)> Trend,
        IReadOnlyList<StatisticsAppEntry> Apps, StatisticsCategory? LeadingCategory, StatisticsPeriod Period);

    private static readonly IReadOnlyDictionary<StatisticsCategory, Color> CategoryColors =
        new Dictionary<StatisticsCategory, Color>
        {
            [StatisticsCategory.Text] = Color.FromRgb(0x1A, 0x6B, 0xE8),
            [StatisticsCategory.Image] = Color.FromRgb(0xF2, 0x7A, 0x42),
            [StatisticsCategory.File] = Color.FromRgb(0x1F, 0x9E, 0x8C),
            [StatisticsCategory.Folder] = Color.FromRgb(0xE0, 0xA3, 0x29),
            [StatisticsCategory.Code] = Color.FromRgb(0x87, 0x63, 0xC9),
            [StatisticsCategory.Url] = Color.FromRgb(0x1F, 0xA3, 0xD1),
            [StatisticsCategory.Email] = Color.FromRgb(0xCC, 0x57, 0x73),
        };

    public StatisticsWindow(App app)
    {
        InitializeComponent();
        _app = app;
        Title = L10n.T("stats.title");
        Width = 820;
        MinWidth = 700;
        MinHeight = 520;
        Height = Math.Clamp(SystemParameters.WorkArea.Height, MinHeight, 760);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        SetResourceReference(BackgroundProperty, "Window.Background");

        ApplyLocalization();

        Loaded += (_, _) => WindowEffectsService.EnableRoundedCorners(this);
        WindowCloseShortcut.Enable(this);

        TrendCanvas.SizeChanged += (_, _) =>
        {
            if (_lastSnapshot is not null)
            {
                DrawTrend(_lastSnapshot);
            }
        };

        _app.Store.StatisticsChanged += OnStatisticsChanged;
        _app.Theme.ThemeChanged += RedrawCharts;
        L10n.LanguageChanged += ApplyLocalizationAndReload;
        Loaded += (_, _) =>
        {
            Reload();
            _dayTimer.Start();
        };
        _dayTimer.Tick += (_, _) => RefreshAfterDateChange();
        Activated += (_, _) => RefreshAfterDateChange();
        Closed += (_, _) =>
        {
            _dayTimer.Stop();
            _reloadGeneration++;
            _app.Store.StatisticsChanged -= OnStatisticsChanged;
            _app.Theme.ThemeChanged -= RedrawCharts;
            L10n.LanguageChanged -= ApplyLocalizationAndReload;
        };
    }

    private void ApplyLocalizationAndReload()
    {
        ApplyLocalization();
        Reload();
    }

    private void ApplyLocalization()
    {
        Title = L10n.T("stats.title");
        TitleLabel.Text = L10n.T("stats.title");
        SubtitleLabel.Text = L10n.T("stats.subtitle");
        TrendHeader.Text = L10n.T("stats.trend");
        BreakdownHeader.Text = L10n.T("stats.breakdown");
        DonutTotalCaption.Text = L10n.T("stats.total");
        AppsHeader.Text = L10n.T("stats.apps.title");
        NoteText.Text = L10n.T("stats.note");
        TotalHeader.Text = L10n.T("stats.total");
        TopCategoryHeader.Text = L10n.T("stats.top_category");
    }

    private void OnStatisticsChanged()
    {
        Dispatcher.BeginInvoke(Reload);
    }

    private void OnPeriodClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && Enum.TryParse(raw, out StatisticsPeriod period))
        {
            _period = period;
            Reload();
        }
    }

    private Snapshot? _lastSnapshot;

    private void RefreshAfterDateChange()
    {
        if (IsLoaded && DateTime.Today != _requestedDay)
        {
            Reload();
        }
    }

    private async void Reload()
    {
        var generation = ++_reloadGeneration;
        var period = _period;
        var now = DateTime.Now;
        _requestedDay = now.Date;
        DrawPeriodButtons();
        try
        {
            var snapshot = await Task.Run(() => LoadSnapshot(period, now));
            if (generation != _reloadGeneration)
            {
                return;
            }
            _lastSnapshot = snapshot;
            TotalValue.Text = snapshot.Total.ToString("N0", L10n.Culture);
            TopCategory.Text = snapshot.LeadingCategory is { } leading
                ? string.Join(" · ", snapshot.Categories.Where(pair => pair.Value == snapshot.Categories[leading])
                    .Select(pair => L10n.T(pair.Key.LabelKey())))
                : L10n.T("stats.no_data");
            TopCategory.ToolTip = TopCategory.Text;
            RedrawCharts();
        }
        catch (Exception error)
        {
            App.UiLog($"Failed to load clipboard statistics: {error.GetType().Name}");
        }
    }

    private void RedrawCharts()
    {
        DrawPeriodButtons();
        if (_lastSnapshot is not { } snapshot)
        {
            return;
        }
        DrawTrend(snapshot);
        DrawDonut(snapshot);
        DrawCategoryTiles(snapshot);
        DrawApps(snapshot);
    }

    private Snapshot LoadSnapshot(StatisticsPeriod period, DateTime nowLocal)
    {
        var (startLocal, bucketMode) = period switch
        {
            StatisticsPeriod.Today => (nowLocal.Date, "hour"),
            StatisticsPeriod.Week => (nowLocal.Date.AddDays(-6), "day"),
            StatisticsPeriod.Month => (nowLocal.Date.AddDays(-29), "day"),
            StatisticsPeriod.HalfYear => (nowLocal.Date.AddMonths(-6), "week"),
            _ => (nowLocal.Date.AddYears(-1), "month"),
        };
        var endLocal = nowLocal.Date.AddDays(1);

        var fromBucket = StatisticsDatabase.DayBucket(startLocal);
        var toBucket = StatisticsDatabase.DayBucket(endLocal);
        var categoryEntries = period == StatisticsPeriod.Today
            ? _app.Statistics.HourlyEntries(fromBucket, toBucket)
            : _app.Statistics.DailyEntries(fromBucket, toBucket);
        var categories = new Dictionary<StatisticsCategory, long>();
        foreach (var entry in categoryEntries)
        {
            var category = (StatisticsCategory)entry.Category;
            categories[category] = categories.GetValueOrDefault(category) + entry.Count;
        }

        var countsByBucket = categoryEntries
            .GroupBy(entry => TrendBucket(DateTimeOffset.FromUnixTimeSeconds(entry.Bucket).LocalDateTime, bucketMode))
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Count));
        var trend = new List<(DateTime, long)>();
        var end = period == StatisticsPeriod.Today ? TrendBucket(nowLocal, bucketMode).AddHours(1) : endLocal;
        for (var cursor = TrendBucket(startLocal, bucketMode); cursor < end; cursor = NextTrendBucket(cursor, bucketMode))
        {
            trend.Add((cursor, countsByBucket.GetValueOrDefault(cursor)));
        }

        var apps = _app.Statistics.AppEntries(fromBucket, toBucket);
        var total = categories.Values.Sum();
        var leading = categories.OrderByDescending(kv => kv.Value).FirstOrDefault();
        return new Snapshot(total, categories, trend, apps,
            total > 0 ? leading.Key : null, period);
    }

    private static DateTime TrendBucket(DateTime dateTime, string mode) =>
        mode switch
        {
            "hour" => dateTime.Date.AddHours(dateTime.Hour),
            "week" => dateTime.Date.AddDays(-((7 + (int)dateTime.DayOfWeek
                - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek) % 7)),
            "month" => dateTime.Date.AddDays(1 - dateTime.Day),
            _ => dateTime.Date,
        };

    private static DateTime NextTrendBucket(DateTime bucket, string mode) =>
        mode switch
        {
            "hour" => bucket.AddHours(1),
            "week" => bucket.AddDays(7),
            "month" => bucket.AddMonths(1),
            _ => bucket.AddDays(1),
        };

    // ---- charts ---------------------------------------------------------------------------

    private void DrawTrend(Snapshot snapshot)
    {
        TrendCanvas.Children.Clear();
        const double plotHeight = 130;
        var width = TrendCanvas.ActualWidth;
        if (width <= 0)
        {
            return;
        }

        var max = snapshot.Trend.Count > 0 ? snapshot.Trend.Max(t => t.Item2) : 0;
        var axisMaximum = AxisMaximum(max);
        if (snapshot.Trend.Count == 0 || axisMaximum == 0)
        {
            TrendCanvas.Children.Add(new TextBlock
            {
                Text = L10n.T("stats.no_data"),
                Foreground = (Brush)FindResource("Text.Secondary"),
                FontSize = 12,
            });
            return;
        }

        const double topPadding = 7;
        var plotHeightWithPadding = plotHeight - topPadding;
        var labelBrush = (Brush)FindResource("Text.Secondary");
        var gridBrush = (Brush)FindResource("Divider");
        var ticks = new[] { 0L, axisMaximum / 2, axisMaximum }.Distinct()
            .Select(value => (Value: value, Label: new TextBlock
            {
                Text = value.ToString("N0", L10n.Culture),
                FontSize = 10,
                Foreground = labelBrush,
            })).ToList();
        foreach (var (_, label) in ticks)
        {
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        var plotLeft = ticks.Max(tick => tick.Label.DesiredSize.Width) + 8;
        var plotWidth = width - plotLeft;
        if (plotWidth <= 0)
        {
            return;
        }
        foreach (var (value, label) in ticks)
        {
            var y = plotHeight - plotHeightWithPadding * value / axisMaximum;
            Canvas.SetTop(label, y - label.DesiredSize.Height / 2);
            TrendCanvas.Children.Add(label);
            TrendCanvas.Children.Add(new Line
            {
                X1 = plotLeft, X2 = width, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, IsHitTestVisible = false,
            });
        }
        var barSlot = plotWidth / snapshot.Trend.Count;
        var barWidth = Math.Min(26, barSlot * 0.68);
        var labelFormat = snapshot.Period == StatisticsPeriod.Today ? "HH:mm" : "MM-dd";

        for (var i = 0; i < snapshot.Trend.Count; i++)
        {
            var (bucket, count) = snapshot.Trend[i];
            var barHeight = Math.Max(3, plotHeightWithPadding * count / (double)axisMaximum);
            var x = plotLeft + i * barSlot;
            var period = snapshot.Period switch
            {
                StatisticsPeriod.Today => bucket.ToString("g", L10n.Culture),
                StatisticsPeriod.HalfYear => string.Create(L10n.Culture, $"{bucket:d} – {bucket.AddDays(6):d}"),
                StatisticsPeriod.Year => bucket.ToString("Y", L10n.Culture),
                _ => bucket.ToString("d", L10n.Culture),
            };
            var slot = new Border
            {
                Width = barSlot,
                Height = plotHeight,
                Background = Brushes.Transparent,
                ToolTip = string.Create(L10n.Culture, $"{period}\n{L10n.T("stats.total")} · {count:N0}"),
                Child = new Rectangle
                {
                    Width = barWidth,
                    Height = barHeight,
                    RadiusX = Math.Min(3, barWidth / 2),
                    RadiusY = Math.Min(3, barWidth / 2),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Fill = new SolidColorBrush(count == 0
                        ? Color.FromArgb(31, 0x14, 0x6B, 0xF0)
                        : Color.FromRgb(0x14, 0x6B, 0xF0)),
                },
            };
            Canvas.SetLeft(slot, x);
            TrendCanvas.Children.Add(slot);
            ToolTipService.SetInitialShowDelay(slot, 180);
            if (i % 2 == 0)
            {
                AddAxisLabel(bucket, x + barSlot / 2);
            }
        }

        void AddAxisLabel(DateTime time, double center)
        {
            var label = new TextBlock
            {
                Text = time.ToString(labelFormat, L10n.Culture),
                FontSize = 10,
                Foreground = (Brush)FindResource("Text.Secondary"),
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelWidth = label.DesiredSize.Width;
            Canvas.SetLeft(label, Math.Clamp(center - labelWidth / 2, 0, Math.Max(0, width - labelWidth)));
            Canvas.SetTop(label, plotHeight + 2);
            TrendCanvas.Children.Add(label);
        }
    }

    private static long AxisMaximum(long max)
    {
        if (max <= 0)
        {
            return 0;
        }
        var power = (long)Math.Pow(10, Math.Floor(Math.Log10(max)));
        foreach (var factor in new[] { 2L, 4L, 10L })
        {
            var candidate = factor * power;
            if (candidate >= max)
            {
                return candidate;
            }
        }
        return 10 * power;
    }

    private void DrawDonut(Snapshot snapshot)
    {
        DonutCanvas.Children.Clear();
        BreakdownLegend.Children.Clear();
        DonutTotal.Text = snapshot.Total.ToString("N0", L10n.Culture);

        const double size = 130;
        const double thickness = 20;
        var center = new Point(size / 2, size / 2);
        var radius = size / 2 - thickness / 2;
        double startAngle = -90;
        var ordered = Enum.GetValues<StatisticsCategory>()
            .OrderByDescending(category => snapshot.Categories.GetValueOrDefault(category));

        foreach (var category in ordered)
        {
            var count = snapshot.Categories.GetValueOrDefault(category);
            if (count == 0) continue;
            var fraction = snapshot.Total > 0 ? count / (double)snapshot.Total : 0;
            var label = L10n.T(category.LabelKey());
            var percentage = fraction.ToString("P1", L10n.Culture);
            var brush = new SolidColorBrush(CategoryColors[category]);
            if (count > 0)
            {
                var angle = 360.0 * fraction;
                var arc = CreateArc(center, radius, startAngle, angle, thickness);
                arc.Stroke = brush;
                arc.ToolTip = $"{label} · {percentage}";
                DonutCanvas.Children.Add(arc);
                startAngle += angle;
            }

            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var share = new TextBlock
            {
                Text = percentage, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Text.Primary"),
                Margin = new Thickness(12, 0, 0, 0),
            };
            DockPanel.SetDock(share, Dock.Right);
            row.Children.Add(share);
            row.Children.Add(new Border
            {
                Width = 8, Height = 8, Background = brush, CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            });
            row.Children.Add(new TextBlock
            {
                Text = label, FontSize = 12, Foreground = (Brush)FindResource("Text.Primary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            BreakdownLegend.Children.Add(row);
        }
    }

    private void DrawCategoryTiles(Snapshot snapshot)
    {
        CategoryTiles.Children.Clear();
        foreach (var category in Enum.GetValues<StatisticsCategory>())
        {
            var count = snapshot.Categories.GetValueOrDefault(category);
            var fraction = snapshot.Total > 0 ? Math.Clamp(count / (double)snapshot.Total, 0, 1) : 0;
            var color = CategoryColors[category];
            var accent = new SolidColorBrush(color);
            var tint = new SolidColorBrush(Color.FromArgb(30, color.R, color.G, color.B));
            var tile = new Border
            {
                Background = (Brush)FindResource("SectionCard.Background"),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(4),
                Padding = new Thickness(12, 10, 12, 10),
            };
            var content = new DockPanel();
            var icon = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = tint,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = category.ToFilter().IconGlyph(),
                    FontFamily = (FontFamily)FindResource("GlyphFont"),
                    FontSize = 14,
                    Foreground = accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            content.Children.Add(icon);

            var summary = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var heading = new DockPanel();
            var number = new TextBlock
            {
                Text = count.ToString("N0", L10n.Culture),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Text.Primary"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(number, Dock.Right);
            heading.Children.Add(number);
            heading.Children.Add(new TextBlock
            {
                Text = L10n.T(category.LabelKey()),
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Primary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            summary.Children.Add(heading);
            var fill = new Grid();
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - fraction, GridUnitType.Star) });
            fill.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = accent });
            summary.Children.Add(new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = tint,
                Margin = new Thickness(0, 6, 0, 0),
                Child = fill,
            });
            content.Children.Add(summary);
            tile.Child = content;
            tile.ToolTip = string.Create(L10n.Culture, $"{L10n.T(category.LabelKey())} · {count:N0} ({fraction:P1})");
            CategoryTiles.Children.Add(tile);
        }
    }

    private static System.Windows.Shapes.Path CreateArc(Point center, double radius, double startAngle, double sweep, double thickness)
    {
        var startRadians = startAngle * Math.PI / 180;
        var endRadians = (startAngle + sweep) * Math.PI / 180;
        var startPoint = new Point(center.X + radius * Math.Cos(startRadians), center.Y + radius * Math.Sin(startRadians));
        var endPoint = new Point(center.X + radius * Math.Cos(endRadians), center.Y + radius * Math.Sin(endRadians));
        Geometry geometry = sweep >= 360
            ? new EllipseGeometry(center, radius, radius)
            : new PathGeometry(new[]
            {
                new PathFigure(startPoint, new[]
                {
                    new ArcSegment(endPoint, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true),
                }, false),
            });
        return new System.Windows.Shapes.Path
        {
            Data = geometry,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
        };
    }

    private void DrawApps(Snapshot snapshot)
    {
        AppsHost.Children.Clear();
        if (snapshot.Apps.Count == 0)
        {
            AppsHost.Children.Add(new TextBlock
            {
                Text = L10n.T("stats.apps.empty"),
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Secondary"),
            });
            return;
        }
        var totalAppCopies = snapshot.Apps.Sum(a => a.Count);
        var retainedPaths = _app.Store.Items
            .Select(item => item.SourceApp)
            .OfType<ClipboardSourceApp>()
            .Where(app => !string.IsNullOrWhiteSpace(app.ExecutablePath))
            .GroupBy(app => app.ProcessId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().ExecutablePath, StringComparer.OrdinalIgnoreCase);
        foreach (var app in snapshot.Apps)
        {
            var fraction = totalAppCopies > 0 ? app.Count / (double)totalAppCopies : 0;
            var grid = new Grid { Margin = new Thickness(6, 4, 6, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var isDevice = string.Equals(app.ProcessId, "device", StringComparison.OrdinalIgnoreCase)
                || app.ProcessId.StartsWith("device:", StringComparison.OrdinalIgnoreCase);
            var source = new ClipboardSourceAppOption(app.ProcessId, app.Name,
                app.ExecutablePath ?? retainedPaths.GetValueOrDefault(app.ProcessId));
            var icon = SourceIcon.Create(isDevice || app.IsDesktopDevice ? null : source, 18,
                isDevice ? SourceIcon.DeviceGlyph : SourceIcon.DesktopGlyph);
            icon.Margin = new Thickness(0, 0, 8, 0);
            grid.Children.Add(icon);

            var displayName = app.IsDesktopDevice
                ? app.DesktopPlatformLabel is { } platform ? $"{platform} · {app.Name}" : app.Name
                : source.DisplayName;
            var name = new TextBlock
            {
                Text = displayName,
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Primary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = displayName,
            };
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var count = new TextBlock
            {
                Text = string.Create(L10n.Culture, $"{app.Count:N0} · {fraction:P1}"),
                FontSize = 11,
                Foreground = (Brush)FindResource("Text.Secondary"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            Grid.SetColumn(count, 2);
            grid.Children.Add(count);
            AppsHost.Children.Add(grid);
        }
    }

    private void DrawPeriodButtons()
    {
        foreach (var child in PeriodHost.Children.OfType<Button>())
        {
            var selected = (StatisticsPeriod)int.Parse((string)child.Tag, CultureInfo.InvariantCulture);
            if (child.Content is TextBlock textBlock)
            {
                textBlock.Text = PeriodLabel(selected);
            }
            else
            {
                child.Content = PeriodLabel(selected);
            }
            child.Background = selected == _period
                ? (Brush)FindResource("Chip.Selected.Background")
                : (Brush)FindResource("Chip.Unselected.Background");
            child.Foreground = selected == _period
                ? (Brush)FindResource("Chip.Selected.Foreground")
                : (Brush)FindResource("Text.Primary");
        }
    }

    private string PeriodLabel(StatisticsPeriod period) => period switch
    {
        StatisticsPeriod.Today => L10n.T("stats.period.today"),
        StatisticsPeriod.Week => L10n.T("stats.period.week"),
        StatisticsPeriod.Month => L10n.T("stats.period.month"),
        StatisticsPeriod.HalfYear => L10n.T("stats.period.halfYear"),
        _ => L10n.T("stats.period.year"),
    };
}
