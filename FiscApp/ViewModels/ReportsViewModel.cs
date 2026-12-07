using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FiscApp.Models;
using FiscApp.Services;
using FiscApp.Services.Interfaces;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace FiscApp.ViewModels;

/// <summary>
/// Backs the Reports and Insights page. Builds three LiveCharts2 series from the shared
/// FinanceDataStore:
///   1. TrendSeries/TrendXAxes — a line chart of total expense amounts per day (all-time).
///   2. BudgetVsActualSeries/BudgetXAxes — a grouped bar chart comparing each category's
///      MonthlyLimit against what was actually spent in it THIS MONTH (via
///      FinanceDataStore.GetSpentAmount, the same derived calculation BudgetViewModel uses).
///   3. CategoryBreakdownSeries — a pie chart of this month's spending by category.
/// Plus a few plain-text "insights" for the current month (income, expenses, net, top category,
/// categories over budget).
///
/// Everything is rebuilt from scratch whenever the transactions or categories change, AND
/// whenever the day/night theme flips (ThemeService.ThemeChanged). The charts are drawn with
/// SkiaSharp paints created in C#, so unlike XAML controls they can't use {DynamicResource};
/// rebuilding them with fresh colors is how they follow the time-of-day theme.
/// Logs counts only - never amounts or category names.
/// </summary>
public partial class ReportsViewModel : BaseViewModel
{
    private readonly IFinanceDataStore store;
    private readonly ILogger<ReportsViewModel> logger;
    private readonly DateTime currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    private ISeries[] trendSeries = Array.Empty<ISeries>();

    [ObservableProperty]
    private Axis[] trendXAxes = Array.Empty<Axis>();

    [ObservableProperty]
    private Axis[] trendYAxes = Array.Empty<Axis>();

    [ObservableProperty]
    private ISeries[] budgetVsActualSeries = Array.Empty<ISeries>();

    [ObservableProperty]
    private Axis[] budgetXAxes = Array.Empty<Axis>();

    [ObservableProperty]
    private Axis[] budgetYAxes = Array.Empty<Axis>();

    [ObservableProperty]
    private ISeries[] categoryBreakdownSeries = Array.Empty<ISeries>();

    // Legend text paint for all charts — bound in Reports.xaml (LegendTextPaint) so the legend
    // text is readable on both the light (day) and dark (night) backgrounds.
    [ObservableProperty]
    private SolidColorPaint legendTextPaint = new SolidColorPaint(SKColors.Black);

    // ── Month-at-a-glance insights (bound to the summary card at the top of Reports.xaml) ──
    [ObservableProperty]
    private string monthLabel = string.Empty;

    [ObservableProperty]
    private string incomeText = string.Empty;

    [ObservableProperty]
    private string expensesText = string.Empty;

    [ObservableProperty]
    private string netText = string.Empty;

    [ObservableProperty]
    private string topCategoryText = string.Empty;

    [ObservableProperty]
    private string overBudgetText = string.Empty;

    public ReportsViewModel(IFinanceDataStore store, ThemeService themeService, ILogger<ReportsViewModel> logger)
    {
        this.store = store;
        this.logger = logger;

        RefreshCharts();

        store.Transactions.CollectionChanged += (_, _) =>
        {
            RefreshCharts();
        };
        store.Categories.CollectionChanged += (_, _) =>
        {
            SubscribeToCategoryChanges();
            RefreshCharts();
        };
        SubscribeToCategoryChanges();

        // DYNAMIC THEME: repaint the charts with the new day/night colors when the theme flips.
        themeService.ThemeChanged += (_, _) =>
        {
            RefreshCharts();
        };
    }

    private void SubscribeToCategoryChanges()
    {
        foreach (BudgetCategory category in store.Categories)
        {
            category.PropertyChanged -= OnCategoryPropertyChanged;
            category.PropertyChanged += OnCategoryPropertyChanged;
        }
    }

    private void OnCategoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshCharts();
    }

    // Converts a MAUI Color (from the app's resource dictionaries) into the SkiaSharp color
    // LiveCharts draws with.
    private static SKColor ToSk(Color c)
    {
        SKColor color = new SKColor((byte)(c.Red * 255), (byte)(c.Green * 255), (byte)(c.Blue * 255), (byte)(c.Alpha * 255));

        return color;
    }

    // Reads a color from Colors.xaml / ThemeService by key and converts it for LiveCharts.
    private static SKColor Resource(string key, Color fallback)
    {
        SKColor color = ToSk(ThemeService.GetColor(key, fallback));

        return color;
    }

    // An axis whose labels and grid lines use the current theme colors.
    private static Axis ThemedAxis(SKColor textColor, SKColor gridColor, string[]? labels = null)
    {
        Axis axis = new Axis
        {
            Labels = labels,
            LabelsPaint = new SolidColorPaint(textColor),
            SeparatorsPaint = new SolidColorPaint(gridColor) { StrokeThickness = 1 },
            TextSize = 11
        };

        return axis;
    }

    // Rebuilds all chart data. Assigning new arrays to the [ObservableProperty] fields raises
    // PropertyChanged, which is what makes the bound charts redraw.
    private void RefreshCharts()
    {
        // ── Theme colors for this rebuild ─────────────────────────────────────────────────
        // Text/grid colors are DYNAMIC (change day ↔ night); series colors are the STATIC
        // semantic colors, so the charts use the same palette as the buttons and budget bars.
        SKColor textColor = Resource("SecondaryTextColor", Colors.Gray);
        SKColor gridColor = Resource("DividerColor", Colors.LightGray);
        SKColor accent = Resource("AccentColor", Colors.Blue);
        SKColor danger = Resource("DangerColor", Colors.Red);
        SKColor cardBackground = Resource("CardBackgroundColor", Colors.White);

        LegendTextPaint = new SolidColorPaint(Resource("PrimaryTextColor", Colors.Black));

        // 1) Spending trend: total expenses per calendar day, oldest to newest.
        List<IGrouping<DateTime, Transaction>> grouped = store.Transactions
            .Where(t =>
                t.Type == TransactionType.Expense)
            .GroupBy(t =>
                t.Date.Date)
            .OrderBy(g =>
                g.Key)
            .ToList();

        double[] dailyTotals = grouped
            .Select(g =>
                (double)g.Sum(t =>
                    t.Amount))
            .ToArray();
        string[] dayLabels = grouped
            .Select(g =>
                g.Key.ToString("MMM d"))
            .ToArray();

        TrendSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "Spending",
                Values = dailyTotals,
                Stroke = new SolidColorPaint(accent) { StrokeThickness = 3 },
                Fill = null,
                GeometryStroke = new SolidColorPaint(accent) { StrokeThickness = 3 },
                GeometryFill = new SolidColorPaint(cardBackground)
            }
        };

        TrendXAxes = new Axis[] { ThemedAxis(textColor, gridColor, dayLabels) };
        TrendYAxes = new Axis[] { ThemedAxis(textColor, gridColor) };

        // 2) Budget vs. actual: compute each category's spend for the current month once,
        //    then reuse it for the bar chart, the pie chart and the insights.
        List<BudgetCategory> categories = store.Categories.ToList();
        Dictionary<BudgetCategory, decimal> spentThisMonth = categories.ToDictionary(
            c =>
                c,
            c =>
                store.GetSpentAmount(c, currentMonth));

        BudgetVsActualSeries = new ISeries[]
        {
            new ColumnSeries<double>
            {
                Name = "Budget",
                Values = categories
                    .Select(c =>
                        (double)c.MonthlyLimit)
                    .ToArray(),
                Fill = new SolidColorPaint(accent)
            },
            new ColumnSeries<double>
            {
                Name = "Spent",
                Values = categories
                    .Select(c =>
                        (double)spentThisMonth[c])
                    .ToArray(),
                Fill = new SolidColorPaint(danger)
            }
        };

        // Long category names used to overlap each other along the bottom of this chart.
        // Rotating them and shrinking the font gives LiveCharts room to lay each label out
        // diagonally instead of on top of its neighbor.
        string[] categoryNames = categories
            .Select(c =>
                c.Name)
            .ToArray();
        Axis budgetX = ThemedAxis(textColor, gridColor, categoryNames);
        budgetX.LabelsRotation = 15;
        budgetX.ForceStepToMin = true;
        budgetX.MinStep = 1;
        BudgetXAxes = new Axis[] { budgetX };
        BudgetYAxes = new Axis[] { ThemedAxis(textColor, gridColor) };

        // 3) Category breakdown pie: one slice per category (skipping $0 categories). Slices
        //    cycle through the app's semantic palette instead of LiveCharts' default colors.
        SKColor[] palette =
        [
            accent,
            Resource("SuccessColor", Colors.Green),
            Resource("WarningColor", Colors.Orange),
            danger,
            Resource("Tertiary", Colors.DarkBlue),
            Resource("SecondaryDarkText", Colors.LightBlue)
        ];

        CategoryBreakdownSeries = categories
            .Where(c =>
                spentThisMonth[c] > 0)
            .Select((c, i) =>
            {
                ISeries slice = new PieSeries<double>
                {
                    Name = c.Name,
                    Values = new double[] { (double)spentThisMonth[c] },
                    Fill = new SolidColorPaint(palette[i % palette.Length])
                };

                return slice;
            })
            .ToArray();

        RefreshInsights(categories, spentThisMonth);
        logger.LogDebug("Reports rebuilt: {DayCount} days of spending, {CategoryCount} categories",
            grouped.Count, categories.Count);
    }

    // Plain-text insights for the current month, shown in the summary card on Reports.xaml.
    private void RefreshInsights(List<BudgetCategory> categories, Dictionary<BudgetCategory, decimal> spentThisMonth)
    {
        List<Transaction> thisMonth = store.Transactions
            .Where(t =>
                t.Date.Year == currentMonth.Year && t.Date.Month == currentMonth.Month)
            .ToList();

        decimal income = thisMonth
            .Where(t =>
                t.Type == TransactionType.Income)
            .Sum(t =>
                t.Amount);
        decimal expenses = thisMonth
            .Where(t =>
                t.Type == TransactionType.Expense)
            .Sum(t =>
                t.Amount);
        decimal net = income - expenses;

        MonthLabel = currentMonth.ToString("MMMM yyyy");
        IncomeText = $"Income: {income:C}";
        ExpensesText = $"Expenses: {expenses:C}";
        NetText = net >= 0
            ? $"Saved: {net:C}"
            : $"Overspent: {-net:C}";

        KeyValuePair<BudgetCategory, decimal> top = spentThisMonth
            .Where(kv =>
                kv.Value > 0)
            .OrderByDescending(kv =>
                kv.Value)
            .FirstOrDefault();
        TopCategoryText = top.Key is null
            ? "Top category: no spending yet"
            : $"Top category: {top.Key.Name} ({top.Value:C})";

        List<string> over = categories
            .Where(c =>
                spentThisMonth[c] > c.MonthlyLimit)
            .Select(c =>
                c.Name)
            .ToList();
        OverBudgetText = over.Count == 0
            ? "All categories are within budget."
            : $"Over budget: {string.Join(", ", over)}";
    }
}
