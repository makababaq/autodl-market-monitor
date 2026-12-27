using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AutoDLMonitor
{
    internal enum MarketFailure
    {
        Authorization,
        RateLimit,
        Network,
        Response
    }

    internal sealed class MarketException : Exception
    {
        public MarketFailure Failure { get; private set; }
        public int RetrySeconds { get; private set; }

        public MarketException(MarketFailure failure, string message, int retrySeconds = 0)
            : base(message)
        {
            Failure = failure;
            RetrySeconds = retrySeconds;
        }
    }

    internal sealed class MarketRegion
    {
        public readonly string Id;
        public readonly string Name;
        public readonly List<string> Signs = new List<string>();

        public MarketRegion(string id, string name)
        {
            Id = id;
            Name = name;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    internal sealed class MarketCatalog
    {
        public readonly List<MarketRegion> Regions;
        public readonly Dictionary<string, long> MemoryByModel;

        public MarketCatalog(List<MarketRegion> regions, Dictionary<string, long> memoryByModel)
        {
            Regions = regions;
            MemoryByModel = memoryByModel;
        }
    }

    internal sealed class ResourceStock
    {
        public readonly string Model;
        public readonly int Idle;
        public readonly int Total;

        public ResourceStock(string model, int idle, int total)
        {
            Model = model;
            Idle = idle;
            Total = total;
        }

        public bool IsCpu { get { return IsCpuModel(Model); } }

        public static bool IsCpuModel(string model)
        {
            return model != null && (model.Equals("CPU", StringComparison.OrdinalIgnoreCase) ||
                model.StartsWith("CPU-", StringComparison.OrdinalIgnoreCase) ||
                model.StartsWith("CPU ", StringComparison.OrdinalIgnoreCase));
        }
    }

    internal sealed class MachineOffer
    {
        public readonly string MachineId;
        public readonly string Alias;
        public readonly string Model;
        public readonly string RegionSign;
        public readonly int Idle;
        public readonly int Total;
        public readonly decimal? PricePerHour;
        public readonly long? MaxExpansionGb;

        public MachineOffer(string machineId, string alias, string model, string regionSign,
            int idle, int total, decimal? pricePerHour, long? maxExpansionGb = null)
        {
            MachineId = machineId;
            Alias = alias;
            Model = model;
            RegionSign = regionSign;
            Idle = idle;
            Total = total;
            PricePerHour = pricePerHour;
            MaxExpansionGb = maxExpansionGb;
        }

        public string DisplayName { get { return String.IsNullOrWhiteSpace(Alias) ? MachineId : Alias; } }

        public static string FormatPrice(decimal? price)
        {
            return price.HasValue
                ? price.Value.ToString("0.00#", CultureInfo.InvariantCulture)
                : "—";
        }

        public string RentalUrl
        {
            get
            {
                return "https://www.autodl.com/create/" + Uri.EscapeDataString(RegionSign) + "/" +
                    Uri.EscapeDataString(MachineId) + "/1/payg";
            }
        }
    }

    internal sealed class RegionPoll
    {
        public readonly MarketRegion Region;
        public readonly List<ResourceStock> Stocks;
        public readonly DateTime CheckedAt;
        public readonly string Error;
        public readonly string QuoteError;
        public readonly bool AccountLevelKnown;
        private readonly Dictionary<string, List<MachineOffer>> _offers;

        public bool Succeeded { get { return Error == null; } }
        public bool QuotesComplete { get { return _offers != null; } }

        public RegionPoll(MarketRegion region, List<ResourceStock> stocks, DateTime checkedAt,
            List<MachineOffer> offers = null, string quoteError = null, bool accountLevelKnown = true)
        {
            Region = region;
            Stocks = stocks;
            CheckedAt = checkedAt;
            QuoteError = quoteError;
            AccountLevelKnown = accountLevelKnown;
            if (offers != null)
                _offers = offers.GroupBy(offer => offer.Model, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        }

        public RegionPoll(MarketRegion region, string error)
        {
            Region = region;
            Error = error;
            CheckedAt = DateTime.Now;
        }

        public IEnumerable<MachineOffer> OffersFor(string model)
        {
            List<MachineOffer> offers;
            if (_offers != null && _offers.TryGetValue(model, out offers))
                return offers;
            return Enumerable.Empty<MachineOffer>();
        }
    }

    internal sealed class MarketClient : IDisposable
    {
        public const string MarketUrl = "https://www.autodl.com/market/list";
        private const string ApiRoot = "https://www.autodl.com/api/v1";
        private const int MachinePageSize = 90;
        private readonly HttpClient _http;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        public MarketClient()
            : this(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            })
        {
        }

        // A handler can be supplied for local verification without using an account.
        internal MarketClient(HttpMessageHandler handler)
        {
            _http = new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(12);
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("AutoDLMarketMonitor/1.0");
            _http.DefaultRequestHeaders.Referrer = new Uri(MarketUrl);
        }

        public static string NormalizeAuthorization(string input)
        {
            string value = (input ?? "").Trim();
            if (value.StartsWith("authorization:", StringComparison.OrdinalIgnoreCase))
                value = value.Substring("authorization:".Length).Trim();

            if (value.Length == 0 || value.Equals("undefined", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("null", StringComparison.OrdinalIgnoreCase) || value.Any(c => c < ' ' || c > '~'))
                return null;

            return value;
        }

        public async Task<MarketCatalog> GetCatalogAsync(CancellationToken cancellation)
        {
            object regionData = await SendAsync(HttpMethod.Get, "/region/list", null, null, cancellation)
                .ConfigureAwait(false);
            List<MarketRegion> regions = ParseRegions(regionData);
            object gpuData = await SendAsync(HttpMethod.Get, "/machine/gpu_type", null, null, cancellation)
                .ConfigureAwait(false);
            return new MarketCatalog(regions, ParseModels(gpuData));
        }

        public Task<object> GetRentalImagesAsync(string authorization, CancellationToken cancellation)
        {
            // Empty hardware filters request the base images before a machine has been chosen.
            return SendAsync(HttpMethod.Post, "/image/all", authorization,
                new { cpu_arch = new string[0], chip_corp = new string[0] }, cancellation);
        }

        public async Task<List<RegionPoll>> PollAsync(
            IEnumerable<MarketRegion> regions, string authorization, CancellationToken cancellation)
        {
            var results = new List<RegionPoll>();
            int consecutiveNetworkErrors = 0;
            int consecutiveQuoteErrors = 0;
            string memberLevel = await GetMemberLevelAsync(authorization, cancellation).ConfigureAwait(false);
            foreach (MarketRegion region in regions)
            {
                cancellation.ThrowIfCancellationRequested();
                if (consecutiveNetworkErrors >= 2)
                {
                    results.Add(new RegionPoll(region, "网络暂不可用，等待下轮查询"));
                    continue;
                }

                try
                {
                    List<ResourceStock> stocks = await GetRegionStockAsync(region, authorization, cancellation)
                        .ConfigureAwait(false);
                    consecutiveNetworkErrors = 0;
                    List<MachineOffer> offers = null;
                    string quoteError = null;
                    string[] models = stocks.Where(stock => stock.Idle > 0).Select(stock => stock.Model).ToArray();
                    if (models.Length == 0)
                    {
                        offers = new List<MachineOffer>();
                    }
                    else if (consecutiveQuoteErrors >= 2)
                    {
                        quoteError = "报价暂不可用，等待下轮查询";
                    }
                    else
                    {
                        try
                        {
                            offers = await GetMachineOffersAsync(region, models, authorization, memberLevel, cancellation)
                                .ConfigureAwait(false);
                            consecutiveQuoteErrors = 0;
                        }
                        catch (MarketException ex)
                        {
                            if (ex.Failure == MarketFailure.Authorization || ex.Failure == MarketFailure.RateLimit)
                                throw;

                            quoteError = ex.Message;
                            consecutiveQuoteErrors++;
                        }
                    }
                    results.Add(new RegionPoll(region, stocks, DateTime.Now, offers, quoteError, memberLevel != null));
                }
                catch (MarketException ex)
                {
                    if (ex.Failure == MarketFailure.Authorization || ex.Failure == MarketFailure.RateLimit)
                        throw;

                    if (ex.Failure == MarketFailure.Network)
                        consecutiveNetworkErrors++;
                    else
                        consecutiveNetworkErrors = 0;

                    results.Add(new RegionPoll(region, ex.Message));
                }

                await Task.Delay(120, cancellation).ConfigureAwait(false);
            }

            return results;
        }

        private async Task<string> GetMemberLevelAsync(string authorization, CancellationToken cancellation)
        {
            try
            {
                object data = await SendAsync(HttpMethod.Get, "/user/member/detail", authorization, null, cancellation)
                    .ConfigureAwait(false);
                string level = TextField(RequireObject(data, "会员等级"), "member_level");
                if (!String.IsNullOrWhiteSpace(level))
                    return level;
            }
            catch (MarketException ex)
            {
                if (ex.Failure == MarketFailure.Authorization || ex.Failure == MarketFailure.RateLimit)
                    throw;
            }
            return null;
        }

        internal async Task<List<MachineOffer>> GetMachineOffersAsync(MarketRegion region, string[] models,
            string authorization, string memberLevel, CancellationToken cancellation)
        {
            var offers = new List<MachineOffer>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var requested = new HashSet<string>(models, StringComparer.Ordinal);
            for (int page = 1; ; page++)
            {
                cancellation.ThrowIfCancellationRequested();
                var payload = new Dictionary<string, object>
                {
                    { "charge_type", "payg" },
                    { "region_sign", "" },
                    { "region_sign_list", region.Signs },
                    { "gpu_type_name", models },
                    { "machine_tag_name", new string[0] },
                    { "gpu_idle_num", 1 },
                    { "mount_net_disk", false },
                    { "page_index", page },
                    { "page_size", MachinePageSize },
                    { "pay_price_order", "asc" },
                    { "gpu_idle_type", "" },
                    { "default_order", false }
                };
                object data = await SendAsync(HttpMethod.Post, "/user/machine/list", authorization,
                    payload, cancellation).ConfigureAwait(false);
                var response = RequireObject(data, "主机报价");
                object list;
                response.TryGetValue("list", out list);
                int? resultTotal = OptionalCount(response, "result_total");
                object[] machines = list == null && resultTotal == 0
                    ? new object[0]
                    : RequireArray(list, "主机报价");
                int previousCount = seen.Count;
                foreach (object machine in machines)
                {
                    var record = RequireObject(machine, "主机报价");
                    string id = TextField(record, "machine_id");
                    if (String.IsNullOrWhiteSpace(id))
                        throw InvalidResponse("主机报价");
                    if (!seen.Add(id))
                        continue;

                    MachineOffer offer = ParseMachineOffer(record, memberLevel);
                    if (offer != null && requested.Contains(offer.Model) && region.Signs.Contains(offer.RegionSign))
                        offers.Add(offer);
                }

                int pageSize = OptionalCount(response, "page_size") ?? MachinePageSize;
                int? maxPage = OptionalCount(response, "max_page");
                bool hasPageCount = maxPage.HasValue && maxPage.Value > 0;
                if (machines.Length == 0 || (hasPageCount && page >= maxPage.Value) ||
                    (resultTotal.HasValue && pageSize > 0 && (long)page * pageSize >= resultTotal.Value) ||
                    (!resultTotal.HasValue && !hasPageCount && machines.Length < Math.Max(1, pageSize)))
                    break;
                if (seen.Count == previousCount)
                    throw InvalidResponse("主机报价分页");

                await Task.Delay(120, cancellation).ConfigureAwait(false);
            }
            return offers;
        }

        internal async Task<List<ResourceStock>> GetRegionStockAsync(
            MarketRegion region, string authorization, CancellationToken cancellation)
        {
            object data = await FetchRegionStockAsync(region, authorization, cancellation).ConfigureAwait(false);
            return ParseStocks(data);
        }

        public async Task ValidateAuthorizationAsync(string authorization, CancellationToken cancellation)
        {
            if (NormalizeAuthorization(authorization) == null)
                throw AuthorizationError();

            object data = await SendAsync(HttpMethod.Get, "/region/list", null, null, cancellation)
                .ConfigureAwait(false);
            List<MarketRegion> regions = ParseRegions(data);
            // The inventory endpoint validates authorization for the same market the monitor will use.
            await FetchRegionStockAsync(regions[0], authorization, cancellation).ConfigureAwait(false);
        }

        private Task<object> FetchRegionStockAsync(
            MarketRegion region, string authorization, CancellationToken cancellation)
        {
            var payload = new Dictionary<string, object>();
            payload["region_sign_list"] = region.Signs;
            return SendAsync(HttpMethod.Post, "/machine/region/gpu_type", authorization, payload, cancellation);
        }

        private async Task<object> SendAsync(HttpMethod method, string path, string authorization,
            object payload, CancellationToken cancellation)
        {
            try
            {
                using (var request = new HttpRequestMessage(method, ApiRoot + path))
                {
                    if (!String.IsNullOrEmpty(authorization))
                        request.Headers.TryAddWithoutValidation("Authorization", authorization);
                    if (payload != null)
                        request.Content = new StringContent(_json.Serialize(payload), Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await _http.SendAsync(request, cancellation).ConfigureAwait(false))
                    {
                        if (response.StatusCode == HttpStatusCode.Unauthorized ||
                            response.StatusCode == HttpStatusCode.Forbidden)
                            throw AuthorizationError();

                        if ((int)response.StatusCode == 429)
                        {
                            int retry = 60;
                            if (response.Headers.RetryAfter != null)
                            {
                                TimeSpan? wait = response.Headers.RetryAfter.Delta;
                                if (!wait.HasValue && response.Headers.RetryAfter.Date.HasValue)
                                    wait = response.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
                                if (wait.HasValue)
                                    retry = (int)Math.Max(60, Math.Min(3600, wait.Value.TotalSeconds));
                            }
                            throw RateLimitError(retry);
                        }

                        if (!response.IsSuccessStatusCode)
                            throw new MarketException(MarketFailure.Network,
                                "AutoDL 请求失败（HTTP " + (int)response.StatusCode + "）");

                        byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        string body = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                        return ReadEnvelope(body);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellation.IsCancellationRequested)
                    throw;
                throw new MarketException(MarketFailure.Network, "连接 AutoDL 超时");
            }
            catch (HttpRequestException)
            {
                throw new MarketException(MarketFailure.Network, "连接 AutoDL 失败，请检查网络或系统代理");
            }
        }

        private object ReadEnvelope(string body)
        {
            Dictionary<string, object> envelope;
            try
            {
                envelope = _json.DeserializeObject(body) as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
                throw InvalidResponse("服务响应");
            }
            catch (InvalidOperationException)
            {
                throw InvalidResponse("服务响应");
            }

            if (envelope == null)
                throw InvalidResponse("服务响应");

            string code = TextField(envelope, "code");
            string message = TextField(envelope, "msg") ?? "";
            if (String.Equals(code, "AuthorizeFailed", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(code, "Unauthorized", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("重新登录") || message.Contains("登录超时"))
                throw AuthorizationError();

            if (String.Equals(code, "TooManyRequests", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(code, "RateLimit", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("请求频繁") || message.Contains("请求过于频繁"))
                throw RateLimitError(60);

            if (!String.Equals(code, "Success", StringComparison.OrdinalIgnoreCase))
                throw new MarketException(MarketFailure.Response, "AutoDL 未返回成功结果，请稍后再试");

            object data;
            if (!envelope.TryGetValue("data", out data) || data == null)
                throw InvalidResponse("服务响应");
            return data;
        }

        internal static List<MarketRegion> ParseRegions(object data)
        {
            var groups = new Dictionary<string, MarketRegion>(StringComparer.Ordinal);
            var regions = new List<MarketRegion>();
            foreach (object entry in RequireArray(data, "地区目录"))
            {
                var record = RequireObject(entry, "地区目录");
                if (TextField(record, "visible") != "all" || TextField(record, "used_for") != "all")
                    continue;

                string sign = TextField(record, "region_sign");
                string id = TextField(record, "data_center");
                string name = TextField(record, "region_name");
                if (String.IsNullOrEmpty(sign) || String.IsNullOrEmpty(id))
                    throw InvalidResponse("地区目录");

                MarketRegion region;
                if (!groups.TryGetValue(id, out region))
                {
                    region = new MarketRegion(id, String.IsNullOrEmpty(name) ? id : name);
                    groups.Add(id, region);
                    regions.Add(region);
                }
                if (!region.Signs.Contains(sign))
                    region.Signs.Add(sign);
            }

            if (regions.Count == 0)
                throw InvalidResponse("公开地区目录");
            return regions;
        }

        internal static Dictionary<string, long> ParseModels(object data)
        {
            var models = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (object entry in RequireArray(data, "型号目录"))
            {
                var record = RequireObject(entry, "型号目录");
                string model = TextField(record, "gpu_name");
                if (String.IsNullOrWhiteSpace(model))
                    continue;

                long memory;
                if (!Int64.TryParse(TextField(record, "gpu_memory"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out memory) || memory < 0)
                    memory = 0;
                models[model] = memory;
            }

            if (models.Count == 0)
                throw InvalidResponse("型号目录");
            return models;
        }

        internal static List<ResourceStock> ParseStocks(object data)
        {
            var stocks = new List<ResourceStock>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object entry in RequireArray(data, "算力库存"))
            {
                var group = RequireObject(entry, "算力库存");
                foreach (KeyValuePair<string, object> pair in group)
                {
                    string model = pair.Key;
                    var record = RequireObject(pair.Value, "算力库存");
                    int idle = CountField(record, "idle_gpu_num");
                    int total = CountField(record, "total_gpu_num");
                    if (String.IsNullOrWhiteSpace(model) || idle > total || !seen.Add(model))
                        throw InvalidResponse("算力库存");
                    stocks.Add(new ResourceStock(model, idle, total));
                }
            }
            return stocks;
        }

        internal static MachineOffer ParseMachineOffer(Dictionary<string, object> record, string memberLevel)
        {
            string machineId = TextField(record, "machine_id");
            string model = TextField(record, "gpu_name") ?? TextField(record, "gpu_type_name");
            string sign = TextField(record, "region_sign");
            if (String.IsNullOrWhiteSpace(machineId) || String.IsNullOrWhiteSpace(model) ||
                String.IsNullOrWhiteSpace(sign))
                throw InvalidResponse("主机报价");

            int? idle = OptionalCount(record, "gpu_idle_num");
            int? total = OptionalCount(record, "gpu_number");
            if (!idle.HasValue || !total.HasValue || idle > total)
                throw InvalidResponse("主机库存数量");
            if (idle == 0)
                return null;

            int? online = OptionalCount(record, "on_line");
            int? maxInstances = OptionalCount(record, "max_instance_num");
            int? boundInstances = OptionalCount(record, "binding_instance_num");
            if ((online.HasValue && online >= 3 && online <= 6) ||
                (maxInstances.HasValue && boundInstances.HasValue && boundInstances >= maxInstances))
                return null;

            long bytes;
            long? maxExpansionGb = Int64.TryParse(TextField(record, "max_data_disk_expand_size"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out bytes) && bytes >= 0 ? bytes / (1L << 30) : (long?)null;
            return new MachineOffer(machineId, TextField(record, "machine_alias"), model, sign,
                idle.Value, total.Value, ReadHourlyPrice(record, memberLevel), maxExpansionGb);
        }

        internal static decimal? ReadHourlyPrice(Dictionary<string, object> record, string memberLevel)
        {
            object skuData;
            var skus = record.TryGetValue("machine_sku_info", out skuData)
                ? skuData as object[]
                : null;
            if (skus != null && skus.Length > 0)
            {
                // The market lists pay-as-you-go as its first SKU.
                var sku = skus.OfType<Dictionary<string, object>>()
                    .FirstOrDefault(item => TextField(item, "charge_type") == "payg") ??
                    skus[0] as Dictionary<string, object>;
                if (sku != null)
                {
                    string level = memberLevel ?? "normal_user";
                    if (level == "member_level_1" || level == "member_level_2" || level == "member_level_3")
                        level = "member_user";

                    object configData;
                    var configs = sku.TryGetValue("level_config", out configData)
                        ? configData as object[]
                        : null;
                    if (configs != null)
                    {
                        foreach (var config in configs.OfType<Dictionary<string, object>>())
                        {
                            if (TextField(config, "level_name") != level)
                                continue;

                            decimal? discounted = PriceField(config, "discounted_price");
                            if (discounted.HasValue)
                                return discounted;
                            break;
                        }
                    }

                    decimal? currentPrice = PriceField(sku, "current_price");
                    if (currentPrice.HasValue)
                        return currentPrice;
                }
            }

            // Older market records also expose the hourly price directly.
            return PriceField(record, "payg_price");
        }

        private static decimal? PriceField(Dictionary<string, object> record, string key)
        {
            decimal value;
            if (!Decimal.TryParse(TextField(record, key), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out value) || value <= 0)
                return null;

            return value / 1000m;
        }

        private static int? OptionalCount(Dictionary<string, object> record, string key)
        {
            int value;
            if (!Int32.TryParse(TextField(record, key), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value) || value < 0)
                return null;
            return value;
        }

        private static object[] RequireArray(object data, string section)
        {
            var array = data as object[];
            if (array == null)
                throw InvalidResponse(section);
            return array;
        }

        private static Dictionary<string, object> RequireObject(object data, string section)
        {
            var obj = data as Dictionary<string, object>;
            if (obj == null)
                throw InvalidResponse(section);
            return obj;
        }

        private static string TextField(Dictionary<string, object> record, string key)
        {
            object value;
            if (!record.TryGetValue(key, out value) || value == null)
                return null;
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static int CountField(Dictionary<string, object> record, string key)
        {
            int value;
            if (!Int32.TryParse(TextField(record, key), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value) || value < 0)
                throw InvalidResponse("算力库存数量");
            return value;
        }

        private static MarketException InvalidResponse(string section)
        {
            return new MarketException(MarketFailure.Response, section + "格式异常，等待重新查询");
        }

        private static MarketException AuthorizationError()
        {
            return new MarketException(MarketFailure.Authorization, "AutoDL 登录状态无效或已过期，请重新登录");
        }

        private static MarketException RateLimitError(int retry)
        {
            return new MarketException(MarketFailure.RateLimit, "AutoDL 请求受限，稍后自动重试", retry);
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}
