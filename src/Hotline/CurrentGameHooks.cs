using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace Hotline
{
    internal static class CurrentGameHooks
    {
        private sealed class CatalogCache
        {
            public int Revision = -1;
            public Array Merged;
        }
        private static readonly ConditionalWeakTable<object, CatalogCache> catalogs = new ConditionalWeakTable<object, CatalogCache>();
        private static readonly Dictionary<string, string> prompts = new Dictionary<string, string>(StringComparer.Ordinal);
        private static int promptRevision = -1;
        private static int documentRevision = -1;
        private static readonly Dictionary<string, object> documents = new Dictionary<string, object>();
        internal static int CatalogBuilds;

        public static void Install(Harmony harmony)
        {
            var catalog = Native.Type("ConversationScamCatalog");
            var load = catalog == null ? null : AccessTools.Method(catalog, "Load");
            if (load != null)
            {
                var postfix = typeof(CurrentGameHooks).GetMethod(nameof(CatalogPostfix), BindingFlags.NonPublic | BindingFlags.Static)
                    .MakeGenericMethod(load.ReturnType);
                harmony.Patch(load, postfix: new HarmonyMethod(postfix));
                ScamInjector.InstalledHooks.Add("ConversationScamCatalog.Load (cached)");
            }
            var gameplay = Native.Type("GameplayPrompts");
            var read = gameplay == null ? null : AccessTools.Method(gameplay, "ReadText");
            if (read != null)
            {
                harmony.Patch(read, prefix: new HarmonyMethod(typeof(CurrentGameHooks), nameof(ReadTextPrefix)));
                ScamInjector.InstalledHooks.Add("GameplayPrompts.ReadText (cached)");
            }
            var store = Native.Type("GameplayPromptStore");
            var get = store == null ? null : AccessTools.Method(store, "Get", new[] { typeof(string) });
            if (get != null)
            {
                var postfix = typeof(CurrentGameHooks).GetMethod(nameof(DocumentPostfix), BindingFlags.Static | BindingFlags.NonPublic)
                    .MakeGenericMethod(get.ReturnType);
                harmony.Patch(get, postfix: new HarmonyMethod(postfix));
                ScamInjector.InstalledHooks.Add("GameplayPromptStore.Get (custom app registration)");
            }
        }

        private static void DocumentPostfix<T>(string id, ref T __result)
        {
            if ((object)__result != null || id == null) return;
            var pack = ScamRegistry.FindById(id);
            if (pack == null || !ScamRegistry.IsEnabled(pack)) return;
            if (documentRevision != ScamRegistry.Revision)
            {
                documents.Clear();
                documentRevision = ScamRegistry.Revision;
            }
            if (!documents.TryGetValue(id, out var document))
            {
                document = Native.New(typeof(T));
                var values = new JObject { ["callerPrompt"] = "Only use this fictional service if it appears in your caller backstory." };
                foreach (var objective in pack.objectives)
                {
                    values["objectives." + objective.id] = objective.criteria;
                    values["objectiveDescriptions." + objective.id] = objective.text;
                }
                Native.Set(document, "Id", id);
                Native.Set(document, "Title", pack.title);
                Native.Set(document, "Prefix", "apps." + id);
                Native.Set(document, "Source", "Hotline scenario pack");
                Native.Set(document, "Defaults", values);
                Native.Set(document, "Values", values.DeepClone());
                documents[id] = document;
            }
            __result = (T)document;
        }

        private static void CatalogPostfix<T>(ref T __result)
        {
            if (!(__result is IEnumerable original)) return;
            var cache = catalogs.GetValue((object)__result, _ => new CatalogCache());
            if (cache.Revision == ScamRegistry.Revision)
            {
                __result = (T)(object)cache.Merged;
                return;
            }
            var merged = new ArrayList();
            foreach (var definition in original)
                if (ScamRegistry.FindById(Native.GetString(definition, "id")) == null) merged.Add(definition);
            foreach (var pack in ScamRegistry.Active())
            {
                var definition = ScamRegistry.BuildDefinition(pack);
                if (definition != null) merged.Add(definition);
            }
            cache.Merged = Native.ToArray(Native.Type("ConversationScamDefinition"), merged);
            cache.Revision = ScamRegistry.Revision;
            CatalogBuilds++;
            __result = (T)(object)cache.Merged;
        }

        // Supply the mod's text without parsing, serializing, or cloning the game's
        // entire prompt document on every app/call operation.
        private static bool ReadTextPrefix(string path, ref string __result)
        {
            if (path == null || !path.StartsWith("apps.", StringComparison.Ordinal)) return true;
            if (promptRevision != ScamRegistry.Revision)
            {
                prompts.Clear();
                foreach (var pack in ScamRegistry.Active())
                {
                    string prefix = "apps." + pack.AppId + ".";
                    prompts[prefix + "callerPrompt"] = "A fictional in-game service. Only use it if it appears in your caller backstory."
                        + FictionalDisclosures.PromptRule(pack);
                    foreach (var objective in pack.objectives)
                    {
                        prompts[prefix + "objectives." + objective.id] = objective.criteria ?? "";
                        prompts[prefix + "objectiveDescriptions." + objective.id] = objective.text ?? "";
                    }
                }
                promptRevision = ScamRegistry.Revision;
            }
            if (!prompts.TryGetValue(path, out var value)) return true;
            __result = value;
            return false;
        }
    }
}
