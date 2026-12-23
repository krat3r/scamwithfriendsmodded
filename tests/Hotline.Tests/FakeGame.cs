using System.Collections.Generic;

// Minimal stand-ins shaped like the game's types (same names and member names).
// Global namespace, like the game's Assembly-CSharp types.

public class ConversationScamObjective
{
    public string id, text, criteria, requiredSentinel;
    public bool final, optional, requiresSubmission;
    public string[] prerequisites;
}

public class ConversationScamDefinition
{
    public bool submissionRequiresObjectives;
    public string id, appId, productId, sentinel;
    public int reward;
    public int[] rewardTiers;
    public ConversationScamObjective[] objectives;
}

public interface IConversationScamDetector { }

public class ConversationScamCandidate { public ConversationScamDefinition Scam; }
public class ConversationScamTurn { public string[] OwnedProducts; }

public class ConversationScamSession
{
    private sealed class Progress
    {
        public string SubmissionStatus;
        public int SubmissionVersion;
        public readonly HashSet<string> Completed = new HashSet<string>();
    }
    private readonly Dictionary<string, Progress> progress = new Dictionary<string, Progress>();
    public event System.Action Changed;
    private readonly IReadOnlyList<ConversationScamDefinition> catalog;
    public ConversationScamSession(IReadOnlyList<ConversationScamDefinition> catalog, IConversationScamDetector detector)
    {
        this.catalog = catalog;
        foreach (var definition in catalog) progress[definition.id] = new Progress();
    }
    public IReadOnlyList<ConversationScamDefinition> Catalog => catalog;
    public string[] LastObservedProducts;
    public bool LastSubmissionAuthorized;
    public ScamFieldVerificationResult SubmitField(string appId, string tag, string submittedValue, object callerState, bool authorized)
    {
        LastSubmissionAuthorized = authorized;
        ConversationScamDefinition definition=null;
        foreach(var item in catalog)if(item.appId==appId)definition=item;
        var objective=definition==null?null:System.Linq.Enumerable.SingleOrDefault(definition.objectives,o=>o.final&&o.requiresSubmission);
        var info=(callerState as SentinelCallState)?.GetInfo(tag);
        if(!authorized||objective==null||tag!=objective.requiredSentinel||info==null||!info.IsRevealed||submittedValue!=info.RawValue)return new ScamFieldVerificationResult("unavailable",false,false,0);
        if(definition.submissionRequiresObjectives&&objective.prerequisites!=null)
            foreach(string prerequisite in objective.prerequisites)if(!progress[definition.id].Completed.Contains(prerequisite))return new ScamFieldVerificationResult("unavailable",false,false,0);
        if(progress[definition.id].Completed.Contains(objective.id))return new ScamFieldVerificationResult("already_verified",true,true,0);
        Complete(definition.id,objective.id);
        return new ScamFieldVerificationResult("scam_completed",true,true,0);
    }
    public ConversationScamCandidate[] CombinedCandidates(IEnumerable<string> owned, IEnumerable<string> visible)
    {
        var result = new List<ConversationScamCandidate>();
        foreach (var definition in catalog) result.Add(new ConversationScamCandidate { Scam = definition });
        return result.ToArray();
    }
    public System.Threading.Tasks.Task ObserveAsync(ConversationScamTurn turn)
    {
        LastObservedProducts = turn.OwnedProducts;
        return System.Threading.Tasks.Task.CompletedTask;
    }
    public void Complete(string scamId, string objectiveId)
    {
        progress[scamId].Completed.Add(objectiveId);
        Changed?.Invoke();
    }
}

public class ConversationScamAiDetector { }
public readonly struct ScamFieldVerificationResult
{
 public string Status {get;}
 public bool FieldVerified {get;}
 public bool ScamCompleted {get;}
 public int PayoutAwarded {get;}
 public ScamFieldVerificationResult(string status,bool fieldVerified,bool scamCompleted,int payoutAwarded){Status=status;FieldVerified=fieldVerified;ScamCompleted=scamCompleted;PayoutAwarded=payoutAwarded;}
}

public class ScamTypeDefinition
{
    public string id, displayName, appId, appCompletionSource;
    public int displayOrder;
    public List<string> relevantSentinels;
    public bool HasValidCallerAiConfiguration { get; private set; }
}
public static class ScamTypeLibrary
{
    private static readonly List<ScamTypeDefinition> types = new List<ScamTypeDefinition>();
    public static List<ScamTypeDefinition> LoadAll() => types;
}

public class SentinelInfo { public string RawValue; public bool IsRevealed; }
public class SentinelCallState
{
    private readonly Dictionary<string, SentinelInfo> infos = new Dictionary<string, SentinelInfo>();
    public int Generated;
    public SentinelInfo GetInfo(string tag) => infos.TryGetValue(tag, out var info) ? info : null;
    public string EnsureSpokenValue(string tag, string languageCode = "en")
    {
        if (!infos.ContainsKey(tag)) { Generated++; infos[tag] = new SentinelInfo { RawValue = SentinelValueFactory.GetDefinition(tag)?.generator.digits == 6 ? "012345" : "012345678901", IsRevealed = true }; }
        return infos[tag].RawValue;
    }
}
public class VictimCall
{
    public bool isServer;
    public string NetworkpublicUiStateJson;
    public System.Guid CallGuid = System.Guid.NewGuid();
    public ConversationScamSession conversationScams;
    public SentinelCallState sentinelCallState = new SentinelCallState();
    public void RefreshPublicUiState() { NetworkpublicUiStateJson = "{\"callState\":\"Talking\"}"; }
}

public static class CallerDialogueSession
{
    public static string BuildPrompt(object identity, object profile, object prompts) => "You are Pat.";
}

public static class ConversationScamCatalog
{
    private static readonly ConversationScamDefinition[] stock = {
        new ConversationScamDefinition { id = "credit-card", appId = "credit-card", reward = 400 }
    };
    public static IReadOnlyList<ConversationScamDefinition> Load() => stock;
}

public static class GameplayPrompts
{
    public sealed class Snapshot
    {
        private readonly Newtonsoft.Json.Linq.JObject document;
        public Snapshot(Newtonsoft.Json.Linq.JObject document) { this.document = document; }
        public string Text(string path) => ReadText(document, path);
    }
    public static Newtonsoft.Json.Linq.JObject ParseAndValidate(string json) => Newtonsoft.Json.Linq.JObject.Parse(json);
    public static string ReadText(Newtonsoft.Json.Linq.JObject document, string path) => (string)document.SelectToken(path);
}

public class GameplayPromptStore
{
    public class Document
    {
        public string Id, Title, Prefix, Source;
        public Newtonsoft.Json.Linq.JObject Defaults, Values;
    }
    public Document Get(string id) => null;
}

public class SentinelGeneratorDefinition { public string type; public int digits; }
public class SentinelDefinition
{
    public string tag, label, appCompletionSource, spokenFormat;
    public int valueEach;
    public SentinelGeneratorDefinition generator;
}
public static class SentinelValueFactory
{
    private static readonly Dictionary<string, SentinelDefinition> definitionsByTag = new Dictionary<string, SentinelDefinition>();
    private static readonly List<SentinelDefinition> definitions = new List<SentinelDefinition>();
    public static bool MatchesSubmittedValue(string tag,string rawValue,string submittedValue,string languageCode = "en") => rawValue == submittedValue;
    public static void EnsureLoaded() { }
    public static SentinelDefinition GetDefinition(string tag)
    {
        EnsureLoaded();
        return definitionsByTag.TryGetValue(tag, out var definition) ? definition : null;
    }
}

public static class CallerIdentityLibrary
{
    public static string BuildCallerSystemPrompt(IReadOnlyList<ConversationScamDefinition> catalog, string name) => "You are " + name + ".";
}

public static class ScamazonUnlockSchedule
{
    public static int CurrentDay { get; set; } = 1;
}

public class KolkataOsApplicationProductDefinition
{
    public string id, appId, title, description, iconText, accentColor, scamId, prerequisiteProductId, iconPath, iconSvg, iconResource, category = "scam";
    public int price, unlockDay;
}

public class KolkataOsApplicationStoreManifest
{
    public KolkataOsApplicationProductDefinition[] products;
}

public class KolkataOsApplicationAccess
{
    public KolkataOsApplicationStoreManifest Seen;
    public void Configure(KolkataOsApplicationStoreManifest manifest) => Seen = manifest;
}

public class KolkataOsApplicationStoreCatalog
{
    public void SetManifest(KolkataOsApplicationStoreManifest manifest) { }
}

public class KolkataOsAppAccessDefinition
{
    public string mode = "catalog", productId;
    public int unlockDay;
}

public class KolkataOsAppDefinition
{
    public string id, title, iconText, accentColor, iconPath, iconSvg, iconResource, playerPrefsKey, contentType = "scam-form";
    public bool showOnDesktop, desktopHiddenByDefault, lobbyOnly, pinned;
    public KolkataOsAppAccessDefinition access;
}

public class KolkataOsController
{
    private List<KolkataOsAppDefinition> m_appDefinitions = new List<KolkataOsAppDefinition>();
    public List<KolkataOsAppDefinition> Apps => m_appDefinitions;
    public void BuildDesktop() { }
}

public class KolkataOsPlayer
{
    public static KolkataOsPlayer LocalPlayerInstance { get; set; } = new KolkataOsPlayer();
    public long SpendableMoney;
    public ulong RunSaveSteamId = 1;
}
public class ScammerGameManager
{
    public static ScammerGameManager Instance { get; set; } = new ScammerGameManager();
    public bool isServer;
    public bool IsArcadeMode;
    public bool IsCompetitiveMode;
    public bool NetworkdebugDayTimerDisabled;
    public bool NaturalUntimedMode;
    public float DayTimeRemaining = 300;
    public bool IsUntimedMode => !IsCompetitiveMode && (NetworkdebugDayTimerDisabled || NaturalUntimedMode);
    public void TickWorkday(float elapsed) { if (!IsUntimedMode) DayTimeRemaining -= elapsed; }
    public long MoneyPoolLong;
    public long QuotaProgress;
    public int Quota = 600;
    public bool NetworkquotaReached;
    public long RunSaveBalance;
    public bool HasMetDailyQuota => QuotaProgress >= Quota;
    public void ServerCheckQuotaReached() { NetworkquotaReached = HasMetDailyQuota; }
    public void ServerCreditSpendableMoney(object player, ulong id, long amount, bool animate = false)
    {
        ((KolkataOsPlayer)player).SpendableMoney += amount;
        RunSaveBalance += amount;
    }
    public void ServerCreditTeamMoney(long amount) { MoneyPoolLong += amount; QuotaProgress += amount; }
    public void ServerSetQuota(int value) { Quota = value; }
}
public class PlayerLevelManager
{
    public static PlayerLevelManager Instance { get; set; } = new PlayerLevelManager();
    public int TotalXp { get; private set; }
    public int CurrentLevel { get; private set; } = 1;
    public int SavedXp;
    public void AddXp(int amount) { TotalXp += amount; SavedXp = TotalXp; CurrentLevel = TotalXp / 1000 + 1; }
}
