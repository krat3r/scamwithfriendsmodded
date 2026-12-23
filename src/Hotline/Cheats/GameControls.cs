using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Hotline.Economy;
using Hotline.UI.Toolkit;
using UnityEngine.UIElements;

namespace Hotline.Cheats
{
    // Bind to the real economy APIs, which update run saves and Mirror SyncVars.
    internal static class GameControls
    {
        private static Type managerType, playerType, levelType;
        private static MethodInfo creditPersonal, creditTeam, setQuota, addXp;
        public static ConfigEntry<bool> DisableQuotas;
        private static string quotaInput = "1000";
        private static string status = "";
        public static object Manager => Native.GetStatic(managerType, "Instance");
        public static object Player => Native.GetStatic(playerType, "LocalPlayerInstance");
        public static object Levels => Native.GetStatic(levelType, "Instance");
        public static bool Available => managerType != null && playerType != null;
        public static bool CanManage => Manager != null && Native.Get(Manager, "isServer") is bool host && host;
        public static long? PersonalMoney => Number(Player, "SpendableMoney");
        private static long? Number(object target, string member)
        {
            var value = Native.Get(target, member);
            return value == null ? (long?)null : Convert.ToInt64(value);
        }
        private static bool Campaign(object manager) => !(Native.Get(manager, "IsArcadeMode") is bool arcade && arcade);
        public static bool QuotasOff(object manager) => DisableQuotas?.Value == true && Campaign(manager)
            && Native.Get(manager, "isServer") is bool host && host;

        public static void Install(ConfigFile config, Harmony harmony)
        {
            DisableQuotas = config.Bind("Gameplay", "DisableQuotas", false,
                "Host: allow campaign days to succeed and clock out without meeting the money quota. Does not add money or alter saved quota amounts.");
            managerType = Native.Type("ScammerGameManager");
            playerType = Native.Type("KolkataOsPlayer");
            levelType = Native.Type("PlayerLevelManager");
            if (managerType != null)
            {
                creditPersonal = AccessTools.Method(managerType, "ServerCreditSpendableMoney");
                creditTeam = AccessTools.Method(managerType, "ServerCreditTeamMoney");
                setQuota = AccessTools.Method(managerType, "ServerSetQuota");
                var met = AccessTools.PropertyGetter(managerType, "HasMetDailyQuota");
                if (met != null) harmony.Patch(met, postfix: new HarmonyMethod(typeof(GameControls), nameof(QuotaMetPostfix)));
                var check = AccessTools.Method(managerType, "ServerCheckQuotaReached");
                if (check != null) harmony.Patch(check, prefix: new HarmonyMethod(typeof(GameControls), nameof(QuotaCheckPrefix)));
            }
            if (levelType != null) addXp = AccessTools.Method(levelType, "AddXp", new[] { typeof(int) });
            DisableQuotas.SettingChanged += (_, __) => { Tick(); CryptoBank.Instance?.NotifyChanged(); };
        }

        private static void QuotaMetPostfix(object __instance, ref bool __result)
        {
            if (QuotasOff(__instance)) __result = true;
        }
        private static bool QuotaCheckPrefix(object __instance) => !QuotasOff(__instance);

        public static bool AddPersonalMoney(long amount)
        {
            var manager = Manager;
            var player = Player;
            if (!CanManage || player == null || creditPersonal == null || amount <= 0) return false;
            ulong id = Convert.ToUInt64(Native.Get(player, "RunSaveSteamId") ?? 0UL);
            if (id == 0) return false;
            long balance = PersonalMoney ?? 0;
            amount = Math.Min(amount, long.MaxValue - Math.Max(0, balance));
            if (amount <= 0) return false;
            creditPersonal.Invoke(manager, new object[] { player, id, amount, false });
            return true;
        }

        public static void Tick()
        {
            var manager = Manager;
            if (!CanManage || !Campaign(manager) || DisableQuotas == null) return;
            bool met = Number(manager, "QuotaProgress") >= Number(manager, "Quota");
            bool reached = DisableQuotas.Value || met;
            if (Native.Get(manager, "NetworkquotaReached") is bool current && current != reached)
                Native.Set(manager, "NetworkquotaReached", reached);
        }

        public static bool AddTeamMoney(long amount)
        {
            if (!CanManage || creditTeam == null || amount <= 0) return false;
            creditTeam.Invoke(Manager, new object[] { amount });
            return true;
        }
        public static bool AddXp(int amount)
        {
            if (Levels == null || addXp == null || amount <= 0) return false;
            int existing = (int)(Number(Levels, "TotalXp") ?? 0);
            amount = Math.Min(amount, int.MaxValue - existing);
            if (amount <= 0) return false;
            addXp.Invoke(Levels, new object[] { amount });
            return true;
        }
        public static bool SetQuota(int value)
        {
            if (!CanManage || !Campaign(Manager) || setQuota == null || value < 1) return false;
            setQuota.Invoke(Manager, new object[] { value });
            return true;
        }

        public static void Build(VisualElement page)
        {
            var manager = Manager;
            var level = Levels;
            W.Heading(page, "Game economy and progression");
            W.FieldRow(page, "Personal money", PersonalMoney?.ToString("N0") ?? "Load into a game");
            W.FieldRow(page, "Team money", Number(manager, "MoneyPoolLong")?.ToString("N0") ?? "—");
            W.FieldRow(page, "Total XP", Number(level, "TotalXp")?.ToString("N0") ?? "—");
            W.FieldRow(page, "Level", Number(level, "CurrentLevel")?.ToString("N0") ?? "—");
            W.FieldRow(page, "Daily quota", Number(manager, "Quota")?.ToString("N0") ?? "—");
            W.Note(page, "Money and quota controls apply to the host's campaign. XP changes your local saved progression.");
            var money = W.Row(page);
            foreach (int amount in new[] { 1000, 10000, 100000 })
            {
                int value = amount;
                var button = W.Button(money, $"+{value:N0} personal", () => Report(AddPersonalMoney(value), "Personal money added."));
                button.SetEnabled(CanManage);
            }
            W.Toggle(page, $" Infinite personal money (minimum {GameCheats.InfiniteMoneyAmount.Value:N0})",
                GameCheats.InfiniteMoney.Value, value => GameCheats.InfiniteMoney.Value = value).SetEnabled(CanManage);
            var row = W.Row(page);
            W.Button(row, "+1,000 team money", () =>
            {
                Report(AddTeamMoney(1000), "Team money added.");
            }).SetEnabled(CanManage);
            W.Button(row, "+1,000 XP", () =>
            {
                Report(AddXp(1000), "XP saved and level recalculated.");
            }).SetEnabled(level != null && addXp != null);
            W.Toggle(page, " Disable campaign quotas", DisableQuotas?.Value == true,
                value => { DisableQuotas.Value = value; ModMenu.Refresh(); }).SetEnabled(CanManage && Campaign(manager));
            W.Note(page, "With quotas off, you can clock out and advance days without earning the target. The saved quota stays intact, so switching back restores normal rules.");
            var quota = W.Row(page);
            W.TextField(quota, quotaInput, 120, value => quotaInput = value);
            W.Button(quota, "Set daily quota", () =>
            {
                if (int.TryParse(quotaInput, out int value)) Report(SetQuota(value), "Daily quota updated.");
            }).SetEnabled(CanManage && Campaign(manager));
            if (status.Length > 0) W.Note(page, status);
        }
        private static void Report(bool success, string text)
        {
            status = success ? text : "Game state is not ready for this action.";
            ModMenu.Refresh();
        }
    }
}
