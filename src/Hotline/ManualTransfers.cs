using System;
using System.Collections;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Hotline.Economy;

namespace Hotline
{
    internal static class ManualTransfers
    {
        private static MethodInfo matches;
        public static void Install(Harmony harmony)
        {
            var submit = AccessTools.Method(Native.Type("ConversationScamSession"), "SubmitField");
            matches = AccessTools.Method(Native.Type("SentinelValueFactory"), "MatchesSubmittedValue");
            if (submit == null || submit.ReturnType == typeof(void) || matches == null) return;
            harmony.Patch(submit, prefix: new HarmonyMethod(typeof(ManualTransfers).GetMethod(nameof(Prefix), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(submit.ReturnType)), postfix:new HarmonyMethod(typeof(ManualTransfers).GetMethod(nameof(Postfix),BindingFlags.NonPublic|BindingFlags.Static).MakeGenericMethod(submit.ReturnType)));
        }

        private static bool Prefix<T>(object __instance, object[] __args, ref T __result)
        {
            if (__args.Length < 5 || (__args[0] as string) != "zoinbase-vault") return true;
            var pack = ScamRegistry.FindById("zoinbase-vault");
            string error = "unavailable";
            bool recoveryOnly = true;
            if (__args[4] is bool authorized && authorized && pack != null && CryptoPayouts.IsAvailable(__instance, pack)
                && !(Native.Get(__instance, "disposed") is bool disposed && disposed)
                && !(Native.Get(__instance,"PhotoBlackmailExhausted") is bool exhausted && exhausted)
                && (__args[1] as string) == FictionalDisclosures.ZoinbaseCode)
            {
                if (CryptoPayouts.HasCompleted(__instance, pack.id)) return true;
                var state = __args[3];
                var info = state == null ? null : AccessTools.Method(state.GetType(), "GetInfo")?.Invoke(state, new object[] { FictionalDisclosures.ZoinbaseCode });
                var parts = (__args[2] as string ?? "").Split('|');
                recoveryOnly = parts.Length == 1;
                if (info != null && Native.Get(info, "IsRevealed") is bool revealed && revealed
                    && !(Native.Get(info, "IsRdpLoot") is bool loot && loot))
                {
                    bool validCode = (!recoveryOnly && parts[0] == "SEND" && CryptoPayouts.Recovered(__instance)) || (bool)matches.Invoke(null, new object[] { FictionalDisclosures.ZoinbaseCode, Native.GetString(info, "RawValue"), parts[0], Native.GetString(info, "SpokenLanguageCode") ?? "en" });
                    error = validCode ? "invalid_transfer" : "mismatch";
                    if (validCode && recoveryOnly)
                    {
                        CryptoPayouts.MarkRecovered(__instance);
                        error = "verified";
                    }
                    else if (validCode && CryptoPayouts.Recovered(__instance) && parts.Length == 4)
                    {
                        var available=CryptoPayouts.HoldingsFor(__instance,true);
                        error=ValidationStatus(parts[1],parts[2],parts[3],available,CryptoBank.Instance?.Addresses);
                        if(error!="verified")return Reject(__instance,error,ref __result);
                        if(CryptoPayouts.HoldingsFor(__instance,true).Count==1)
                        {
                            // Final asset commits only after native final verification succeeds.
                            CryptoPayouts.SetPendingTransfer(__instance,parts[1]);
                            __args[2] = Native.GetString(info, "RawValue");
                            return true;
                        }
                        if(CryptoPayouts.CreditManualAsset(__instance,parts[1]))error="verified";
                    }
                }
            }
            return Reject(__instance,error,ref __result);
        }

        private static bool Reject<T>(object session,string error,ref T result)
        {
            var progress=Progress(session,"zoinbase-vault");
            Native.Set(progress,"SubmissionStatus",error);
            int version=Native.Get(progress,"SubmissionVersion") is int v?v:0;
            Native.Set(progress,"SubmissionVersion",version+1);
            (Native.Get(session,"Changed") as Action)?.Invoke();
            result=(T)Activator.CreateInstance(typeof(T),new object[]{error,error=="verified",false,0});
            return false;
        }

        internal static string ValidationStatus(string ticker,string amount,string address,System.Collections.Generic.IDictionary<string,double> available,System.Collections.Generic.IDictionary<string,string> addresses)
        {
            if(available==null||!available.TryGetValue(ticker??"",out double owned)||owned<=0)return "wrong_asset";
            if(!double.TryParse(amount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double parsed)||double.IsNaN(parsed)||double.IsInfinity(parsed)||parsed<=0||Math.Abs(parsed-owned)>=0.000000005)return "invalid_amount";
            if(addresses==null||!addresses.TryGetValue(ticker,out string expected)||!string.Equals(address?.Trim(),expected,StringComparison.Ordinal))return "wrong_address";
            return "verified";
        }

        private static void Postfix<T>(object __instance,object[] __args,T __result)
        {
            if((__args[0] as string)!="zoinbase-vault")return;
            CryptoPayouts.FinishPendingTransfer(__instance,Native.Get(__result,"ScamCompleted") is bool done&&done);
        }

        private static object Progress(object session, string id) => Native.Get(session, "progress") is IDictionary all && all.Contains(id) ? all[id] : null;

        internal static bool Validate(string ticker, string amount, string address, string ownedTicker, double ownedAmount, System.Collections.Generic.IDictionary<string, string> addresses)
        {
            return ticker == ownedTicker && addresses != null && addresses.TryGetValue(ticker, out string expected)
                && string.Equals(address?.Trim(), expected, StringComparison.Ordinal)
                && double.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed)
                && !double.IsNaN(parsed) && !double.IsInfinity(parsed) && parsed > 0 && Math.Abs(parsed - ownedAmount) < 0.000000005;
        }
    }
}
