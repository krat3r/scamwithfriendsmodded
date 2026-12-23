using Hotline.Economy;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;

namespace Hotline
{
    // Mail is carried by the game's existing server-owned call UI SyncVar. A client
    // never generates a recovery value or decides whether the inbox is unlocked.
    internal static class InboxAccess
    {
        internal sealed class Mail
        {
            public string Id, From, Subject, Body;
        }
        internal sealed class Snapshot
        {
            public string CallGuid, CallerName, CallState, LoginStatus, RecoveryStatus;
            public int LoginVersion, RecoveryVersion;
            public bool LoginReady, RecoveryReady, InboxUnlocked, HasCryptoAccount, TransferComplete;
            public double CryptoBalance;
            public bool AccountRecovered;
            public string CryptoTicker;
            public double CryptoAmount;
            public Dictionary<string,double> CryptoHoldings;
            public Dictionary<string,double> PortfolioHoldings;
            public Dictionary<string,double> Prices;
            public Mail[] Messages = Array.Empty<Mail>();
        }
        internal sealed class Envelope { public Snapshot hotlineInbox; }

        private static IList previousTypes;
        private static int typesRevision = -1;
        private static readonly HashSet<string> registered = new HashSet<string>();
        private static MethodInfo getInfo;

        public static void Install(Harmony harmony)
        {
            var load = AccessTools.Method(Native.Type("ScamTypeLibrary"), "LoadAll");
            if (load != null)
                harmony.Patch(load, postfix: new HarmonyMethod(typeof(InboxAccess)
                    .GetMethod(nameof(RegisterTypes), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(load.ReturnType)));
            var refresh = AccessTools.Method(Native.Type("VictimCall"), "RefreshPublicUiState");
            if (refresh != null) harmony.Patch(refresh, postfix: new HarmonyMethod(typeof(InboxAccess), nameof(Refresh)));
            var state = Native.Type("SentinelCallState");
            if (state != null)
            {
                getInfo = AccessTools.Method(state, "GetInfo");
            }
        }

        private static void RegisterTypes<T>(T __result)
        {
            if (!(__result is IList list) || (ReferenceEquals(list, previousTypes) && typesRevision == ScamRegistry.Revision)) return;
            for (int i = list.Count - 1; i >= 0; i--)
                if (registered.Contains(Native.GetString(list[i], "id") ?? "")) list.RemoveAt(i);
            registered.Clear();
            foreach (var pack in ScamRegistry.Active())
            {
                if (string.IsNullOrEmpty(pack.disclosureSentinel)) continue;
                var type = Native.New(Native.Type("ScamTypeDefinition"));
                if (type == null) continue;
                Native.Set(type, "id", pack.id);
                Native.Set(type, "displayName", pack.title);
                Native.Set(type, "appId", pack.AppId);
                Native.Set(type, "displayOrder", 1000 + list.Count);
                Native.Set(type, "relevantSentinels", new List<string> { pack.disclosureSentinel });
                Native.Set(type, "appCompletionSource", FictionalDisclosures.CompletionSource(pack.id));
                Native.Set(type, "HasValidCallerAiConfiguration", true);
                list.Add(type);
                registered.Add(pack.id);
            }
            previousTypes = list;
            typesRevision = ScamRegistry.Revision;
        }

        private static string SubmissionStatus(object session, string id)
        {
            if (!(Native.Get(session, "progress") is IDictionary progress) || !progress.Contains(id)) return null;
            return Native.GetString(progress[id], "SubmissionStatus");
        }

        private static int SubmissionVersion(object session, string id)
        {
            if (!(Native.Get(session, "progress") is IDictionary progress) || !progress.Contains(id)) return 0;
            return Native.Get(progress[id], "SubmissionVersion") is int version ? version : 0;
        }

        private static void Refresh(object __instance)
        {
            if (!(Native.Get(__instance, "isServer") is bool server) || !server) return;
            string raw = Native.GetString(__instance, "NetworkpublicUiStateJson");
            if (string.IsNullOrEmpty(raw) || !raw.EndsWith("}", StringComparison.Ordinal)) return;
            var session = Native.Get(__instance, "conversationScams");
            if (session == null) return;
            var state = Native.Get(__instance, "sentinelCallState");
            var login = state == null ? null : getInfo?.Invoke(state, new object[] { FictionalDisclosures.GlimmailCode });
            bool unlocked = CryptoPayouts.HasCompleted(session, "glimmail-login");
            bool crypto = CryptoPayouts.HasAccount(session, "zoinbase-vault");
            var recovery = state == null ? null : getInfo?.Invoke(state, new object[] { FictionalDisclosures.ZoinbaseCode });
            var snapshot = Build(unlocked, crypto, CryptoPayouts.ValueFor(session, "zoinbase-vault"), CryptoPayouts.TickerFor(session), CryptoPayouts.HoldingsFor(session));
            snapshot.AccountRecovered = CryptoPayouts.Recovered(session);
            if(snapshot.AccountRecovered){snapshot.PortfolioHoldings=CryptoPayouts.HoldingsFor(session);snapshot.Prices=Economy.CryptoBank.Instance==null?new Dictionary<string,double>():new Dictionary<string,double>(Economy.CryptoBank.Instance.Market.Prices);}
            if (snapshot.AccountRecovered) { snapshot.CryptoTicker = CryptoPayouts.TickerFor(session); snapshot.CryptoAmount = CryptoPayouts.AmountFor(session); snapshot.CryptoHoldings=CryptoPayouts.HoldingsFor(session,true); snapshot.CryptoBalance=0; foreach(var holding in snapshot.CryptoHoldings)snapshot.CryptoBalance+=holding.Value*(Economy.CryptoBank.Instance?.Market.PriceOf(holding.Key)??Economy.Coin.ByTicker(holding.Key).BasePrice); }
            snapshot.CallGuid = Native.Get(__instance, "CallGuid")?.ToString();
            snapshot.CallState = Native.Get(__instance, "callState")?.ToString();
            snapshot.CallerName = Native.GetString(Native.Get(__instance, "callerIdentity"), "displayName") ?? "Caller";
            snapshot.LoginReady = login != null && Native.Get(login, "IsRevealed") is bool ready && ready;
            snapshot.RecoveryReady = recovery != null && Native.Get(recovery, "IsRevealed") is bool revealed && revealed;
            snapshot.LoginStatus = SubmissionStatus(session, "glimmail-login");
            snapshot.RecoveryStatus = SubmissionStatus(session, "zoinbase-vault");
            snapshot.LoginVersion = SubmissionVersion(session, "glimmail-login");
            snapshot.RecoveryVersion = SubmissionVersion(session, "zoinbase-vault");
            snapshot.TransferComplete = CryptoPayouts.HasCompleted(session, "zoinbase-vault");
            // Original has just serialized its payload. Append one field without parsing
            // and rebuilding the entire conversation transcript on every refresh.
            Native.Set(__instance, "NetworkpublicUiStateJson", raw.Substring(0, raw.Length - 1)
                + ",\"hotlineInbox\":" + JsonConvert.SerializeObject(snapshot) + "}");
        }

        internal static Snapshot Build(bool unlocked, bool crypto, double cryptoBalance, string ticker = "BTCO", Dictionary<string,double> holdings = null)
        {
            var result = new Snapshot { InboxUnlocked = unlocked, HasCryptoAccount = crypto };
            if (!unlocked) return result;
            result.CryptoBalance = crypto ? cryptoBalance : 0;
            var mail = new List<Mail>
            {
                new Mail { Id = "family", From = "Jamie <jamie@glimmail.invalid>", Subject = "Dinner on Sunday?", Body = "Can you bring dessert this time? We are starting at six. See you then!\n\nJamie" },
                new Mail { Id = "receipt", From = "Scamazon Orders", Subject = "Your order is on its way", Body = "Your desk lamp and pack of batteries have shipped. Delivery is expected tomorrow.\n\nOrder total: $34.90" },
                new Mail { Id = "newsletter", From = "Garden Club", Subject = "This week: keeping your plants happy", Body = "Remember to water in the morning. Our next meetup is Saturday at the community garden." },
                new Mail { Id = "appointment", From = "Town Dental", Subject = "Appointment reminder", Body = "Your checkup is booked for Thursday at 10:30. Please arrive ten minutes early." },
                new Mail { Id = "security", From = "Glimmail Security", Subject = "A new sign-in was requested", Body = "A sign-in was requested for your account. Your six-digit sign-in code was sent to your phone.\n\nIf you did not request this, review your account activity." }
            };
            if (crypto)
            {
                var assets = new System.Text.StringBuilder();
                if(holdings!=null)foreach(var holding in holdings)assets.AppendLine((Economy.Coin.ByTicker(holding.Key)?.Name??holding.Key)+" ("+holding.Key+"): "+holding.Value.ToString("0.########",System.Globalization.CultureInfo.InvariantCulture));
                else assets.AppendLine((Economy.Coin.ByTicker(ticker)?.Name??ticker)+" ("+ticker+")");
                mail.Insert(2, new Mail { Id = "crypto-receipt", From = "Zoinbase Receipts", Subject = "Your crypto purchase receipt", Body = "Your recent crypto purchase was completed.\n\nPurchase value: "
                    + Format.Money(Math.Round(cryptoBalance * 0.15)) + "\nAssets held:\n" + assets + "\nExchange: Zoinbase\n\nThis receipt does not contain recovery credentials." });
                mail.Insert(4, new Mail { Id = "crypto-statement", From = "Zoinbase Accounts", Subject = "Your Zoinbase account statement", Body = "Your current crypto portfolio value is "
                    + Format.Money(cryptoBalance) + ".\n\nPortfolio breakdown:\n" + assets + "\nYour numeric recovery code is kept on your offline recovery card. It is never included in email. Only the account holder can read it aloud.\n\nZoinbase Account Services" });
            }
            result.Messages = mail.ToArray();
            return result;
        }

        internal static bool IsDigits(string value, int length)
        {
            if (value == null || value.Length != length) return false;
            foreach (char c in value) if (c < '0' || c > '9') return false;
            return true;
        }

    }
}
