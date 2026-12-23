using BepInEx.Configuration;
using Hotline.UI.Toolkit;
using UnityEngine.UIElements;

namespace Hotline.Cheats
{
    internal static class TimeControls
    {
        public static ConfigEntry<bool> FreezeWorkday;
        private static object controlledManager;
        private static bool previousDisabled;
        public static bool CanControl => GameControls.CanManage
            && !(Native.Get(GameControls.Manager, "IsCompetitiveMode") is bool competitive && competitive);

        public static void Bind(ConfigFile config)
        {
            FreezeWorkday = config.Bind("Gameplay", "FreezeWorkdayClock", false,
                "Host: pause the workday countdown using the native untimed-day flag. Resume from the remaining time when disabled. Does not affect competitive rounds or the review timer.");
            FreezeWorkday.SettingChanged += (_, __) => Tick();
        }

        public static void Tick()
        {
            var manager = GameControls.Manager;
            if (!ReferenceEquals(manager, controlledManager)) controlledManager = null;
            if (!CanControl)
            {
                if (controlledManager != null && GameControls.CanManage)
                    Native.Set(manager, "NetworkdebugDayTimerDisabled", previousDisabled);
                controlledManager = null;
                return;
            }
            if (FreezeWorkday?.Value == true)
            {
                if (controlledManager == null)
                {
                    if (!(Native.Get(manager, "NetworkdebugDayTimerDisabled") is bool value)) return;
                    previousDisabled = value;
                    controlledManager = manager;
                }
                if (!(Native.Get(manager, "NetworkdebugDayTimerDisabled") is bool disabled) || !disabled)
                    Native.Set(manager, "NetworkdebugDayTimerDisabled", true);
            }
            else if (controlledManager != null)
            {
                Native.Set(manager, "NetworkdebugDayTimerDisabled", previousDisabled);
                controlledManager = null;
            }
        }

        public static void Build(VisualElement page)
        {
            W.Heading(page, "Workday clock");
            W.Toggle(page, " Freeze workday clock (infinite time)", FreezeWorkday?.Value == true,
                value => { FreezeWorkday.Value = value; ModMenu.Refresh(); }).SetEnabled(CanControl);
            W.Note(page, "Host setting. Turn off to resume the remaining time. You can still clock out manually; the review timer keeps running.");
        }
    }
}
