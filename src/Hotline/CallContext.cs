using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace Hotline
{
    /// <summary>
    /// Per-call state shared by the caller-prompt hook and the session hook. The game may
    /// build the caller's prompt before or after the scam session, so whichever runs first
    /// rolls the caller and the other reuses it.
    /// </summary>
    internal static class CallContext
    {
        // Two hooks for the same call fire well within this window; a new call won't.
        private const int SameCallWindowMs = 45000;
        // Chance a caller uses any given modded service (Glimmail, Zoinbase, ...).
        private const double AccountChance = 0.5;

        public static ConfigEntry<string> ForcedTier;
        public static ConfigEntry<bool> ScaleStockRewards;
        public static ConfigEntry<bool> AlwaysCryptoCallers;
        public static bool CryptoCallerQueued { get; private set; }
        public static bool CanRigCrypto => ScamRegistry.Packs.Exists(p => p.id == "glimmail-login" && ScamRegistry.IsEnabled(p))
            && ScamRegistry.Packs.Exists(p => p.id == "zoinbase-vault" && ScamRegistry.IsEnabled(p));
        public static bool QueueCryptoCaller()
        {
            if (!Cheats.GameControls.CanManage || !CanRigCrypto) return false;
            CryptoCallerQueued = true;
            return true;
        }
        public static void CancelQueuedCryptoCaller() => CryptoCallerQueued = false;
        public static TargetTier Current { get; private set; }
        /// <summary>Ids of the scam packs whose service this caller uses; only those backstories reach the AI.</summary>
        public static readonly HashSet<string> Accounts = new HashSet<string>();
        /// <summary>Rough net worth shown in the caller dossier.</summary>
        public static double NetWorthEstimate { get; private set; }
        public static double CryptoMultiplier { get; private set; }
        public static string CryptoTicker { get; private set; } = "BTCO";
        public static readonly Dictionary<string,double> CryptoShares = new Dictionary<string,double>();
        public static double CryptoValue(ScamPack pack) => Math.Round(pack.reward * CryptoMultiplier);
        public static DateTime RolledAtUtc { get; private set; }
        private static int rolledAt;
        private static readonly Random rng = new Random();
        private static bool lifecycleTracked;

        public static void BeginCall()
        {
            lifecycleTracked = true;
            Roll();
        }

        public static void Bind(ConfigFile config)
        {
            ForcedTier = config.Bind("Targets", "ForcedTier", "random",
                new ConfigDescription("Target preference: force every caller to one wealth tier, or 'random'.",
                    new AcceptableValueList<string>("random", "broke", "regular", "welloff", "whale")));
            ScaleStockRewards = config.Bind("Targets", "ScaleStockRewards", true,
                "Also scale the game's own scams (credit card, gift card) by the caller's wealth tier.");
            AlwaysCryptoCallers = config.Bind("Targets", "AlwaysCryptoCallers", false,
                "Host: give future callers both Glimmail and Zoinbase accounts. Both scam packs must be enabled. Existing calls are unchanged.");
        }

        public static bool ShouldScaleStock => ScaleStockRewards == null || ScaleStockRewards.Value;

        public static TargetTier EnsureTier()
        {
            int now = Environment.TickCount;
            if (Current == null || (!lifecycleTracked && unchecked(now - rolledAt) > SameCallWindowMs)) Roll();
            rolledAt = now;
            return Current;
        }

        private static void Roll()
        {
            var forced = ForcedTier?.Value;
            Current = string.IsNullOrEmpty(forced) || forced == "random" ? TargetTier.Roll(rng) : TargetTier.ById(forced);
            CryptoMultiplier = Current.RollCryptoMultiplier(rng);
            CryptoShares.Clear();
            var choices = new List<Economy.Coin>(Economy.Coin.All);
            int count = Current == TargetTier.Whale || Current == TargetTier.WellOff ? rng.Next(2,5) : rng.Next(1,4);
            double sum = 0;
            for (int i=0;i<count;i++){int index=rng.Next(choices.Count);var coin=choices[index];choices.RemoveAt(index);double weight=0.2+rng.NextDouble();CryptoShares[coin.Ticker]=weight;sum+=weight;}
            foreach(string ticker in new List<string>(CryptoShares.Keys))CryptoShares[ticker]/=sum;
            foreach(string ticker in CryptoShares.Keys){CryptoTicker=ticker;break;}
            NetWorthEstimate = Current.NetWorthMin + rng.NextDouble() * (Current.NetWorthMax - Current.NetWorthMin);
            RolledAtUtc = DateTime.UtcNow;

            Accounts.Clear();
            var active = new List<ScamPack>(ScamRegistry.Active());
            var ordinary = active.FindAll(p => p.id != "zoinbase-vault");
            foreach (var pack in ordinary)
                if (rng.NextDouble() < (pack.id == "glimmail-login" ? 0.65 : AccountChance)) Accounts.Add(pack.id);
            // Everyone uses at least one service, so every caller can be pitched something.
            if (Accounts.Count == 0 && ordinary.Count > 0) Accounts.Add(ordinary[rng.Next(ordinary.Count)].id);
            // A crypto account belongs to a minority of Glimmail callers, never everyone.
            if (Accounts.Contains("glimmail-login") && active.Exists(p => p.id == "zoinbase-vault") && rng.NextDouble() < 0.25)
                Accounts.Add("zoinbase-vault");
            if (CanRigCrypto && (AlwaysCryptoCallers?.Value == true || CryptoCallerQueued))
            {
                Accounts.Add("glimmail-login");
                Accounts.Add("zoinbase-vault");
                CryptoCallerQueued = false;
            }

            if (Mod.LogGameEvents != null && Mod.LogGameEvents.Value)
                Mod.Log?.LogInfo($"New caller: {Current.Label} target, uses {string.Join(", ", Accounts)}.");
        }

        public static bool Uses(ScamPack pack) => Accounts.Contains(pack.id);

        /// <summary>Forgets the current caller so the next hook rolls a fresh one. For tests.</summary>
        public static void Reset() => Current = null;
    }
}
