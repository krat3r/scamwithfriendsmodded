using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Hotline.Economy;

namespace Hotline
{
    internal static class CryptoPayouts
    {
        private sealed class FinalState
        {
            public string Id;
            public string Objective;
            public ICollection<string> Completed;
        }
        private sealed class Tracked
        {
            public WeakReference Session;
            public TargetTier Tier;
            public HashSet<string> Accounts;
            public readonly Dictionary<string, double> CryptoValues = new Dictionary<string, double>();
            public string Ticker;
            public double Amount;
            public bool Recovered;
            public readonly Dictionary<string,double> Holdings = new Dictionary<string,double>();
            public readonly HashSet<string> Sent = new HashSet<string>();
            public bool PayoutCounted;
            public string PendingTransfer;
            public readonly List<FinalState> Finals = new List<FinalState>();
            public readonly Dictionary<string, int> CompletedAt = new Dictionary<string, int>();
            public readonly HashSet<string> Settled = new HashSet<string>();
            public int Sequence;
            public bool Dirty = true;
            public bool HasEvent;
        }
        private static ConditionalWeakTable<object, Tracked> bySession = new ConditionalWeakTable<object, Tracked>();
        private static readonly List<Tracked> tracked = new List<Tracked>();
        public static readonly List<string> RecentEvents = new List<string>();
        public static int PayoutsMade;

        public static void Track(object session, TargetTier tier)
        {
            if (session == null || bySession.TryGetValue(session, out _)) return;
            var entry = new Tracked
            {
                Session = new WeakReference(session), Tier = tier ?? TargetTier.Regular,
                Accounts = new HashSet<string>(CallContext.Accounts)
            };
            foreach (var pack in ScamRegistry.Active())
                if (!string.IsNullOrEmpty(pack.payoutCoin)) entry.CryptoValues[pack.id] = CallContext.CryptoValue(pack);
            entry.Ticker = CallContext.CryptoTicker;
            if (entry.CryptoValues.TryGetValue("zoinbase-vault", out double portfolio))
            {
                foreach(var share in CallContext.CryptoShares)
                {
                    double price=CryptoBank.Instance?.Market.PriceOf(share.Key)??Coin.ByTicker(share.Key).BasePrice;
                    entry.Holdings[share.Key]=Math.Round(portfolio*share.Value/price,8);
                }
                entry.Amount=entry.Holdings.TryGetValue(entry.Ticker,out double amount)?amount:0;
            }
            if (Native.Get(session, "progress") is IDictionary progress && Native.Get(session, "catalog") is IEnumerable catalog)
                foreach (var definition in catalog)
                {
                    string id = Native.GetString(definition, "id");
                    if (id == null || !progress.Contains(id) || !(Native.Get(progress[id], "Completed") is ICollection<string> completed)) continue;
                    if (!(Native.Get(definition, "objectives") is IEnumerable objectives)) continue;
                    foreach (var objective in objectives)
                        if (Native.Get(objective, "final") is bool final && final)
                        {
                            entry.Finals.Add(new FinalState { Id = id, Objective = Native.GetString(objective, "id"), Completed = completed });
                            break;
                        }
                }
            bySession.Add(session, entry);
            tracked.Add(entry);
            if (tracked.Count > 16) tracked.RemoveAt(0);
            var changed = session.GetType().GetEvent("Changed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (changed?.EventHandlerType == typeof(Action))
            {
                try { changed.AddEventHandler(session, (Action)(() => Observe(entry))); entry.HasEvent = true; }
                catch (Exception e) { Mod.Log?.LogWarning("Could not subscribe to session changes: " + e.Message); }
            }
        }

        // Change callbacks only examine cached sets. They never rebuild catalogs or write to disk.
        private static void Observe(Tracked entry)
        {
            bool changed = false;
            foreach (var final in entry.Finals)
                if (!entry.CompletedAt.ContainsKey(final.Id) && final.Completed.Contains(final.Objective))
                {
                    if (!changed) { entry.Sequence++; changed = true; }
                    entry.CompletedAt[final.Id] = entry.Sequence;
                }
            if (changed) entry.Dirty = true;
        }

        public static bool IsAvailable(object session, ScamPack pack)
        {
            if (string.IsNullOrEmpty(pack.payoutCoin)) return true;
            if (!bySession.TryGetValue(session, out var entry)) return false;
            Observe(entry);
            if (!entry.Accounts.Contains(pack.id)) return false;
            if (pack.requiresAnyOf == null || pack.requiresAnyOf.Length == 0) return true;
            foreach (string required in pack.requiresAnyOf)
                if (entry.CompletedAt.ContainsKey(required)) return true;
            return false;
        }

        public static bool HasAccount(object session, string id) => session != null
            && bySession.TryGetValue(session, out var entry) && entry.Accounts.Contains(id);

        public static double ValueFor(object session, string id) => session != null
            && bySession.TryGetValue(session, out var entry) && entry.Accounts.Contains(id)
            && entry.CryptoValues.TryGetValue(id, out double value) ? value : 0;

        public static string TickerFor(object session) => session != null && bySession.TryGetValue(session, out var entry) ? entry.Ticker : null;
        public static double AmountFor(object session) => session != null && bySession.TryGetValue(session, out var entry) ? entry.Amount : 0;
        public static bool Recovered(object session) => session != null && bySession.TryGetValue(session, out var entry) && entry.Recovered;
        public static void MarkRecovered(object session) { if (bySession.TryGetValue(session, out var entry)) entry.Recovered = true; }

        public static bool HasCompleted(object session, string id)
        {
            if (session == null || !bySession.TryGetValue(session, out var entry)) return false;
            Observe(entry);
            return entry.CompletedAt.ContainsKey(id);
        }

        public static Dictionary<string,double> HoldingsFor(object session, bool remainingOnly=false)
        {
            var result=new Dictionary<string,double>();
            if(session!=null&&bySession.TryGetValue(session,out var entry)&&entry.Accounts.Contains("zoinbase-vault"))
                foreach(var holding in entry.Holdings)if(!remainingOnly||!entry.Sent.Contains(holding.Key))result[holding.Key]=holding.Value;
            return result;
        }
        public static void SetPendingTransfer(object session,string ticker){if(bySession.TryGetValue(session,out var entry))entry.PendingTransfer=ticker;}
        public static void FinishPendingTransfer(object session,bool success)
        {
            if(!bySession.TryGetValue(session,out var entry))return;
            string ticker=entry.PendingTransfer;entry.PendingTransfer=null;
            if(success&&ticker!=null&&CreditAsset(entry,ticker,CryptoBank.Instance))CryptoBank.Instance.Save();
        }
        public static bool CreditManualAsset(object session,string ticker)
        {
            if(!bySession.TryGetValue(session,out var entry)||!entry.Recovered)return false;
            bool credited=CreditAsset(entry,ticker,CryptoBank.Instance);
            if(credited)CryptoBank.Instance.Save();
            return credited;
        }
        private static bool CreditAsset(Tracked entry,string ticker,CryptoBank bank)
        {
            if(bank==null||!entry.Holdings.TryGetValue(ticker,out double amount)||entry.Sent.Contains(ticker))return false;
            entry.Sent.Add(ticker);
            bank.Wallet.Credit(ticker,amount);
            double totalHeat=entry.Tier==TargetTier.Whale?8:entry.Tier==TargetTier.WellOff?4:entry.Tier==TargetTier.Broke?1:2;
            bank.Heat.Add(totalHeat/entry.Holdings.Count,"Zoinbase transfer drew attention.");
            if(!entry.PayoutCounted){entry.PayoutCounted=true;PayoutsMade++;}
            AddEvent("Zoinbase: +"+amount.ToString("0.########")+" "+ticker+" sent to Genesis Wallet.");
            return true;
        }

        public static void Poll()
        {
            bool save = false;
            for (int i = tracked.Count - 1; i >= 0; i--)
            {
                var entry = tracked[i];
                var session = entry.Session.Target;
                if (session == null) { tracked.RemoveAt(i); continue; }
                if (!entry.HasEvent) Observe(entry);
                if (entry.Dirty && CryptoBank.Instance != null)
                {
                    entry.Dirty = false;
                    foreach (var completion in entry.CompletedAt)
                    {
                        if (!entry.Settled.Add(completion.Key)) continue;
                        var pack = ScamRegistry.FindById(completion.Key);
                        if (pack == null || string.IsNullOrEmpty(pack.payoutCoin)) continue;
                        bool access = entry.Accounts.Contains(pack.id);
                        if (pack.requiresAnyOf != null && pack.requiresAnyOf.Length > 0)
                        {
                            bool earlier = false;
                            foreach (string required in pack.requiresAnyOf)
                                if (entry.CompletedAt.TryGetValue(required, out int at) && at < completion.Value) earlier = true;
                            access &= earlier;
                        }
                        if (!access) { AddEvent(pack.title + ": no payout. This caller needs the account and earlier Glimmail access."); continue; }
                        if(pack.id=="zoinbase-vault")
                        {
                            foreach(string ticker in entry.Holdings.Keys)save|=CreditAsset(entry,ticker,CryptoBank.Instance);
                        }
                        else if (entry.CryptoValues.TryGetValue(pack.id, out double value))
                            save |= Settle(pack, entry.Tier, value, CryptoBank.Instance, pack.payoutCoin, 0);
                    }
                }
                if (Native.Get(session, "disposed") is bool disposed && disposed) tracked.RemoveAt(i);
            }
            if (save) CryptoBank.Instance.Save();
        }

        private static bool Settle(ScamPack pack, TargetTier tier, double value, CryptoBank bank, string ticker, double quantity)
        {
            double price = bank.Market.PriceOf(ticker);
            if (price <= 0) return false;
            double coins = quantity > 0 ? quantity : value / price;
            bank.Wallet.Credit(ticker, coins);
            double heat = tier == TargetTier.Whale ? 8 : tier == TargetTier.WellOff ? 4 : tier == TargetTier.Broke ? 1 : 2;
            bank.Heat.Add(heat, pack.title + " drew attention.");
            PayoutsMade++;
            AddEvent($"{pack.title} ({tier.Label}): +{Format.Coins(coins)} {ticker} (~{Format.Money(coins * price)}).");
            return true;
        }

        public static void AddEvent(string message)
        {
            RecentEvents.Insert(0, message);
            if (RecentEvents.Count > 20) RecentEvents.RemoveAt(RecentEvents.Count - 1);
            Mod.Log?.LogInfo("Crypto: " + message);
        }
        public static void ResetForTests()
        {
            tracked.Clear();
            bySession = new ConditionalWeakTable<object, Tracked>();
            RecentEvents.Clear();
            PayoutsMade = 0;
        }
    }
}
