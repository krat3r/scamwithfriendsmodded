using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Hotline;

internal static class Program
{
    private static int passed, failed;

    private static int Main()
    {
        var temp = Path.Combine(Path.GetTempPath(), "swyf-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        // BepInEx normally fills these in at startup.
        AccessTools.PropertySetter(typeof(Paths), nameof(Paths.ConfigPath)).Invoke(null, new object[] { temp });
        AccessTools.PropertySetter(typeof(Paths), nameof(Paths.BepInExRootPath)).Invoke(null, new object[] { temp });

        var log = new ManualLogSource("tests");
        BepInEx.Logging.Logger.Sources.Add(log);
        Mod.Log = log;
        var config = new ConfigFile(Path.Combine(temp, "test.cfg"), true);
        Mod.LogGameEvents = config.Bind("Debug", "LogGameEvents", true, "");

        CallContext.Bind(config);
        CallContext.ForcedTier.Value = "regular"; // fixed x1 rewards keep the checks below exact

        GameProbe.Scan();
        Check(GameProbe.Missing.Count == 0, "all probed types resolve: missing " + string.Join(",", GameProbe.Missing));

        ScamRegistry.Init(config, AppContext.BaseDirectory);
        Check(ScamRegistry.Packs.Count == 4, "four bundled scam packs load");
        File.WriteAllText(Path.Combine(ScamRegistry.UserFolder, "broken.json"), "{ \"id\": \"x\" }");
        ScamRegistry.Reload();
        Check(ScamRegistry.Packs.Count == 4, "invalid user pack is rejected");

        var harmony = new Harmony("tests");
        CurrentGameHooks.Install(harmony);
        FictionalDisclosures.Install(harmony);
        InboxAccess.Install(harmony);
        ScamInjector.Install(harmony);
        ChainRules.Install(harmony);
        Hotline.Cheats.GameControls.Install(config, harmony);
        Hotline.Cheats.TimeControls.Bind(config);
        ScamazonHooks.Install(harmony);

        TestSession();
        TestDisabledPack();
        TestCallerPrompt();
        TestScamazon();
        TestDesktop();
        TestDump();
        TestTierScaling();
        TestRaid();
        TestCurrentGame();
        TestCryptoPayout();
        TestPerformanceAndAccounts();
        TestGameControls();
        TestTimeAndCallerControls();
        TestCryptoBalanceRanges();
        TestWalletMessages();
        TestInbox();
        InstallerTests.Run(Check);
        TestManualTransfers();
        TestDisclosureAndPortfolioPresentation();

        harmony.UnpatchSelf();
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static ConversationScamDefinition Stock() => new ConversationScamDefinition
    {
        id = "credit-card", appId = "credit-card", productId = "scam-credit-card", reward = 400,
        objectives = new[] { new ConversationScamObjective { id = "number", final = true, requiresSubmission = true } },
    };

    private static void TestSession()
    {
        var session = new ConversationScamSession(new[] { Stock() }, null);
        var ids = session.Catalog.Select(d => d.id).ToArray();
        Check(ids.Length == 5 && ids[0] == "credit-card", "session catalog keeps stock scam and adds 4 modded: " + string.Join(",", ids));
        var zoin = session.Catalog.First(d => d.id == "zoinbase-vault");
        Check(zoin.productId == "scam-zoinbase-vault" && zoin.appId == "zoinbase-vault", "definition ids set");
        Check(zoin.reward == 0, "crypto scam pays 0 game money (its payout is coins)");
        Check(session.Catalog.First(d => d.id == "glimmail-login").reward == 350, "cash scam keeps its game reward");
        var transfer = zoin.objectives.First(o => o.id == "transfer");
        var glimmail = session.Catalog.First(d => d.id == "glimmail-login");
        Check(glimmail.sentinel == FictionalDisclosures.GlimmailCode
            && glimmail.objectives.Single(o => o.final).requiredSentinel == FictionalDisclosures.GlimmailCode
            && glimmail.objectives.Single(o => o.final).requiresSubmission && !glimmail.submissionRequiresObjectives,
            "Glimmail requires manual code submission without an extra AI milestone gate");
        var code = SentinelValueFactory.GetDefinition(FictionalDisclosures.GlimmailCode);
        Check(code?.generator.type == "numeric_digits" && code.generator.digits == 6,
            "Glimmail disclosure is registered with the game's six-digit fictional generator");
        Check(transfer.final && transfer.requiresSubmission && transfer.requiredSentinel == FictionalDisclosures.ZoinbaseCode && transfer.prerequisites.Length == 3 && transfer.criteria.Length > 20,
            "final objective converted with prerequisites and criteria");
        Check(!zoin.objectives.Any(o => o.id == "phrase"), "word recovery phrase replaced with numeric recovery");

        var again = new ConversationScamSession(session.Catalog, null);
        Check(again.Catalog.Count == 5, "already-present scams are not duplicated");
    }

    private static void TestInbox()
    {
        var closed = InboxAccess.Build(false, true, 250000);
        Check(closed.Messages.Length == 0, "locked inbox never exposes mail or recovery values");
        var ordinary = InboxAccess.Build(true, false, 250000);
        Check(ordinary.Messages.Length >= 4 && !ordinary.Messages.Any(m => (m.Subject + m.Body).Contains("Zoinbase")), "non-crypto callers receive only ordinary mail");
        var crypto = InboxAccess.Build(true, true, 250000);
        Check(crypto.Messages.Any(m => m.Id == "crypto-receipt") && crypto.Messages.Any(m => m.Id == "crypto-statement") && crypto.Messages.Length > 4, "crypto callers receive receipts and a statement among ordinary mail");
        Check(crypto.CryptoBalance == 250000 && crypto.Messages.Single(m => m.Id == "crypto-statement").Body.Contains(Hotline.Economy.Format.Money(250000)), "statement displays the actual caller portfolio value");
        Check(!crypto.Messages.Any(m => m.Id == "recovery") && !Newtonsoft.Json.JsonConvert.SerializeObject(crypto).Contains("012345678901"), "inbox never contains the recovery code");
        Check(InboxAccess.IsDigits("000001", 6) && !InboxAccess.IsDigits("12345", 6) && !InboxAccess.IsDigits("12345x", 6), "entry validation checks exact length and ASCII digits");
        var roundtrip = Newtonsoft.Json.JsonConvert.DeserializeObject<InboxAccess.Envelope>("{\"callerName\":\"ignored native field\",\"hotlineInbox\":" + Newtonsoft.Json.JsonConvert.SerializeObject(crypto) + "}");
        Check(roundtrip.hotlineInbox.Messages.Length == crypto.Messages.Length, "mailbox survives native UI envelope serialization");
        var recovery = SentinelValueFactory.GetDefinition(FictionalDisclosures.ZoinbaseCode);
        Check(recovery?.generator.digits == 12 && recovery.appCompletionSource == FictionalDisclosures.CompletionSource("zoinbase-vault"), "twelve-digit recovery generator uses the registered verification source");
        var types = ScamTypeLibrary.LoadAll();
        Check(types.Count(t => t.id == "glimmail-login") == 1 && types.Single(t => t.id == "zoinbase-vault").HasValidCallerAiConfiguration, "both manual apps register native verification types");
        Check(ScamTypeLibrary.LoadAll().Count == types.Count, "type catalog reads do not duplicate custom entries");
        var pack = ScamRegistry.FindById("zoinbase-vault");
        CallContext.Accounts.Clear();
        CallContext.Accounts.Add("zoinbase-vault");
        var session = new ConversationScamSession(new[] { Stock() }, null);
        session.SubmitField(pack.AppId, FictionalDisclosures.ZoinbaseCode, "012345678901", null, true);
        Check(!session.LastSubmissionAuthorized, "manual transfer blocked before same-call Glimmail completion");
        var call = new VictimCall { isServer = true, conversationScams = session };
        call.RefreshPublicUiState();
        Check(!call.NetworkpublicUiStateJson.Contains("012345678901") && call.sentinelCallState.Generated == 0, "server never generates or publishes recovery data before inbox access");
        session.Complete("glimmail-login", "code");
        call.RefreshPublicUiState();
        var envelope = Newtonsoft.Json.JsonConvert.DeserializeObject<InboxAccess.Envelope>(call.NetworkpublicUiStateJson);
        Check(envelope.hotlineInbox.InboxUnlocked && envelope.hotlineInbox.Messages.Any(m => m.Id == "crypto-receipt") && !envelope.hotlineInbox.RecoveryReady, "inbox access publishes receipts without revealing a recovery code");
        call.RefreshPublicUiState();
        Check(call.sentinelCallState.Generated == 0 && !call.NetworkpublicUiStateJson.Contains("012345678901"), "UI refresh cannot generate or expose a recovery code");
        call.sentinelCallState.EnsureSpokenValue(FictionalDisclosures.ZoinbaseCode);
        call.RefreshPublicUiState();
        envelope = Newtonsoft.Json.JsonConvert.DeserializeObject<InboxAccess.Envelope>(call.NetworkpublicUiStateJson);
        Check(envelope.hotlineInbox.RecoveryReady && !call.NetworkpublicUiStateJson.Contains("012345678901"), "spoken disclosure unlocks entry readiness without copying the code into mailbox data");
        var guest = new VictimCall { isServer = false, conversationScams = session };
        guest.RefreshPublicUiState();
        Check(!guest.NetworkpublicUiStateJson.Contains("hotlineInbox"), "guest cannot construct an authoritative inbox snapshot");
        session.SubmitField(pack.AppId, FictionalDisclosures.ZoinbaseCode, "012345678901", null, true);
        Check(session.LastSubmissionAuthorized, "manual transfer can reach native verifier after Glimmail completion");
        session.SubmitField(pack.AppId, FictionalDisclosures.ZoinbaseCode, "012345678901", null, false);
        Check(!session.LastSubmissionAuthorized, "chain hook preserves a native authorization rejection");
        CallContext.Accounts.Clear();
    }

    private static void TestDisabledPack()
    {
        var pack = ScamRegistry.FindById("fastlane-toll");
        ScamRegistry.SetEnabled(pack, false);
        var session = new ConversationScamSession(new[] { Stock() }, null);
        Check(session.Catalog.Count == 4 && session.Catalog.All(d => d.id != "fastlane-toll"), "disabled pack is left out of calls");
        ScamRegistry.SetEnabled(pack, true);
    }

    private static void TestCallerPrompt()
    {
        CallContext.Reset();
        var prompt = CallerDialogueSession.BuildPrompt(null, null, null);
        Check(prompt.StartsWith("You are Pat.") && prompt.Contains(TargetTier.Regular.PersonaHint), "caller prompt gets the tier persona");
        Check(CallContext.Accounts.Count >= 1, "every caller uses at least one modded service");
        bool onlyOwn = true;
        foreach (var pack in ScamRegistry.Packs)
            if (prompt.Contains(pack.callerPersona.Trim()) != CallContext.Uses(pack)) onlyOwn = false;
        Check(onlyOwn, "caller prompt only includes backstories for services this caller uses");
        var tier = CallContext.Current;
        Check(CallContext.NetWorthEstimate >= tier.NetWorthMin && CallContext.NetWorthEstimate <= tier.NetWorthMax, "net worth estimate is within the tier range");
    }

    private static void TestScamazon()
    {
        var manifest = new KolkataOsApplicationStoreManifest
        {
            products = new[] { new KolkataOsApplicationProductDefinition { id = "scam-credit-card", appId = "credit-card", price = 500, category = "scam" } },
        };
        var access = new KolkataOsApplicationAccess();
        access.Configure(manifest);
        Check(access.Seen.products.Length == 5, "Scamazon manifest gets 4 products");
        var zoin = access.Seen.products.First(p => p.id == "scam-zoinbase-vault");
        Check(zoin.appId == "zoinbase-vault" && zoin.scamId == "zoinbase-vault" && zoin.price == 1500 && zoin.iconText == "ZB" && zoin.category == "scam",
            "product cloned from stock template with pack values");
        new KolkataOsApplicationAccess().Configure(manifest);
        Check(manifest.products.Length == 5, "products not duplicated on second configure");
    }

    private static void TestDesktop()
    {
        var controller = new KolkataOsController();
        var template = new KolkataOsAppDefinition { id = "credit-card", access = new KolkataOsAppAccessDefinition { productId = "scam-credit-card" } };
        controller.Apps.Add(template);
        controller.BuildDesktop();
        Check(controller.Apps.Count == 6, "desktop gets 4 scam apps and a starting wallet");
        var glim = controller.Apps.First(a => a.id == "glimmail-login");
        Check(glim.access.productId == "scam-glimmail-login" && glim.contentType == "scam-form" && glim.title == "Glimmail Account Recovery",
            "app cloned from stock app and unlocked by its own product");
        Check(template.access.productId == "scam-credit-card", "stock app's access block is not modified");
        controller.BuildDesktop();
        Check(controller.Apps.Count == 6, "apps not duplicated on rebuild");
        var wallet = controller.Apps.Single(a => a.id == "hotline-wallet");
        Check(wallet.access.mode == "default" && wallet.access.productId == null && wallet.showOnDesktop,
            "wallet starts unlocked without a purchase or day requirement");
        Check(controller.Apps.Where(a => a.id != "credit-card").All(a => File.Exists(a.iconPath ?? a.iconSvg)),
            "all Hotline desktop apps have packaged custom logos");
    }

    private static void TestDump()
    {
        var path = CatalogDump.Write();
        var text = File.ReadAllText(path);
        Check(text.Contains("\"credit-card\"") && text.Contains("scamazonProducts") && text.Contains("computerApps"), "catalog dump written");
    }

    private static void TestTierScaling()
    {
        CallContext.ForcedTier.Value = "whale";
        CallContext.Reset();
        var stock = Stock();
        var session = new ConversationScamSession(new[] { stock }, null);
        Check(session.Catalog[0].reward == 2000 && stock.reward == 400, "whale target scales a per-call copy of the stock reward (400 -> 2000)");
        Check(session.Catalog.First(d => d.id == "glimmail-login").reward == 1750, "whale target scales modded rewards too");
        CallContext.ForcedTier.Value = "regular";
        CallContext.Reset();
    }

    private static void TestRaid()
    {
        var folder = Path.Combine(Paths.ConfigPath, "raid-test");
        Hotline.Economy.CryptoBank.Init(folder, seed: 42);
        var bank = Hotline.Economy.CryptoBank.Instance;
        bank.Wallet.Credit("BTCO", 1);
        bool raided = false, warned = false;
        int raidDay = 0;
        bank.Raided += _ => raided = true;
        bank.Heat.WarningIssued += () => warned = true;

        bank.Heat.Value = 100;
        bank.OnDay(1);
        Check(warned && !raided && bank.Wallet.Value(bank.Market) > 0, "first day over the line is a warning, not a raid");

        for (int day = 2; day <= 30 && !raided; day++) { bank.Heat.Value = 100; bank.OnDay(day); raidDay = day; }
        Check(raided && bank.Wallet.Value(bank.Market) == 0, "staying at max heat after the warning gets you raided and the wallet seized");

        bank.Heat.Value = 40;
        warned = false;
        bank.OnDay(raidDay + 1);
        Check(!warned && !bank.Heat.Warned, "dropping below the line clears the warning");
        Check(File.Exists(Path.Combine(folder, "crypto-state.json")), "crypto state is saved");
    }

    private static void TestCurrentGame()
    {
        Check(ConversationScamCatalog.Load().Count == 5, "central catalog includes custom scenarios");
        Check(ConversationScamCatalog.Load().Count == 5, "central catalog remains idempotent");
        var store = new GameplayPromptStore();
        var registered = store.Get("glimmail-login");
        Check(registered?.Prefix == "apps.glimmail-login", "modded apps pass the game's visible-task prompt registry check");
        Check(ReferenceEquals(registered, store.Get("glimmail-login")), "custom prompt registry entries are cached");
        Check(store.Get("hotline-wallet") == null, "wallet app does not count as a conversation objective app");
        var document = new Newtonsoft.Json.Linq.JObject();
        var snapshot = new GameplayPrompts.Snapshot(document);
        var pack = ScamRegistry.FindById("glimmail-login");
        Check(snapshot.Text("apps.glimmail-login.objectives." + pack.objectives[0].id) == pack.objectives[0].criteria,
            "prompt snapshot contains custom objective criteria");
        Check(document["apps"] == null, "snapshot injection leaves its source document untouched");
        var parsed = GameplayPrompts.ParseAndValidate("{}");
        Check(new GameplayPrompts.Snapshot(parsed).Text("apps.glimmail-login.callerPrompt") != null,
            "custom text is available without rewriting the prompt document");
        ScamRegistry.SetEnabled(pack, false);
        Check(ConversationScamCatalog.Load().Count == 4, "central catalog respects disabled scenarios");
        Check(store.Get(pack.id) == null, "disabled scenarios cannot pass the visible-task registry check");
        ScamRegistry.SetEnabled(pack, true);
        CallContext.ForcedTier.Value = "whale";
        CallContext.BeginCall();
        var session = new ConversationScamSession(ConversationScamCatalog.Load(), null);
        Check(session.Catalog.First(d => d.id == pack.id).reward == 1750, "central-catalog scenarios get per-call wealth scaling");
        Check(ConversationScamCatalog.Load().First(d => d.id == pack.id).reward == 350, "per-call scaling preserves central rewards");
        CallContext.ForcedTier.Value = "broke";
        CallContext.BeginCall();
        Check(CallContext.Current == TargetTier.Broke, "a new call immediately rolls fresh caller state");
        CallContext.ForcedTier.Value = "regular";
        CallContext.Reset();
    }

    private static void TestCryptoPayout()
    {
        CryptoPayouts.ResetForTests();
        CallContext.ForcedTier.Value = "regular";
        CallContext.Reset();
        var folder = Path.Combine(Paths.ConfigPath, "payout-test");
        Hotline.Economy.CryptoBank.Init(folder, seed: 42);
        var bank = Hotline.Economy.CryptoBank.Instance;
        var pack = ScamRegistry.FindById("zoinbase-vault");
        CallContext.EnsureTier();
        CallContext.Accounts.Add("glimmail-login");
        CallContext.Accounts.Add("zoinbase-vault");
        var session = new ConversationScamSession(new[] { Stock() }, null);
        var access = ScamRegistry.FindById("glimmail-login");
        Check(!CryptoPayouts.IsAvailable(session, pack), "Zoinbase is locked before Glimmail access");
        Check(session.CombinedCandidates(null, null).All(c => c.Scam.id != pack.id), "locked crypto objectives are withheld from the AI judge");
        var turn = new ConversationScamTurn { OwnedProducts = new[] { pack.ProductId, access.ProductId } };
        session.ObserveAsync(turn).GetAwaiter().GetResult();
        Check(!session.LastObservedProducts.Contains(pack.ProductId), "locked crypto is excluded from turn evaluation");
        session.Complete(access.id, access.objectives.Single(o => o.final).id);
        Check(CryptoPayouts.IsAvailable(session, pack), "successful Glimmail access unlocks Zoinbase for a crypto caller");
        Check(bank.Wallet.Value(bank.Market) == 0, "cash objective completion does not credit crypto");
        double expectedValue = CryptoPayouts.ValueFor(session, pack.id);
        CallContext.BeginCall(); // A different caller must not change this session's payout.
        session.Complete(pack.id, pack.objectives.Single(o => o.final).id);
        CryptoPayouts.Poll();
        Check(Math.Abs(bank.Wallet.Value(bank.Market) - expectedValue) < 0.001 && bank.Heat.Value == 2,
            "completed crypto objective credits coins and adds caller-tier heat");
        CryptoPayouts.Poll();
        session.Complete(pack.id, pack.objectives.Single(o => o.final).id);
        Check(CryptoPayouts.PayoutsMade == 1, "polling and repeated change events cannot duplicate a payout");
        Hotline.Economy.CryptoBank.Init(folder, seed: 7);
        Check(Math.Abs(Hotline.Economy.CryptoBank.Instance.Wallet.Value(Hotline.Economy.CryptoBank.Instance.Market) - expectedValue) < 0.001,
            "crypto payout survives a wallet reload");
        var reversed = new ConversationScamSession(new[] { Stock() }, null);
        reversed.Complete(pack.id, pack.objectives.Single(o => o.final).id);
        reversed.Complete(access.id, access.objectives.Single(o => o.final).id);
        CryptoPayouts.Poll();
        Check(CryptoPayouts.PayoutsMade == 1, "Glimmail access obtained after a crypto completion cannot retroactively unlock its payout");
        CryptoPayouts.ResetForTests();
    }

    private static void TestPerformanceAndAccounts()
    {
        var first = ConversationScamCatalog.Load();
        int builds = CurrentGameHooks.CatalogBuilds;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        bool reused = true;
        for (int i = 0; i < 10000; i++) reused &= ReferenceEquals(first, ConversationScamCatalog.Load());
        timer.Stop();
        Check(reused && CurrentGameHooks.CatalogBuilds == builds,
            $"10,000 catalog reads reuse cached definitions ({timer.ElapsedMilliseconds} ms)");
        int glimmail = 0, crypto = 0;
        bool consistent = true;
        for (int i = 0; i < 400; i++)
        {
            CallContext.BeginCall();
            bool email = CallContext.Accounts.Contains("glimmail-login");
            bool coins = CallContext.Accounts.Contains("zoinbase-vault");
            if (email) glimmail++;
            if (coins) crypto++;
            consistent &= !coins || email;
        }
        Check(consistent && crypto > 0 && crypto < glimmail, "only some Glimmail callers have a linked crypto account");
        CallContext.Accounts.Clear();
        CallContext.Accounts.Add("glimmail-login");
        string prompt = CallerDialogueSession.BuildPrompt(null, null, null);
        Check(prompt.Contains("no Zoinbase account or crypto holdings"), "non-crypto callers are instructed not to invent crypto inbox information");
        var session = new ConversationScamSession(new[] { Stock() }, null);
        var access = ScamRegistry.FindById("glimmail-login");
        var zoinbase = ScamRegistry.FindById("zoinbase-vault");
        session.Complete(access.id, access.objectives.Single(o => o.final).id);
        Check(!CryptoPayouts.IsAvailable(session, zoinbase), "Glimmail access does not create crypto information for a non-crypto caller");
        CryptoPayouts.ResetForTests();
    }

    private static void TestGameControls()
    {
        var manager = ScammerGameManager.Instance;
        manager.isServer = true;
        Check(Hotline.Cheats.GameControls.AddPersonalMoney(1000) && KolkataOsPlayer.LocalPlayerInstance.SpendableMoney == 1000
            && manager.RunSaveBalance == 1000, "personal money controls update authoritative player and run-save values");
        Check(Hotline.Cheats.GameControls.AddTeamMoney(500) && manager.MoneyPoolLong == 500,
            "team money uses the authoritative credit API");
        Check(Hotline.Cheats.GameControls.SetQuota(800) && manager.Quota == 800,
            "quota editor uses the authoritative setter");
        Hotline.Cheats.GameControls.SetQuota(600);
        Check(Hotline.Cheats.GameControls.AddXp(1000) && PlayerLevelManager.Instance.SavedXp == 1000
            && PlayerLevelManager.Instance.CurrentLevel == 2, "XP changes save progression and recalculate level");
        manager.QuotaProgress = 0;
        Hotline.Cheats.GameControls.DisableQuotas.Value = true;
        Check(manager.HasMetDailyQuota && manager.NetworkquotaReached && manager.Quota == 600 && manager.MoneyPoolLong == 500,
            "quotas off bypasses failure without changing the saved target or awarding money");
        Hotline.Cheats.GameControls.DisableQuotas.Value = false;
        Check(!manager.HasMetDailyQuota && !manager.NetworkquotaReached, "quotas on restores normal requirement checks");
        manager.IsArcadeMode = true;
        Hotline.Cheats.GameControls.DisableQuotas.Value = true;
        Check(!manager.HasMetDailyQuota, "campaign quota bypass does not change arcade rules");
        manager.IsArcadeMode = false;
        manager.isServer = false;
        Check(!manager.HasMetDailyQuota && !Hotline.Cheats.GameControls.AddPersonalMoney(1000),
            "guests cannot change server money or bypass server quotas");
        Hotline.Cheats.GameControls.DisableQuotas.Value = false;
    }

    private static void TestTimeAndCallerControls()
    {
        var manager = ScammerGameManager.Instance;
        manager.isServer = true;
        manager.DayTimeRemaining = 123;
        Hotline.Cheats.TimeControls.FreezeWorkday.Value = true;
        manager.TickWorkday(10);
        Check(manager.IsUntimedMode && manager.DayTimeRemaining == 123, "freeze uses native untimed flag and preserves remaining workday time");
        Hotline.Cheats.TimeControls.FreezeWorkday.Value = false;
        manager.TickWorkday(3);
        Check(!manager.NetworkdebugDayTimerDisabled && manager.DayTimeRemaining == 120, "turning freeze off resumes the existing countdown");
        manager.NetworkdebugDayTimerDisabled = true;
        Hotline.Cheats.TimeControls.FreezeWorkday.Value = true;
        Hotline.Cheats.TimeControls.FreezeWorkday.Value = false;
        Check(manager.NetworkdebugDayTimerDisabled, "disabling our freeze preserves a pre-existing native timer override");
        manager.NetworkdebugDayTimerDisabled = false;
        manager.isServer = false;
        Hotline.Cheats.TimeControls.FreezeWorkday.Value = true;
        Check(!manager.NetworkdebugDayTimerDisabled, "guests cannot freeze the server clock");
        manager.isServer = true;
        manager.IsCompetitiveMode = true;
        Hotline.Cheats.TimeControls.Tick();
        Check(!manager.NetworkdebugDayTimerDisabled, "competitive timers are left unchanged");
        manager.IsCompetitiveMode = false;
        Hotline.Cheats.TimeControls.Tick();
        manager.NetworkdebugDayTimerDisabled = false;
        Hotline.Cheats.TimeControls.Tick();
        Check(manager.NetworkdebugDayTimerDisabled, "freeze is reapplied after a day reset");
        manager.IsCompetitiveMode = true;
        Hotline.Cheats.TimeControls.Tick();
        Check(!manager.NetworkdebugDayTimerDisabled, "switching to competitive releases our previous timer override");
        manager.IsCompetitiveMode = false;
        Hotline.Cheats.TimeControls.FreezeWorkday.Value = false;
        Check(CallContext.QueueCryptoCaller(), "host can queue a crypto caller");
        CallContext.BeginCall();
        Check(!CallContext.CryptoCallerQueued && CallContext.Accounts.Contains("glimmail-login") && CallContext.Accounts.Contains("zoinbase-vault"), "one-shot rig supplies both accounts and consumes the queued request");
        CallContext.QueueCryptoCaller();
        CallContext.CancelQueuedCryptoCaller();
        Check(!CallContext.CryptoCallerQueued, "queued crypto callers can be cancelled");
        CallContext.AlwaysCryptoCallers.Value = true;
        bool allCrypto = true;
        for (int i = 0; i < 50; i++) { CallContext.BeginCall(); allCrypto &= CallContext.Accounts.Contains("glimmail-login") && CallContext.Accounts.Contains("zoinbase-vault"); }
        Check(allCrypto, "always-crypto mode guarantees both accounts across future callers");
        CallContext.AlwaysCryptoCallers.Value = false;
        var zoin = ScamRegistry.FindById("zoinbase-vault");
        ScamRegistry.SetEnabled(zoin, false);
        Check(!CallContext.QueueCryptoCaller(), "rig requires both app packs enabled");
        ScamRegistry.SetEnabled(zoin, true);
        manager.isServer = false;
        Check(!CallContext.QueueCryptoCaller(), "guest cannot queue a host caller");
        manager.isServer = true;
        CallContext.BeginCall();
        Check(!InboxAccess.Build(true, true, 250000).Messages.Any(m => m.Id == "recovery"), "caller rigging supplies account clues without recovery credentials");
    }

    private static void TestCryptoBalanceRanges()
    {
        var pack = ScamRegistry.FindById("zoinbase-vault");
        string previous = CallContext.ForcedTier.Value;
        foreach (var tier in TargetTier.All)
        {
            CallContext.ForcedTier.Value = tier.Id;
            double min = double.MaxValue, max = 0;
            bool inRange = true;
            for (int i = 0; i < 100; i++)
            {
                CallContext.BeginCall();
                double value = CallContext.CryptoValue(pack);
                min = Math.Min(min, value); max = Math.Max(max, value);
                inRange &= value >= pack.reward * tier.CryptoMinMultiplier && value <= pack.reward * tier.CryptoMaxMultiplier;
            }
            Check(inRange && max > min, tier.Label + " crypto balances vary within their configured range");
        }
        Check(pack.reward * TargetTier.Whale.CryptoMinMultiplier == 100000 && pack.reward * TargetTier.Whale.CryptoMaxMultiplier == 500000, "default whale portfolios are 100k to 500k without changing cash scaling");
        Check(TargetTier.Whale.RewardMultiplier == 5, "crypto buff preserves the existing cash reward multiplier");
        CallContext.ForcedTier.Value = "whale";
        CallContext.BeginCall();
        CallContext.Accounts.Add("glimmail-login"); CallContext.Accounts.Add("zoinbase-vault");
        var session = new ConversationScamSession(new[] { Stock() }, null);
        double balance = CryptoPayouts.ValueFor(session, pack.id);
        string prompt = CallerDialogueSession.BuildPrompt(null, null, null);
        Check(prompt.Contains(Hotline.Economy.Format.Money(balance)) && prompt.Contains("[[" + FictionalDisclosures.ZoinbaseCode + "]]"), "caller prompt uses the authoritative portfolio and spoken recovery token");
        CallContext.ForcedTier.Value = "broke";
        CallContext.BeginCall();
        Check(CryptoPayouts.ValueFor(session, pack.id) == balance, "a later caller cannot alter the captured whale portfolio");
        CallContext.ForcedTier.Value = previous;
        CallContext.BeginCall();
    }

    private static void TestManualTransfers()
    {
        var patch = new Harmony("tests.manual-transfers");
        ManualTransfers.Install(patch);
        CryptoPayouts.ResetForTests();
        var folder=Path.Combine(Paths.ConfigPath,"transfer-test");
        Hotline.Economy.CryptoBank.Init(folder,42);
        var bank=Hotline.Economy.CryptoBank.Instance;
        Check(bank.Addresses.Count==4 && bank.Addresses.Values.Distinct().Count()==4,"each coin has a distinct synthetic receiving address");
        string saved=bank.Addresses["BTCO"];
        Hotline.Economy.CryptoBank.Init(folder,43);bank=Hotline.Economy.CryptoBank.Instance;
        Check(bank.Addresses["BTCO"]==saved,"receiving addresses persist across reloads");
        CallContext.ForcedTier.Value="whale";
        CallContext.BeginCall();CallContext.Accounts.Add("glimmail-login");CallContext.Accounts.Add("zoinbase-vault");
        var session=new ConversationScamSession(new[]{Stock()},null);
        session.Complete("glimmail-login","code");
        Check(!session.Catalog.First(d=>d.id=="zoinbase-vault").submissionRequiresObjectives,"Zoinbase disclosure is not blocked by missed AI checklist milestones");
        var state=new SentinelCallState();
        string tag=FictionalDisclosures.ZoinbaseCode;
        var notSpoken=session.SubmitField("zoinbase-vault",tag,"012345678901",state,true);
        Check(!notSpoken.FieldVerified&&!CryptoPayouts.Recovered(session),"recovery remains locked before spoken disclosure");
        state.EnsureSpokenValue(tag);
        var wrong=session.SubmitField("zoinbase-vault",tag,"111111111111",state,true);
        Check(wrong.Status=="mismatch"&&!CryptoPayouts.Recovered(session),"wrong recovery code cannot unlock transfers");
        var recovered=session.SubmitField("zoinbase-vault",tag,"012345678901",state,true);
        Check(recovered.FieldVerified&&!recovered.ScamCompleted&&CryptoPayouts.Recovered(session)&&!CryptoPayouts.HasCompleted(session,"zoinbase-vault"),"valid recovery unlocks account without completing or paying the scam");
        string ticker=CryptoPayouts.TickerFor(session), address=bank.Addresses[ticker];
        double quantity=CryptoPayouts.AmountFor(session);
        string amount=quantity.ToString("0.########",System.Globalization.CultureInfo.InvariantCulture);
        Check(!ManualTransfers.Validate("BAD",amount,address,ticker,quantity,bank.Addresses)
            && !ManualTransfers.Validate(ticker,amount,bank.Addresses[CoinOther(ticker)],ticker,quantity,bank.Addresses)
            && !ManualTransfers.Validate(ticker,"NaN",address,ticker,quantity,bank.Addresses)
            && !ManualTransfers.Validate(ticker,"-1",address,ticker,quantity,bank.Addresses),"wrong assets, cross-coin addresses and invalid amounts are rejected");
        var bad=session.SubmitField("zoinbase-vault",tag,"SEND|"+ticker+"|0|"+address,state,true);
        Check(!bad.ScamCompleted&&!CryptoPayouts.HasCompleted(session,"zoinbase-vault"),"a rejected transfer never advances the final objective");
        string payload="SEND|"+ticker+"|"+amount+"|"+address;
        var denied=session.SubmitField("zoinbase-vault",tag,payload,state,false);
        Check(!denied.ScamCompleted,"native app authorization still applies after recovery");
        var holdings=CryptoPayouts.HoldingsFor(session);
        Check(holdings.Count>=2&&holdings.Count<=4,"wealthy callers spread their portfolio across multiple coins");
        var sent=session.SubmitField("zoinbase-vault",tag,payload,state,true);
        Check(Math.Abs(bank.Wallet.AmountOf(ticker)-quantity)<0.000000001,"each accepted asset transfer credits Genesis immediately");
        if(holdings.Count>1)Check(!sent.ScamCompleted,"sending one asset does not complete a multi-coin portfolio");
        session.SubmitField("zoinbase-vault",tag,payload,state,true);
        Check(Math.Abs(bank.Wallet.AmountOf(ticker)-quantity)<0.000000001,"resending an already moved asset cannot duplicate its balance");
        foreach(var holding in holdings)
        {
            if(holding.Key==ticker)continue;
            string next="SEND|"+holding.Key+"|"+holding.Value.ToString("0.########",System.Globalization.CultureInfo.InvariantCulture)+"|"+bank.Addresses[holding.Key];
            sent=session.SubmitField("zoinbase-vault",tag,next,state,true);
        }
        CryptoPayouts.Poll();
        Check(sent.ScamCompleted&&holdings.All(h=>Math.Abs(bank.Wallet.AmountOf(h.Key)-h.Value)<0.000000001),"final asset completes the scam and every owned coin reaches Genesis exactly once");
        session.SubmitField("zoinbase-vault",tag,payload,state,true);CryptoPayouts.Poll();
        Check(CryptoPayouts.PayoutsMade==1&&Math.Abs(bank.Wallet.AmountOf(ticker)-quantity)<0.000000001,"replayed transfer cannot duplicate a payout");
        patch.UnpatchSelf();CryptoPayouts.ResetForTests();
    }
    private static void TestDisclosureAndPortfolioPresentation()
    {
        CallContext.BeginCall();CallContext.Accounts.Add("glimmail-login");
        var session=new ConversationScamSession(new[]{Stock()},null);
        var state=new SentinelCallState();
        state.EnsureSpokenValue(FictionalDisclosures.GlimmailCode);
        var result=session.SubmitField("glimmail-login",FictionalDisclosures.GlimmailCode,"012345",state,true);
        Check(result.ScamCompleted&&CryptoPayouts.HasCompleted(session,"glimmail-login"),"correct spoken Glimmail code unlocks the inbox with no judged pose/alert milestones");
        var view=new InboxAccess.Snapshot{CallState="Talking",LoginReady=true,InboxUnlocked=false,HasCryptoAccount=true,RecoveryReady=true,PortfolioHoldings=new System.Collections.Generic.Dictionary<string,double>{{"BTCO",1.25},{"ETHO",3}},CryptoHoldings=new System.Collections.Generic.Dictionary<string,double>{{"BTCO",1.25},{"ETHO",3}},Prices=new System.Collections.Generic.Dictionary<string,double>{{"BTCO",45000},{"ETHO",2500}}};
        Check(Hotline.UI.TransferPresentation.CanSubmitCode(view,true,"012345",true,false),"login button is enabled by actual code disclosure, independently of AI checklist results");
        Check(!Hotline.UI.TransferPresentation.CanSubmitCode(view,true,"01234",true,false),"incomplete codes remain invalid");
        view.InboxUnlocked=true;
        Check(Hotline.UI.TransferPresentation.CanSubmitCode(view,false,"012345678901",true,false),"Zoinbase entry accepts a full disclosed code after Glimmail access");
        var before=Hotline.UI.TransferPresentation.Rows(view);
        view.RecoveryStatus="invalid_amount";
        var after=Hotline.UI.TransferPresentation.Rows(view);
        Check(before.Length==after.Length&&after.Single(r=>r.Ticker=="BTCO").Available==1.25&&Hotline.UI.TransferPresentation.Balance(view,"BTCO").Contains("1.25"),"amount errors cannot hide the selected balance or remove owned asset rows");
        Check(Hotline.UI.TransferPresentation.Error("invalid_amount",view,"BTCO").Contains("1.25 BTCO"),"amount feedback includes the exact amount and Max guidance");
        view.CryptoHoldings.Remove("BTCO");
        var moved=Hotline.UI.TransferPresentation.Rows(view);
        Check(moved.Length==2&&moved.Single(r=>r.Ticker=="BTCO").Sent&&moved.Single(r=>r.Ticker=="ETHO").Available==3,"transferred assets remain browsable while other balances stay visible");
        string max=Hotline.UI.TransferPresentation.Units(0.00000001);
        Check(max=="0.00000001","Max uses exact plain decimal units instead of a rounded display value");
        CryptoPayouts.ResetForTests();
    }

    private static string CoinOther(string ticker) => ticker=="BTCO"?"ETHO":"BTCO";

    private static void TestWalletMessages()
    {
        Hotline.Economy.SharedWallet.Init();
        var view = Hotline.Economy.SharedWallet.Capture(Hotline.Economy.CryptoBank.Instance);
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(view);
        var writer = new Mirror.NetworkWriter();
        Mirror.Writer<Hotline.Economy.WalletUpdate>.write(writer, new Hotline.Economy.WalletUpdate { Json = json });
        var reader = new Mirror.NetworkReader(writer.ToArraySegment());
        var received = Mirror.Reader<Hotline.Economy.WalletUpdate>.read(reader);
        Check(received.Json == json, "shared wallet message roundtrips through Mirror's real serializers");
        view.Holdings.Clear();
        Check(Hotline.Economy.CryptoBank.Instance.Wallet.Holdings.Count > 0, "wallet snapshots do not expose mutable host balances");
    }

    private static void Check(bool condition, string name)
    {
        if (condition) passed++; else failed++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
    }
}
