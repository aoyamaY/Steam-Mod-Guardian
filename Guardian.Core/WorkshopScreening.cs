using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Guardian.Core;

public sealed record WorkshopScanOptions(IReadOnlySet<string> TrustedAuthors, bool ShowTitles,
    IReadOnlyList<string> SteamWorkshopRoots);
public sealed record WorkshopCounts(long? Ratings, long? Awards);

public static class WorkshopScreening
{
    private static readonly TimeSpan Window = TimeSpan.FromDays(7);
    private static readonly Regex RatingsMarkup = new("""class="numRatings"[^>]*>\s*([0-9,]+)\s+ratings?\s*<""", RegexOptions.IgnoreCase);
    private static readonly Regex AwardMarkup = new("\\bdata-reactioncount=\"([0-9]{1,9})\"");

    internal sealed record Item(string AppId, string Id, string Title, string AuthorId, long? Subscribers, long? Views, DateTimeOffset? Published);
    internal sealed record Result(Item Item, bool Trusted, List<Evidence> Evidence);

    public static bool IsAuthorId(string? value) =>
        value is { Length: 17 } && ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && (id >> 32) == 0x01100001 && (uint)id != 0;

    private static bool IsRecent(DateTimeOffset? published, DateTimeOffset now) =>
        published is DateTimeOffset created && created >= now - Window && created <= now;

    public static List<Evidence> Evaluate(long? subscribers, long? views, DateTimeOffset? published,
        DateTimeOffset now, WorkshopCounts? counts)
    {
        var evidence = new List<Evidence>();
        if (!IsRecent(published, now)) return evidence;
        if (subscribers is long count && views is long visitors && count > visitors)
            evidence.Add(new("工坊订阅数大于访问数", Risk.High, "Steam 创意工坊", $"当前订阅 {count:N0}，独立访问 {visitors:N0}。"));
        if (subscribers is not > 0) return evidence;

        void AddCount(string label, long? value)
        {
            if (value is long total && total > subscribers.Value / 10)
                evidence.Add(new($"工坊{label}短期异常", Risk.High, "Steam 创意工坊",
                    $"发布于 {published!.Value.ToLocalTime():g}，累计{label} {total:N0}，占当前 {subscribers.Value:N0} 个订阅的 {(decimal)total / subscribers.Value:P1}。"));
        }

        AddCount("评价", counts?.Ratings);
        AddCount("奖励", counts?.Awards);
        return evidence;
    }

    public static WorkshopCounts ParsePage(string html, string id)
    {
        // Only read the Steam-generated header. Descriptions and user comments can contain arbitrary text.
        if (!html.Contains($"var publishedfileid = '{id}';", StringComparison.Ordinal))
            return new(null, null);
        int end = html.IndexOf("class=\"workshopItemDescriptionTitle\"", StringComparison.Ordinal);
        if (end < 0) return new(null, null);
        string header = html[..end];
        var rating = RatingsMarkup.Match(header);
        long? ratings = rating.Success && long.TryParse(rating.Groups[1].Value, NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture, out var count) ? count : null;
        int awardsStart = header.IndexOf("class=\"workshopItemRatings\"", StringComparison.Ordinal);
        long? awards = null;
        if (awardsStart >= 0)
        {
            var matches = AwardMarkup.Matches(header, awardsStart);
            if (matches.Count > 0)
            {
                awards = 0;
                foreach (Match match in matches) awards += int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (header.Contains("class=\"review_award_ctn\"", StringComparison.Ordinal)
                && !header.Contains("class=\"review_award ", StringComparison.Ordinal))
                awards = 0;
        }
        return new(ratings, awards);
    }

    internal static async Task<Dictionary<string, Result>> ResolveAsync(IEnumerable<(string AppId, string Id)> locations,
        WorkshopScanOptions options, List<string> warnings, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var scope = locations.ToHashSet();
        if (scope.Count == 0) return [];
        var ids = scope.Select(item => item.Id).Distinct().ToArray();
        var items = new Dictionary<string, Item>();
        progress?.Report(new(0, 0, "正在查询 Steam 工坊作者和订阅数据…"));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        foreach (var batch in ids.Chunk(50))
        {
            try
            {
                var fields = new List<KeyValuePair<string, string>> { new("itemcount", batch.Length.ToString(CultureInfo.InvariantCulture)) };
                for (int i = 0; i < batch.Length; i++) fields.Add(new($"publishedfileids[{i}]", batch[i]));
                using var content = new FormUrlEncodedContent(fields);
                using var response = await client.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", content, ct);
                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                foreach (var entry in doc.RootElement.GetProperty("response").GetProperty("publishedfiledetails").EnumerateArray())
                {
                    string id = Value(entry, "publishedfileid");
                    string app = Value(entry, "consumer_app_id");
                    if (Number(entry, "result") != 1 || !batch.Contains(id) || !scope.Contains((app, id))) continue;
                    var timestamp = Number(entry, "time_created");
                    items[id] = new(app, id, WorkshopNames.Clean(Value(entry, "title")), Value(entry, "creator"),
                        Number(entry, "subscriptions"), Number(entry, "views"),
                        timestamp is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(timestamp.Value) : null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                warnings.Add("Steam 工坊详情查询失败：" + ex.Message);
                break;
            }
        }
        if (items.Count < scope.Count)
            warnings.Add($"{scope.Count - items.Count} 个工坊项目未取得 Steam 详情，继续检测其本地文件。");
        if (items.Count == 0) return [];

        var now = DateTimeOffset.UtcNow;
        bool Trusted(Item item) => IsAuthorId(item.AuthorId) && options.TrustedAuthors.Contains(item.AuthorId);
        var countsById = new ConcurrentDictionary<string, WorkshopCounts>();
        var pending = items.Values.Where(item => IsRecent(item.Published, now) && !Trusted(item) && item.Subscribers is > 0).ToList();
        int rateLimited = 0;
        int done = 0;
        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (item, token) =>
            {
                if (Volatile.Read(ref rateLimited) != 0) return;
                try
                {
                    using var response = await client.GetAsync($"https://steamcommunity.com/sharedfiles/filedetails/?id={item.Id}&l=english", token);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests) Interlocked.Exchange(ref rateLimited, 1);
                    if (!response.IsSuccessStatusCode) return;
                    countsById[item.Id] = ParsePage(await response.Content.ReadAsStringAsync(token), item.Id);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (HttpRequestException) { }
                finally { progress?.Report(new(Interlocked.Increment(ref done), pending.Count, "正在读取 Steam 工坊评价和奖励…")); }
            });

        var results = new Dictionary<string, Result>();
        foreach (var item in items.Values)
        {
            bool trusted = Trusted(item);
            results[item.Id] = new(item, trusted, trusted ? [] :
                Evaluate(item.Subscribers, item.Views, item.Published, now, countsById.GetValueOrDefault(item.Id)));
        }
        int missing = pending.Count(item => !countsById.TryGetValue(item.Id, out var counts) || counts.Ratings == null || counts.Awards == null);
        if (missing > 0) warnings.Add($"{missing} 个近期发布的工坊项目的评价或奖励数据不完整，缺失指标未用于判定。");
        return results;
    }

    private static string Value(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => ""
        } : "";

    private static long? Number(JsonElement item, string name) =>
        long.TryParse(Value(item, name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
