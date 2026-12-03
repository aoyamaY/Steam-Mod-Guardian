using Guardian.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Guardian.App;

public partial class MainWindow
{
    private const string AuthorsFile = "trusted-authors.json";
    private sealed record ModePreference(bool Quick, string GameId = "");
    private sealed record QuickFinding(string Name, string Reason, string WorkshopId, string AuthorId, string Details);
    private ModePreference scanMode = new(false);
    private HashSet<string> trustedAuthors = [];
    private ScanReport? quickReport;

    private void LoadScanPreferences()
    {
        try { trustedAuthors = ProfileStore.Load<HashSet<string>>(AuthorsFile) ?? []; }
        catch (Exception ex) { StartupLog.Write("Trusted authors load: " + ex); }
        try
        {
            var saved = ProfileStore.Load<ModePreference>("scan-mode.json");
            if (saved != null) { SetMode(saved, false); return; }
        }
        catch (Exception ex) { StartupLog.Write("Scan mode load: " + ex); }

        var dialog = new GlassWindow(this, "选择扫描模式", 540, 315, false);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = "快速模式适合检查单个 Steam 游戏，只显示文件下载线索和工坊统计异常。专业模式提供完整结果、目录配置和分析工具。你可以随时从标题栏切换。",
            TextWrapping = TextWrapping.Wrap, LineHeight = 24, Margin = new Thickness(0, 8, 0, 20)
        });
        var buttons = new WrapPanel();
        var quick = dialog.ActionButton("使用快速模式", true);
        var professional = dialog.ActionButton("使用专业模式");
        bool choseMode = false;
        quick.Click += (_, _) => { choseMode = true; dialog.DialogResult = true; };
        professional.Click += (_, _) => { choseMode = true; dialog.DialogResult = false; };
        buttons.Children.Add(quick);
        buttons.Children.Add(professional);
        panel.Children.Add(buttons);
        dialog.SetBody(panel);
        SetMode(new(dialog.ShowModal() == true), choseMode);
    }

    private void SwitchMode_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (!scanMode.Quick) { CaptureProfile(); RefreshQuickGames(); }
        SetMode(scanMode with { Quick = !scanMode.Quick }, true);
    }

    private void SetMode(ModePreference preference, bool save)
    {
        scanMode = preference;
        QuickPanel.Visibility = preference.Quick ? Visibility.Visible : Visibility.Collapsed;
        ProfessionalPanel.Visibility = preference.Quick ? Visibility.Collapsed : Visibility.Visible;
        ModeCaption.Text = preference.Quick ? "模组安全卫士 · 快速模式" : "模组安全卫士 · 专业模式";
        ModeButton.Content = preference.Quick ? "切换到专业模式" : "切换到快速模式";
        ResizeForMode(preference.Quick);
        if (save) SaveScanMode();
    }

    private void ResizeForMode(bool quick)
    {
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        var work = AcrylicChrome.WorkArea(this);
        double centerX = Left + ActualWidth / 2;
        double centerY = Top + ActualHeight / 2;
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !work.Contains(new Point(centerX, centerY)))
        {
            centerX = work.Left + work.Width / 2;
            centerY = work.Top + work.Height / 2;
        }
        MinWidth = Math.Min(quick ? 720 : 1000, work.Width);
        MinHeight = Math.Min(quick ? 520 : 650, work.Height);
        Width = Math.Min(quick ? 980 : 1500, work.Width);
        Height = Math.Min(quick ? 690 : 850, work.Height);
        Left = Math.Clamp(centerX - Width / 2, work.Left, work.Left + Math.Max(0, work.Width - Width));
        Top = Math.Clamp(centerY - Height / 2, work.Top, work.Top + Math.Max(0, work.Height - Height));
    }

    private void SaveScanMode()
    {
        try { ProfileStore.Save("scan-mode.json", scanMode); }
        catch (Exception ex) { StartupLog.Write("Scan mode save: " + ex); }
    }

    private void WorkshopSettings_Click(object sender, RoutedEventArgs e)
    {
        InvalidateReport();
        try { CaptureProfile(); PersistProfile(); }
        catch (Exception ex) { StartupLog.Write("Workshop settings save: " + ex); }
    }

    private string[] QuickRoots(SteamGame game) =>
        ProfileStore.RootsFor([game], extraRoots, []).ToArray();

    private void RefreshQuickGames()
    {
        var games = catalog.Where(game => QuickRoots(game).Length > 0)
            .OrderBy(game => game.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var previousId = scanMode.GameId;
        QuickGameBox.ItemsSource = games;
        QuickGameBox.SelectedItem = games.FirstOrDefault(game => game.AppId == previousId);
        if (QuickGameBox.SelectedItem == null)
            ShowQuickReport(null, games.Count == 0 ? "没有识别到可扫描的游戏模组目录。" : "请选择游戏并开始扫描。");
        UpdateQuickControls();
    }

    private void QuickGame_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (QuickGameBox.SelectedItem is SteamGame game && game.AppId != scanMode.GameId)
        {
            scanMode = scanMode with { GameId = game.AppId };
            SaveScanMode();
            ShowQuickReport(null);
        }
        UpdateQuickControls();
    }

    private void UpdateQuickControls()
    {
        QuickScanButton.IsEnabled = !Busy && QuickGameBox.SelectedItem is SteamGame;
        QuickCancelButton.IsEnabled = cts != null;
        QuickGameBox.IsEnabled = !detecting && cts == null;
    }

    private WorkshopScanOptions WorkshopOptions(bool titles) =>
        new(trustedAuthors, titles, catalog.SelectMany(game => game.Roots)
            .Where(root => Path.GetFileName(Path.GetDirectoryName(root))?.Equals("content", StringComparison.OrdinalIgnoreCase) == true
                && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(root)))?.Equals("workshop", StringComparison.OrdinalIgnoreCase) == true)
            .ToArray());

    private async void QuickScan_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || QuickGameBox.SelectedItem is not SteamGame game) return;
        var roots = QuickRoots(game);
        var options = WorkshopOptions(true);
        using var cancellation = new CancellationTokenSource();
        cts = cancellation;
        var token = cancellation.Token;
        ShowQuickReport(null, "正在扫描模组…");
        UpdateQuickControls();
        ModeButton.IsEnabled = false;
        SetProgressState(true, 0);
        var progress = new Progress<ScanProgress>(p =>
        {
            if (closed || cts != cancellation) return;
            SetProgressState(true, p.Total == 0 ? 0 : 100.0 * p.Done / p.Total);
            Status.Text = p.Total > 0 ? $"{p.Done}/{p.Total}  {p.File}" : p.File;
        });
        try
        {
            var result = await Task.Run(() => new Scanner().ScanAsync(roots, false, progress, token, workshop: options));
            token.ThrowIfCancellationRequested();
            if (closed) return;
            ShowQuickReport(result);
            Status.Text = $"已完成 {game.DisplayName} 的扫描 · 信任作者跳过 {result.TrustedItemsSkipped} 个模组 · 警告 {result.Warnings.Count} 条";
        }
        catch (OperationCanceledException)
        {
            if (!closed) { ShowQuickReport(null, "扫描已取消。"); Status.Text = "已取消快速扫描。"; }
        }
        catch (Exception ex)
        {
            StartupLog.Write("Quick scan failed: " + ex);
            if (!closed) { ShowQuickReport(null, "扫描失败。"); Status.Text = ex.Message; }
        }
        finally
        {
            cts = null;
            if (!closed) { SetProgressState(false); ModeButton.IsEnabled = true; UpdateQuickControls(); }
        }
    }

    private void ShowQuickReport(ScanReport? result, string? hint = null)
    {
        quickReport = result;
        var findings = result?.Files
            .Where(row => row.IsWorkshopFinding || DownloadRiskPolicy.IsFileDownload(row.DownloadLabel))
            .GroupBy(row => row.WorkshopId.Length > 0 ? row.WorkshopId : row.ModDirectory.Length > 0 ? row.ModDirectory : row.Path,
                StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var row = group.OrderBy(item => item.IsWorkshopFinding).First();
                var reasons = group.SelectMany(item => item.IsWorkshopFinding
                    ? item.Analysis.Evidence.Select(evidence => evidence.Rule) : [item.DownloadLabel]).Distinct();
                var lines = group.SelectMany(item => item.IsWorkshopFinding
                    ? item.Analysis.Evidence.Select(evidence => $"{evidence.Rule} · {evidence.Detail}")
                    : [$"{item.FileName} · {item.DownloadLabel}"]);
                return new QuickFinding(row.Mod, string.Join("；", reasons), row.WorkshopId, row.AuthorId,
                    string.Join(Environment.NewLine, lines.Distinct()));
            })
            .OrderBy(finding => finding.Name, StringComparer.CurrentCultureIgnoreCase).ToList() ?? [];
        QuickResults.ItemsSource = findings;
        if (findings.Count > 0) QuickResults.SelectedIndex = 0;
        QuickHint.Visibility = findings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QuickHint.Text = hint ?? (result == null ? "请选择游戏并开始扫描。" :
            result.Warnings.Count > 0 ? "未发现高危线索。部分数据或检测未完成，请查看扫描警告。" : "本次未发现文件下载线索或工坊统计异常。");
        QuickCount.Text = result == null ? "高危模组" : $"高危模组 · {findings.Count}";
        QuickWarnings.IsEnabled = result?.Warnings.Count > 0;
    }

    private void QuickResult_Changed(object sender, SelectionChangedEventArgs e)
    {
        var finding = QuickResults.SelectedItem as QuickFinding;
        QuickDetails.Text = finding == null ? "" : finding.Details +
            (WorkshopScreening.IsAuthorId(finding.AuthorId) ? $"\n作者 SteamID64 {finding.AuthorId}" : "");
        QuickDetails.Visibility = finding == null ? Visibility.Collapsed : Visibility.Visible;
        QuickWorkshopButton.IsEnabled = ulong.TryParse(finding?.WorkshopId, out _);
        QuickTrustButton.IsEnabled = WorkshopScreening.IsAuthorId(finding?.AuthorId);
    }

    private void QuickWarnings_Click(object sender, RoutedEventArgs e)
    {
        if (quickReport != null) GlassMessage.Show(this, string.Join(Environment.NewLine, quickReport.Warnings), "扫描警告");
    }

    private void TrustSelected_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        string? id = scanMode.Quick ? (QuickResults.SelectedItem as QuickFinding)?.AuthorId : (Results.SelectedItem as ScanRow)?.AuthorId;
        if (!WorkshopScreening.IsAuthorId(id)) return;
        if (GlassMessage.Show(this, $"将 SteamID64 {id} 加入白名单？此作者在 Steam 工坊中的所有模组都将跳过检测。",
            "信任作者", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        SaveTrustedAuthors([.. trustedAuthors, id!], this);
    }

    private bool SaveTrustedAuthors(HashSet<string> authors, Window owner)
    {
        try { ProfileStore.Save(AuthorsFile, authors); }
        catch (Exception ex) { GlassMessage.Show(owner, ex.Message, "保存作者白名单失败"); return false; }
        trustedAuthors = authors;
        InvalidateReport();
        Status.Text = "已更新作者白名单。请重新扫描。";
        return true;
    }

    private void TrustedAuthors_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var dialog = new GlassWindow(this, "信任作者 · Steam 白名单", 620, 440);
        var panel = new DockPanel { Margin = new Thickness(12) };
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        top.Children.Add(new TextBlock
        {
            Text = "输入作者的 SteamID64 或 steamcommunity.com/profiles/ 数字资料链接。白名单中的作者在 Steam 工坊的全部模组均跳过检测。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        var input = new TextBox { Margin = new Thickness(0, 0, 0, 8), MaxLength = 200 };
        var actions = new WrapPanel();
        var add = dialog.ActionButton("添加作者", true);
        var remove = dialog.ActionButton("移除所选作者");
        remove.IsEnabled = false;
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        top.Children.Add(input);
        top.Children.Add(actions);
        top.Children.Add(message);
        actions.Children.Add(add);
        actions.Children.Add(remove);
        var list = new ListBox();
        panel.Children.Add(list);
        void Refresh() => list.ItemsSource = trustedAuthors.Order().ToList();
        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedItem is string;
        add.Click += (_, _) =>
        {
            string id = input.Text.Trim();
            if (Uri.TryCreate(id.StartsWith("steamcommunity.com/", StringComparison.OrdinalIgnoreCase) ? "https://" + id : id,
                    UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Host == "steamcommunity.com")
            {
                var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts is ["profiles", var profileId]) id = profileId;
            }
            if (!WorkshopScreening.IsAuthorId(id)) { message.Text = "请输入有效的作者 SteamID64 或数字资料链接。"; return; }
            if (trustedAuthors.Contains(id)) { message.Text = "该作者已在白名单中。"; return; }
            if (SaveTrustedAuthors([.. trustedAuthors, id], dialog)) { input.Clear(); message.Text = "已添加作者。"; Refresh(); }
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is string id && SaveTrustedAuthors(trustedAuthors.Where(value => value != id).ToHashSet(), dialog))
            { message.Text = "已移除作者。"; Refresh(); }
        };
        Refresh();
        dialog.SetBody(panel);
        dialog.ShowModal();
    }
}
