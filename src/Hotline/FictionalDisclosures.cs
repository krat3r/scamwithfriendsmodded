using System.Collections;
using HarmonyLib;

namespace Hotline
{
    // Use the game's own fictional-value generator and speech expansion. The AI
    // emits a token, rather than inventing numeric secrets that the game rejects.
    internal static class FictionalDisclosures
    {
        public const string GlimmailCode = "FICTIONAL_GLIMMAIL_LOGIN_CODE";
        public const string ZoinbaseCode = "FICTIONAL_ZOINBASE_RECOVERY_CODE";
        public static string CompletionSource(string id) => "hotline-" + id;
        public static string PromptRule(ScamPack pack)
        {
            if (pack.disclosureSentinel == GlimmailCode)
                return " When convinced to read your fictional Glimmail login code, emit [[" + GlimmailCode + "]] exactly; the game supplies six digits. Never invent digits. Repeat this same token if asked to repeat the code.";
            if (pack.disclosureSentinel == ZoinbaseCode)
                return " Your fictional twelve-digit Zoinbase recovery code is on your offline recovery card, never in email. When convinced to read it aloud, emit [[" + ZoinbaseCode + "]] exactly; the game supplies twelve digits. Never invent digits or substitute a word phrase. Repeat the same token if asked to repeat the code.";
            return "";
        }
        private static System.Type factory;

        public static void Install(Harmony harmony)
        {
            factory = Native.Type("SentinelValueFactory");
            var load = factory == null ? null : AccessTools.Method(factory, "EnsureLoaded");
            if (load != null) harmony.Patch(load, postfix: new HarmonyMethod(typeof(FictionalDisclosures), nameof(Register)));
        }

        private static void Register()
        {
            if (!(Native.GetStatic(factory, "definitionsByTag") is IDictionary byTag)) return;
            Add(byTag, GlimmailCode, "Glimmail sign-in code", "glimmail-login", 6);
            Add(byTag, ZoinbaseCode, "Zoinbase numeric recovery code", "zoinbase-vault", 12);
        }

        private static void Add(IDictionary byTag, string tag, string label, string appId, int digits)
        {
            if (byTag.Contains(tag)) return;
            var definition = Native.New(Native.Type("SentinelDefinition"));
            var generator = Native.New(Native.Type("SentinelGeneratorDefinition"));
            if (definition == null || generator == null) return;
            Native.Set(generator, "type", "numeric_digits");
            Native.Set(generator, "digits", digits);
            Native.Set(definition, "tag", tag);
            Native.Set(definition, "label", label);
            Native.Set(definition, "valueEach", 0);
            Native.Set(definition, "appCompletionSource", CompletionSource(appId));
            Native.Set(definition, "generator", generator);
            Native.Set(definition, "spokenFormat", "digits");
            byTag[tag] = definition;
            (Native.GetStatic(factory, "definitions") as IList)?.Add(definition);
        }
    }
}
