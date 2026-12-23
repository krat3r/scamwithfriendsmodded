using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Hotline
{
    internal static class ChainRules
    {
        public static void Install(Harmony harmony)
        {
            var session = Native.Type("ConversationScamSession");
            var candidates = AccessTools.Method(session, "CombinedCandidates");
            if (candidates != null)
            {
                var filter = typeof(ChainRules).GetMethod(nameof(Filter), BindingFlags.Static | BindingFlags.NonPublic)
                    .MakeGenericMethod(candidates.ReturnType);
                harmony.Patch(candidates, postfix: new HarmonyMethod(filter));
            }
            var observe = AccessTools.Method(session, "ObserveAsync");
            if (observe != null) harmony.Patch(observe, prefix: new HarmonyMethod(typeof(ChainRules), nameof(ObservePrefix)));
            var submit = AccessTools.Method(session, "SubmitField");
            if (submit != null) harmony.Patch(submit, prefix: new HarmonyMethod(typeof(ChainRules), nameof(SubmitPrefix)));
        }

        private static void Filter<T>(object __instance, ref T __result)
        {
            if (!(__result is System.Array array)) return;
            ArrayList allowed = null;
            for (int i = 0; i < array.Length; i++)
            {
                var candidate = array.GetValue(i);
                var scam = Native.Get(candidate, "Scam");
                var pack = ScamRegistry.FindById(Native.GetString(scam, "id"));
                bool keep = pack == null || CryptoPayouts.IsAvailable(__instance, pack);
                if (!keep && allowed == null)
                {
                    allowed = new ArrayList();
                    for (int j = 0; j < i; j++) allowed.Add(array.GetValue(j));
                }
                if (keep && allowed != null) allowed.Add(candidate);
            }
            if (allowed != null) __result = (T)(object)Native.ToArray(array.GetType().GetElementType(), allowed);
        }

        private static void ObservePrefix(object __instance, object[] __args)
        {
            if (__args.Length == 0 || !(Native.Get(__args[0], "OwnedProducts") is string[] owned)) return;
            HashSet<string> blocked = null;
            foreach (var pack in ScamRegistry.Active())
                if (!string.IsNullOrEmpty(pack.payoutCoin) && !CryptoPayouts.IsAvailable(__instance, pack))
                {
                    if (blocked == null) blocked = new HashSet<string>();
                    blocked.Add(pack.ProductId);
                }
            if (blocked == null) return;
            var allowed = new List<string>(owned.Length);
            foreach (string product in owned) if (!blocked.Contains(product)) allowed.Add(product);
            Native.Set(__args[0], "OwnedProducts", allowed.ToArray());
        }

        private static void SubmitPrefix(object __instance, object[] __args)
        {
            if (__args.Length < 5) return;
            var pack = ScamRegistry.FindById(__args[0] as string);
            if (pack != null && !CryptoPayouts.IsAvailable(__instance, pack)) __args[4] = false;
        }
    }
}
