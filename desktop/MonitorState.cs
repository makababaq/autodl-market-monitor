using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AutoDLMonitor
{
    internal sealed class StockRow
    {
        private readonly RegionPoll _poll;
        public readonly MarketRegion Region;
        public readonly ResourceStock Stock;
        public readonly DateTime CheckedAt;
        public readonly bool Current;

        public StockRow(RegionPoll poll, ResourceStock stock, bool current)
        {
            _poll = poll;
            Region = poll.Region;
            Stock = stock;
            CheckedAt = poll.CheckedAt;
            Current = current;
        }

        public string Key { get { return Region.Id + "|" + Stock.Model; } }
        public bool QuotesComplete { get { return _poll.QuotesComplete; } }
        public bool AccountLevelKnown { get { return _poll.AccountLevelKnown; } }
        public string QuoteError { get { return _poll.QuoteError; } }
        public IEnumerable<MachineOffer> Offers { get { return _poll.OffersFor(Stock.Model); } }
        public decimal? LowestPrice { get { return Offers.Select(offer => offer.PricePerHour).Min(); } }
        public bool PriceUncertain
        {
            get { return Current && Stock.Idle > 0 && (!QuotesComplete || Offers.Any(offer => !offer.PricePerHour.HasValue)); }
        }

        private IEnumerable<MachineOffer> OffersWithin(decimal maximumPrice)
        {
            return Offers.Where(offer => maximumPrice <= 0 ||
                (offer.PricePerHour.HasValue && offer.PricePerHour.Value <= maximumPrice));
        }

        public long IdleAtSnapshot(decimal maximumPrice)
        {
            if (!QuotesComplete)
                return maximumPrice > 0 ? 0 : Stock.Idle;

            return OffersWithin(maximumPrice).Sum(offer => (long)offer.Idle);
        }

        public long CurrentIdle(decimal maximumPrice)
        {
            return Current ? IdleAtSnapshot(maximumPrice) : 0;
        }

        public IEnumerable<MachineOffer> RentableOffers(decimal maximumPrice)
        {
            if (!Current || !QuotesComplete)
                return Enumerable.Empty<MachineOffer>();
            return OffersWithin(maximumPrice)
                .OrderBy(offer => offer.PricePerHour ?? Decimal.MaxValue)
                .ThenByDescending(offer => offer.Idle)
                .ThenBy(offer => offer.MachineId);
        }
    }

    internal sealed class StockEvent
    {
        public readonly MarketRegion Region;
        public readonly string Model;
        public readonly long Idle;
        public readonly decimal? PricePerHour;
        public readonly DateTime Time;

        public bool IsCpu { get { return ResourceStock.IsCpuModel(Model); } }

        public StockEvent(MarketRegion region, ResourceStock stock, long idle, decimal? pricePerHour, DateTime time)
        {
            Region = region;
            Model = stock.Model;
            Idle = idle;
            PricePerHour = pricePerHour;
            Time = time;
        }
    }

    internal sealed class MonitorState
    {
        private readonly Dictionary<string, RegionPoll> _lastGood = new Dictionary<string, RegionPoll>();
        private readonly HashSet<string> _current = new HashSet<string>();
        private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();
        private readonly List<StockEvent> _events = new List<StockEvent>();

        public DateTime? LastSuccess { get; private set; }
        public DateTime? LastComplete { get; private set; }

        public void ApplyCycle(IList<RegionPoll> results)
        {
            _current.Clear();
            _errors.Clear();

            foreach (RegionPoll result in results)
            {
                string id = result.Region.Id;
                if (!result.Succeeded)
                {
                    _errors[id] = result.Error;
                    continue;
                }

                RegionPoll previous;
                _lastGood.TryGetValue(id, out previous);
                var oldStock = previous == null
                    ? new Dictionary<string, ResourceStock>()
                    : previous.Stocks.ToDictionary(stock => stock.Model);

                foreach (ResourceStock stock in result.Stocks)
                {
                    var row = new StockRow(result, stock, true);
                    long idle = row.IdleAtSnapshot(0);
                    if (idle <= 0)
                        continue;

                    long oldIdle = 0;
                    decimal? oldPrice = null;
                    ResourceStock old;
                    if (oldStock.TryGetValue(stock.Model, out old))
                    {
                        var previousRow = new StockRow(previous, old, true);
                        oldIdle = previousRow.IdleAtSnapshot(0);
                        oldPrice = previousRow.LowestPrice;
                    }

                    decimal? price = row.LowestPrice;
                    bool cheaper = price.HasValue && (!oldPrice.HasValue || price.Value < oldPrice.Value);
                    if (oldIdle == 0 || cheaper)
                    {
                        long eventIdle = price.HasValue
                            ? row.Offers.Where(offer => offer.PricePerHour == price).Sum(offer => (long)offer.Idle)
                            : idle;
                        _events.Insert(0, new StockEvent(result.Region, stock, eventIdle, price, result.CheckedAt));
                    }
                }

                _lastGood[id] = result;
                _current.Add(id);
                LastSuccess = result.CheckedAt;
            }

            if (_events.Count > 300)
                _events.RemoveRange(300, _events.Count - 300);

            if (results.Count > 0 && _current.Count == results.Count)
                LastComplete = LastSuccess;
        }

        public void Invalidate()
        {
            _current.Clear();
            _errors.Clear();
        }

        public int CountCurrent(IEnumerable<MarketRegion> regions)
        {
            return regions.Count(region => _current.Contains(region.Id));
        }

        public string FirstError(IEnumerable<MarketRegion> regions)
        {
            foreach (MarketRegion region in regions)
            {
                string error;
                if (_errors.TryGetValue(region.Id, out error))
                    return region.Name + " · " + error;
            }
            return null;
        }

        public IEnumerable<StockRow> Rows(IEnumerable<MarketRegion> regions, string modelQuery, bool exact = false)
        {
            var filter = new ModelFilter(modelQuery, exact);
            foreach (MarketRegion region in regions)
            {
                RegionPoll poll;
                if (!_lastGood.TryGetValue(region.Id, out poll))
                    continue;

                foreach (ResourceStock stock in poll.Stocks)
                {
                    if (filter.Matches(stock.Model))
                        yield return new StockRow(poll, stock, _current.Contains(region.Id));
                }
            }
        }

        public IEnumerable<StockEvent> Events(IEnumerable<MarketRegion> regions, string modelQuery, int limit,
            bool exact = false, decimal maximumPrice = 0)
        {
            var regionIds = new HashSet<string>(regions.Select(region => region.Id));
            var filter = new ModelFilter(modelQuery, exact);
            return _events.Where(item => regionIds.Contains(item.Region.Id) &&
                filter.Matches(item.Model) && (maximumPrice <= 0 ||
                    (item.PricePerHour.HasValue && item.PricePerHour.Value <= maximumPrice))).Take(limit);
        }
    }

    internal sealed class ModelFilter
    {
        public const string AllModels = "全部型号";
        public const string AllGpuModels = "全部 GPU";
        public const string AllCpuModels = "全部 CPU";

        private readonly bool? _cpuOnly;
        private readonly bool _exact;
        private readonly string[] _terms;

        public ModelFilter(string query, bool exact)
        {
            string text = (query ?? "").Trim();
            _exact = exact;
            if (text == AllCpuModels)
                _cpuOnly = true;
            else if (text == AllGpuModels)
                _cpuOnly = false;

            if (_cpuOnly.HasValue || text.Length == 0 || text == AllModels)
                _terms = new string[0];
            else
                _terms = text.Split(new[] { ',', '，', '、', ';', '；', '|' },
                    StringSplitOptions.RemoveEmptyEntries)
                    .Select(Normalize)
                    .Where(term => term.Length > 0)
                    .ToArray();
        }

        public bool Matches(string model)
        {
            if (_cpuOnly.HasValue)
                return ResourceStock.IsCpuModel(model) == _cpuOnly.Value;

            string normalized = Normalize(model);
            return _terms.Length == 0 ||
                _terms.Any(term => _exact ? normalized == term : normalized.Contains(term));
        }

        private static string Normalize(string input)
        {
            var text = new StringBuilder(input.Length);
            foreach (char ch in input)
            {
                if (Char.IsLetterOrDigit(ch))
                    text.Append(Char.ToUpperInvariant(ch));
            }
            return text.ToString();
        }
    }
}
