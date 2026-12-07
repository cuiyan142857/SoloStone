using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using HarmonyLib;
using MiniJSON;
using UnityEngine;

// Run modes in the client's own adventure screen (Dungeon Run first: adventure 414, mode DUNGEON_CRAWL; plugin/Runs holds the
// rules, RunCatalog the shipped definitions). It is an entry of the Modes screen (NativeModesMenu) while run modes are
// enabled. The client's Dungeon Crawl display reads the run from the save data served here.
internal static class NativeRunModes
{
    private static ManualLogSource log;

    // The public build shows run modes once the shipped one is complete against this engine and this client (a boss for
    // every round, loot for every class, both treasure pools); developer and test-hook builds always show them (an
    // incomplete run plays there). Decided once the client's cards have loaded.
    internal static bool Enabled
    {
        get
        {
#if !ENGINE_SOURCE
            return false;
#else
            if (RunCatalog.All.Count == 0) return false;
#if SOLOSTONE_RELEASE
            if (ready == null)
            {
                if (!(DefLoader.Get()?.GetAllEntityDefs()?.Count > 0)) return false;
                RunAdmission admission = EngineFor(Current).Admission;
                ready = admission.IsReady;
                if (!admission.IsReady) log?.LogWarning("RUNMODE " + Current.Id + " hidden, not complete: " + string.Join("; ", admission.Problems()));
            }
            return ready.Value;
#else
            return true;
#endif
#endif
        }
    }
#if ENGINE_SOURCE && SOLOSTONE_RELEASE
    private static bool? ready;
#endif

    // The run mode the Modes screen's entry opens (the first shipped one until there is a chooser).
    internal static RunDefinition Current => RunCatalog.All.FirstOrDefault();

    internal static void Install(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        // The entry borrows the retail Solo Adventures row's look: Dungeon Run was a solo adventure.
        NativeModesMenu.Add(new NativeModesMenu.Entry("ADVENTURE", "Dungeon Run",
            "Pick a class and defeat eight bosses in a row. Grow your deck with loot and treasures after every win.", () => Enabled, Open));
        harmony.Patch(AccessTools.Method(typeof(GameMgr), "FindGameWithHero"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(FindGameWithHero)));
        harmony.Patch(AccessTools.Method(typeof(AbsDeckPickerTrayDisplay), "OnPlayGameButtonReleased"),
            prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(PickerPlayReleased)));
        harmony.Patch(AccessTools.Method(typeof(EndGameScreen), "Show"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(EndScreenShowing)),
            postfix: new HarmonyMethod(typeof(NativeRunModes), nameof(EndScreenShown)));
        // The screen's own continue handler calls ContinueEvents, and so does every reward it shows; both leave the game.
        harmony.Patch(AccessTools.Method(typeof(EndGameScreen), "ContinueEvents"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(EndScreenContinueEvents)));
        foreach (string handler in new[] { "ContinueButtonPress_PrevMode", "ContinueButtonPress_Common" })
            harmony.Patch(AccessTools.Method(typeof(EndGameScreen), handler), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(EndScreenContinue)));
        harmony.Patch(AccessTools.Method(typeof(GameState), nameof(GameState.HasPetEndgame)), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(NoPetEndgame)));
        harmony.Patch(AccessTools.Method(typeof(AdventureConfig), "OnAdventureSceneAwake"), postfix: new HarmonyMethod(typeof(NativeRunModes), nameof(AdventureSceneAwake)));
        harmony.Patch(AccessTools.Method(typeof(AdventureDungeonCrawlDisplay), "OnBackButtonPress"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(DisplayBack)));
        harmony.Patch(AccessTools.Method(typeof(AdventureDungeonCrawlDisplay), "OnNavigateBack"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(NavigateBack)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(AdventureDataDbfRecord), nameof(AdventureDataDbfRecord.DungeonCrawlIsRetireSupported)),
            postfix: new HarmonyMethod(typeof(NativeRunModes), nameof(RetireSupported)));
        harmony.Patch(AccessTools.Method(typeof(AdventureDungeonCrawlDisplay), "OnRetirePopupResponse"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(RetireAnswered)));
        harmony.Patch(AccessTools.Method(typeof(RewardPopups), "ShowRewardsForAdventureUnlocks"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(AdventureUnlocks)));
        harmony.Patch(AccessTools.Method(typeof(RewardUtils), nameof(RewardUtils.ShowReward), new[] {
            typeof(UserAttentionBlocker), typeof(Reward), typeof(bool), typeof(Vector3), typeof(Vector3),
            typeof(AnimationUtil.DelOnShownWithPunch), typeof(object)
        }), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(ScaleRunReward)));
        harmony.Patch(AccessTools.Method(typeof(AdventureDungeonCrawlDisplay), "OnRewardOptionSelected"), postfix: new HarmonyMethod(typeof(NativeRunModes), nameof(RewardChosen)));
    }

    // The display's Back goes to the client's adventure chooser, which offers only Practice (not playable offline). Back
    // returns to the Modes screen the run mode was opened from.
    private static bool DisplayBack()
    {
        if (!InRunMode) return true;
        Trace("display back: modes");
        NativeModesMenu.Open();
        return false;
    }

    // The client's own back (Escape, the controller's back button) goes through the client's navigation, whose handler here
    // stepped back to the chooser on the subscene stack. On the run mode's screen it goes to the Modes screen instead, and
    // answers true, as the client's handler does once it has gone back.
    // Only there: the display is up, it is the adventure scene's current subscene, and its play mat is not changing over.
    // Anywhere else the client's own handler runs as it is (with no display it answers false; on another subscene, Back is
    // that subscene's own), and while the mat changes it keeps its veto: it answers false, and Back does nothing.
    private static bool NavigateBack(ref bool __result)
    {
        if (!InRunMode || AdventureDungeonCrawlDisplay.Get() == null
            || AdventureConfig.Get().CurrentSubScene != Assets.AdventureData.Adventuresubscene.DUNGEON_CRAWL) return true;
        var playMat = AdventureDungeonCrawlDisplay.Get().m_playMat;
        if (playMat != null && playMat.GetPlayMatState() == AdventureDungeonCrawlPlayMat.PlayMatState.TRANSITIONING_FROM_PREV_STATE) return true;
        Trace("navigation back: modes");
        NativeModesMenu.Open();
        __result = true;
        return false;
    }

    // The client always loads the Retire widget and shows it only on the active run screen.
    private static void RetireSupported(AdventureDataDbfRecord __instance, ref bool __result)
    {
        if (__result || !Enabled || Current is not { } definition) return;
        __result = __instance.AdventureId == definition.Client.Adventure && __instance.ModeId == definition.Client.Mode;
    }

    // The screen's Retire, confirmed. The client's own answer leaves the screen first (its Back) and saves after, so a save
    // that is refused would leave the player on the Modes screen with the run still on. A run mode saves first, with the
    // client's own request (answered by Write below), and leaves for the Modes screen only once it is in the save. Refused,
    // the client's own handling shows its failure popup and brings the Retire button back: nothing moved, and Retire can be
    // chosen again. Cancel stays the client's: the button returns.
    private static readonly System.Reflection.MethodInfo RetireRefused = AccessTools.Method(typeof(AdventureDungeonCrawlDisplay), "HandleRetireSuccessOrFail");

    private static bool RetireAnswered(AdventureDungeonCrawlDisplay __instance, AlertPopup.Response response)
    {
        if (!InRunMode || response == AlertPopup.Response.CANCEL) return true;
        bool handled = false;
        void Answered(bool saved)
        {
            if (handled) return;
            handled = true;
            try
            {
                if (saved) { Trace("retire saved: modes"); NativeModesMenu.Open(); }
                // The client's answer to a refused save, unless the screen was left meanwhile.
                else if (__instance != null) RetireRefused.Invoke(__instance, new object[] { false });
            }
            catch (Exception error) { log?.LogError("RUNMODE retire answer not handled: " + error.Message); }
        }
        // The client's own request. False from it: the save was not even taken (a request for the key is pending).
        if (!GameSaveDataManager.Get().SaveSubkey(new GameSaveDataManager.SubkeySaveRequest((GameSaveKeyId)Shown.Client.ServerKey,
                GameSaveKeySubkeyId.DUNGEON_CRAWL_IS_RUN_RETIRED, 1L), Answered)) Answered(false);
        return false;
    }

    // A won run's end sequence hands its last step (the run marked seen, Back enabled) to the client's reward popups for the
    // adventure's unlocks, whose "all shown" never fires offline. A run mode has no such unlocks: with none to show, that
    // step runs at once.
    private static bool AdventureUnlocks(List<AdventureHeroPowerDbfRecord> unlockedHeroPowers, List<AdventureDeckDbfRecord> unlockedDecks,
        List<AdventureLoadoutTreasuresDbfRecord> unlockedLoadoutTreasures, List<AdventureLoadoutTreasuresDbfRecord> upgradedLoadoutTreasures, Action callback)
    {
        if (!InRunMode || unlockedHeroPowers?.Count > 0 || unlockedDecks?.Count > 0 || unlockedLoadoutTreasures?.Count > 0 || upgradedLoadoutTreasures?.Count > 0)
            return true;
        Trace("run end: no adventure unlocks to show");
        callback?.Invoke();
        return false;
    }

    // A chosen bundle or treasure goes into the deck tray card by card (BasePhoneDeckTray.AddCard), which leaves the tray's
    // card count as it was; the client sets the count only when it loads a whole deck. The choice is already saved by now
    // (the client's save request is answered in place), so the count is set from the run: its cards and passive treasures.
    private static readonly System.Reflection.FieldInfo TrayDeck = AccessTools.Field(typeof(AdventureDungeonCrawlDeckTray), "m_deck");
    private static readonly System.Reflection.MethodInfo TrayCountUpdated = AccessTools.Method(typeof(BasePhoneDeckTray), "OnCardCountUpdated");

    private static void RewardChosen(AdventureDungeonCrawlDisplay __instance)
    {
        if (!InRunMode) return;
        try
        {
            RunState run = LocalLadder.Profile?.RunOf(Current);
            var tray = __instance.m_dungeonCrawlDeckTray;
            if (run == null || run.Status != RunStatus.Active || tray == null) return;
            int count = run.Deck.Count + run.Passives.Count;
            var deck = (CollectionDeck)TrayDeck.GetValue(tray);
            TrayCountUpdated.Invoke(tray, new object[] { count, deck?.GetMaxCardCount() ?? count });
            Trace("deck tray count " + count);
        }
        catch (Exception error) { log?.LogWarning("RUNMODE deck tray count not updated: " + error.Message); }
    }

    // A run fight ends on the client's own victory or defeat screen: its banner, then "Click to continue". A click goes back to
    // the run mode's adventure screen, which shows the run as it now stands.
    // Before the screen shows anything, it waits for its rewards, achievements and cache to be ready. None of them load for a
    // run fight (UpdateRewards is skipped), so they are marked ready here; without that
    // the screen waited for good, and only the hitbox listener below answered a click. The player's pet does not frame the
    // screen either: HasPetEndgame turns the end screen towards the pet. We start the pet XP bar after this screen.
    private static void EndScreenShowing(EndGameScreen __instance)
    {
        if (!OwnsMatch) return;
        foreach (string ready in new[] { "m_netCacheReady", "m_achievesReady", "m_rewardsLoaded" })
            AccessTools.Field(typeof(EndGameScreen), ready).SetValue(__instance, true);
        foreach (string none in new[] { "m_shouldShowRankChange", "m_shouldShowRankedCardBackProgress", "m_shouldShowRewardXpGains" })
            AccessTools.Field(typeof(EndGameScreen), none).SetValue(__instance, false);
    }

    private static bool NoPetEndgame(ref bool __result)
    {
        if (!OwnsMatch) return true;
        __result = false;
        return false;
    }

    internal static string FightXpHero => phase == FightPhase.Ended && fightXp is { } xp
        && xp.ClassXpAfter > xp.ClassXpBefore ? xp.Hero : null;

    // The scoop may show before the frame observer settles. Publish only the XP returned by a successful commit.
    internal static bool PresentFightXp()
    {
        if (!TrySettleFight() || !(fightXp is { } xp)) return false;
        try { return NativeUIProbe.PublishHeroXp(xp.Hero, xp.ClassXpBefore, xp.ClassXpAfter); }
        catch (Exception error) { log?.LogWarning("RUNMODE hero XP display: " + error.Message); return false; }
    }

    // A way out even if the client's flow stalls before it registers its own continue handler.
    private static void EndScreenShown(EndGameScreen __instance)
    {
        if (!OwnsMatch || __instance?.m_hitbox == null) return;
        string shownFight = fightId;
        __instance.m_hitbox.AddEventListener(UIEventType.RELEASE, _ => {
            if (fightId == shownFight) EndScreenContinue();
        });
        Trace("fight " + fightId + " end screen shown");
    }

    private static bool EndScreenContinueEvents(ref bool __result)
    {
        if (!OwnsMatch) return true;
        __result = false;
        return EndScreenContinue();
    }

    // The client's continue chain shows what it has to show (the pet's XP among it) and ends by leaving for the client's own
    // previous mode: a run fight answers every way into it here. The hitbox listener above and the screen's own handler both
    // answer one click.
    private static bool EndScreenContinue()
    {
        if (!OwnsMatch) return true;
        if (!SceneMgr.IsInitialized() || !InPetScene(SceneMgr.Get())) return false;
        if (continued == Time.frameCount) return false;
        continued = Time.frameCount;
        if (PetMomentActive)
        {
            NativePetMoment.ContinueRunFight();
            return false;
        }
        if (phase == FightPhase.Staged && fightMatch.Game?.State != SabberStoneCore.Enums.State.COMPLETE) return false;
        if (!TrySettleFight())
        {
            if (++saveRefusals < SaveAttempts) Notice("The fight result could not be saved. Select Continue again to retry.");
            else
            {
                GiveUpFight();
                Notice("The fight result could not be saved, so this fight does not count. Select Continue to go back.");
            }
            return false;
        }
        if (phase != FightPhase.Ended || leaving) return false;
        if (!petMomentAttempted && fightXp is { } xp)
        {
            string presentingFight = fightId;
            petMomentAttempted = true;
            PetMomentActive = true;
            petLastProgress = Time.realtimeSinceStartup;
            if (NativePetMoment.PresentRunFight(fightId, xp, () => {
                if (!PetMomentActive || fightId != presentingFight) return;
                PetMomentActive = false;
                if (SceneMgr.IsInitialized() && InPetScene(SceneMgr.Get())) LeaveEndScreen();
            })) return false;
            PetMomentActive = false;
        }
        LeaveEndScreen();
        return false;
    }

    private static void LeaveEndScreen()
    {
        leaving = true;
        Trace("fight " + fightId + " end screen continued: back to the adventure screen");
        Open();
    }

    private static bool leaving, petMomentAttempted;
    internal static bool PetMomentActive { get; private set; }
    private static float petLastProgress;
    private static int continued = -1, saveRefusals;
    // How often the end screen's continue may find the result unsaved before the fight is given up. The first refusals only
    // ask to try again (a save file can be busy for a moment): a save that refuses the result every time would otherwise hold
    // the player in the finished game for good.
    private const int SaveAttempts = 3;

    // In a run mode's hero picker, Play skips the client's Battle.net login check (offline it opens a reconnect dialog and
    // stops) and does the rest of its own handler: lock the buttons and play.
    private static bool PickerPlayReleased(AbsDeckPickerTrayDisplay __instance)
    {
        if (!InRunMode) return true;
        SetPickerEnabled(__instance, false);
        pickerStarting = __instance;
        try { AccessTools.Method(typeof(AbsDeckPickerTrayDisplay), "PlayGame").Invoke(__instance, null); }
        catch (Exception error) { ReportStartFailure(error); }
        finally { pickerStarting = null; }
        return false;
    }

    private static AbsDeckPickerTrayDisplay pickerStarting;

    private static void SetPickerEnabled(AbsDeckPickerTrayDisplay picker, bool enabled)
    {
        AccessTools.Method(typeof(AbsDeckPickerTrayDisplay), "SetPlayButtonEnabled").Invoke(picker, new object[] { enabled });
        AccessTools.Method(typeof(AbsDeckPickerTrayDisplay), "SetHeroButtonsEnabled").Invoke(picker, new object[] { enabled });
    }

    // Both screens Play was pressed on get their buttons back, as they do after the client's own failed game search. The hero
    // picker's handler locked its buttons here. The Dungeon Crawl screen's Play (every round after the first) disables itself
    // before it asks for the game and waits for the client's find-game event to enable it again; a start refused here raises
    // no such event, so the screen's own re-enable is called for it (its HandleGameStartupFailure).
    private static void ReportStartFailure(Exception error)
    {
        log?.LogError("RUNMODE fight not started: " + error);
        if (pickerStarting != null) SetPickerEnabled(pickerStarting, true);
        var display = AdventureDungeonCrawlDisplay.Get();
        if (display != null) display.EnablePlayButton();
        Notice("The fight could not start. Select Play to try again.");
    }

    private static void Notice(string text, Action dismissed = null)
    {
        var info = new AlertPopup.PopupInfo {
            m_id = "solostone.run.notice", m_headerText = "Dungeon Run", m_text = text, m_responseDisplay = AlertPopup.ResponseDisplay.OK };
        if (dismissed != null) info.m_responseCallback = (response, data) => dismissed();
        DialogManager.Get()?.ShowPopup(info);
    }

    // The run mode the adventure scene has selected (Open and SceneLoaded select the first shipped one), or null.
    private static RunDefinition Shown
    {
        get
        {
            var config = AdventureConfig.Get();
            return config == null ? null : RunCatalog.All.FirstOrDefault(d => (int)config.GetSelectedAdventure() == d.Client.Adventure);
        }
    }

    // The adventure screen is showing a shipped run mode.
    private static bool InRunMode => Enabled && SceneMgr.IsInitialized() && SceneMgr.Get().GetMode() == SceneMgr.Mode.ADVENTURE && Shown != null;

    // ---- Boss fights ----
    // Staged: the fight is under way. Settling: its game is over and its result is not in the run yet. Ended: nothing waits on
    // the fight any more (its result is saved, or the fight is given up) until the player leaves its game scene.
    private enum FightPhase { None, Staged, Settling, Ended }
    private static FightPhase phase;
    private static string fightId;
    private static RunEngine fightEngine;
    private static NativeMatch fightMatch;
    private static RunFightXp? fightXp;
    // The marker of a fight that did not settle, still on the save because its rollback was refused. Null once it is saved.
    private static (RunDefinition Definition, string Id)? failedStart;

    // A run fight owns the current match from staging until the player has left its game scene.
    internal static bool OwnsMatch => phase != FightPhase.None;

    // Rolls back the marker of a fight that did not settle, as soon as the save takes it. On the save, that marker refuses
    // every ladder, Arena and run start, as a fight still under way would, until a relaunch clears it: so every match start
    // and every scene change asks here first. True when no marker waits.
    internal static bool FlushFailedStart()
    {
        if (failedStart is { } failed && ClearMarker(failed.Definition, failed.Id)) failedStart = null;
        return failedStart == null;
    }

    // Content is admitted against the engine and the client together: a card plays only if both know it.
    private static RunEngine EngineFor(RunDefinition definition)
    {
        bool Labelled(string id) => ClientBridge.ClientKnowsCard(id);
        bool Playable(string id)
        {
            try { return SabberStoneCore.Model.Cards.FromId(id).Implemented && Labelled(id); }
            catch (KeyNotFoundException) { return false; }
        }
#if SOLOSTONE_RELEASE
        const bool developer = false;
#else
        const bool developer = true;
#endif
        return new RunEngine(RunAdmission.Evaluate(definition, Playable, Labelled, RunClassCards.ClassCards), allowIncomplete: developer, report: message => log?.LogWarning(message));
    }

    // The client's Dungeon Run play button (and every later adventure's) asks the server for a game with the chosen hero on
    // the adventure's mission. A run mode's mission is played here: the run starts (or continues), its fight is marked
    // under way and staged as an encounter. Any other game goes on to the client's own code.
    private static bool FindGameWithHero(int missionId, int heroCardDbId)
    {
        RunDefinition definition = Enabled ? RunCatalog.ForScenario(missionId) : null;
        if (definition == null) return true;
        try { StartFight(definition, heroCardDbId); }
        catch (Exception error) { ReportStartFailure(error); }
        return false;
    }

    // The seed reserved for the next new run of each mode, so the Round 1 boss previewed on the "Choose" screen is the exact
    // opponent faced once a class is picked and Play is pressed.
    private static readonly Dictionary<string, long> pendingSeeds = new Dictionary<string, long>(StringComparer.Ordinal);

    private static long PendingSeed(RunDefinition definition)
    {
        if (!pendingSeeds.TryGetValue(definition.Id, out long seed))
        {
            seed = BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0) & 0x7fffffff;
            pendingSeeds[definition.Id] = seed;
        }
        return seed;
    }

    private static void StartFight(RunDefinition definition, int heroCardDbId)
    {
        LocalProfile profile = LocalLadder.Profile ?? throw new InvalidOperationException("No save is loaded.");
        if (OwnsMatch) throw new InvalidOperationException("A run fight is already staged.");
        // The marker of a fight that did not settle goes off the save before another is set on it.
        if (!FlushFailedStart()) throw new InvalidOperationException("The last fight is still marked on the save.");
        RunEngine engine = EngineFor(definition);
        RunState run = profile.RunOf(definition);
        if (run == null || run.Status != RunStatus.Active)
        {
            // A new run with the class of the hero picked in the client (its base hero plays; skins stay cosmetic). The class
            // picker shows each class's favourite hero, so a skin's card can arrive, and the engine's card data lacks most skins.
            var hero = SabberStoneCore.Model.Cards.FromAssetId(heroCardDbId) ?? SkinClassHero(heroCardDbId)
                ?? throw new ArgumentException("Unknown hero " + heroCardDbId);
            string cls = hero.Class.ToString();
            string baseHero = SabberStoneCore.Model.Cards.HeroCard(hero.Class).Id;
            long seed = PendingSeed(definition);
            run = profile.StartRun(engine, cls, baseHero, seed);
            pendingSeeds.Remove(definition.Id);
            Trace("run started " + definition.Id + " class=" + cls + " hero=" + baseHero + " seed=" + run.Seed);
        }
        LocalRunFight fight = profile.BeginRunFight(engine);
        try
        {
            EncounterSpec encounter = fight.Encounter.ToSpec(definition);
            Trace("fight " + fight.Id + " round=" + fight.Encounter.Round + " boss=" + fight.Encounter.Boss.Id + " health=" + fight.Encounter.PlayerHealth
                + " deck=" + encounter.PlayerDeck.Count + " passives=" + (encounter.PlayerLoadout?.Count ?? 0));
            NativeMatch prepared = ClientBridge.PrepareRunMatch(encounter, Environment.TickCount & 0x7fffffff);
            DebugScenario scenario = null;
#if !SOLOSTONE_RELEASE
            scenario = DebugScenario.Read(null, message => log?.LogWarning(message), ClientBridge.ClientKnowsCard, DebugScenario.RunId, NativeTestControl.DiagnosticsEnabled);
#endif
            fightId = fight.Id;
            fightEngine = engine;
            fightMatch = prepared;
            phase = FightPhase.Staged;
            ClientBridge.StartRunMatch(prepared, "run:" + fight.Id, scenario);
        }
        catch
        {
            phase = FightPhase.None;
            fightId = null;
            fightEngine = null;
            fightMatch = null;
            failedStart = (definition, fight.Id);
            FlushFailedStart();
            throw;
        }
    }

    // Rolls back the marker of a fight that will not settle. False when the save refused even that: the marker then stays
    // noted (failedStart) until FlushFailedStart saves its rollback.
    private static bool ClearMarker(RunDefinition definition, string id)
    {
        try { LocalLadder.Profile.CancelRunFight(definition, id); return true; }
        catch (Exception error) { log?.LogError("RUNMODE fight marker not cleared: " + error.Message); return false; }
    }

    // The class hero of a hero skin's card (as a new deck maps it), or null for any other card.
    private static SabberStoneCore.Model.Card SkinClassHero(int heroCardDbId)
    {
        string skin;
        try { skin = heroCardDbId > 0 ? GameUtils.TranslateDbIdToCardId(heroCardDbId, false) : null; }
        catch (Exception) { return null; }
        string classHero = skin == null ? null : NativeUIProjection.CreateRequestHero(skin, LocalShop.Default.HeroSkinClass);
        if (classHero == null) return null;
        Trace("run hero skin " + skin + " plays as " + classHero);
        return SabberStoneCore.Model.Cards.FromId(classHero);
    }

    // ClientBridge.Update, every frame: a finished fight settles into its run once (Won, Lost, or a tie).
    internal static void Observe(NativeMatch match)
    {
        if (phase == FightPhase.Staged && ReferenceEquals(match, fightMatch)) TrySettleFight();
    }

    private static bool TrySettleFight()
    {
        if (phase == FightPhase.Ended) return true;
        var match = fightMatch;
        if (match?.Game?.State != SabberStoneCore.Enums.State.COMPLETE) return false;
        if (phase == FightPhase.Staged)
        {
            phase = FightPhase.Settling;
            saveRefusals = 0;
        }
        LocalProfile profile = LocalLadder.Profile;
        RunFightResult result;
        RunState run;
        try
        {
            var outcome = MatchOutcome.From(match.Game, match.HumanConceded);
            result = outcome.Result == "Won" ? RunFightResult.Won : outcome.Result == "Lost" ? RunFightResult.Lost : RunFightResult.Tied;
            // Cards the fight added to the run deck ("Add it to your Dungeon Deck"); engine builds only (ENGINE_SOURCE).
            IReadOnlyList<string> additions = null;
#if ENGINE_SOURCE
            additions = SabberStoneCore.Actions.RunDeckRules.Of(match.Game.Player1);
#endif
            run = profile.ResolveRunFight(fightEngine, fightId, result, out RunFightXp xp, additions,
                conceded: outcome.Conceded, debugFight: match.DebugScenario != null || match.NpcConcededForTest);
            fightXp = xp;
        }
        catch (Exception error)
        {
            log?.LogError("RUNMODE fight result not saved: " + error);
            return false;
        }
        phase = FightPhase.Ended;
        if (run.Status != RunStatus.Active && run.BossesDefeated > 0) NativeCrafting.RefreshProfileDust(profile);
        Trace("fight " + fightId + " " + result + " -> run " + run.Status + " round=" + run.Round + " next=" + (run.NextBoss ?? "-")
            + " offer=" + (run.Offer?.Kind.ToString() ?? "-"));
        // The ladder's screen state follows every staged match; a run fight releases it here (it has no ladder receipt).
        LocalLadder.RewardPresentationComplete();
        return true;
    }

    // The save refused the fight's result at every attempt. The player is not held in the finished game for it: the fight is
    // given up. It counts for nothing and the same boss is fought again, as after a game that closed mid-fight; the run stands
    // as it was, and only the fight's marker rolls back (as soon as the save takes that: FlushFailedStart).
    private static void GiveUpFight()
    {
        Trace("fight " + fightId + " given up: its result was never saved");
        phase = FightPhase.Ended;
        failedStart = (fightEngine.Definition, fightId);
        FlushFailedStart();
        // As after a saved result: the ladder's screen state followed the staged fight.
        LocalLadder.RewardPresentationComplete();
    }

    // The adventure scene's subscene, each time the client changes it. The change to the run mode's screen is asked for, not
    // done: a line that logged it when it was asked for read as if the scene had stayed on the chooser.
    private static Assets.AdventureData.Adventuresubscene? subsceneSeen;
    private static void TraceSubscene()
    {
        var config = AdventureConfig.Get();
        if (config == null || config.CurrentSubScene == subsceneSeen) return;
        subsceneSeen = config.CurrentSubScene;
        if (InRunMode) Trace("adventure subscene " + subsceneSeen);
    }

    // NativeUIProbe.Update: once the fight's game scene is gone, the fight no longer owns anything. A scene left while the
    // result is still unsaved saves it one last time; a save that refuses it again does not keep the fight owned, and with it
    // every navigation, for the rest of the session (the fight is given up).
    internal static void Update()
    {
        PresentWaitingRunRewards();
        TraceSubscene();
        var scene = SceneMgr.IsInitialized() ? SceneMgr.Get() : null;
        if (scene == null || scene.GetMode() == SceneMgr.Mode.GAMEPLAY || scene.IsTransitioning()) return;
        if (phase == FightPhase.Settling && !TrySettleFight()) GiveUpFight();
        if (phase != FightPhase.Ended) return;
        Trace("fight " + fightId + " left its game scene for " + scene.GetMode());
        phase = FightPhase.None; fightId = null; fightEngine = null; fightMatch = null; leaving = false;
        petMomentAttempted = false;
        var xp = fightXp;
        fightXp = null;
        if (!(xp is { } settled)) return;
        bool heroChanged = settled.ClassXpAfter > settled.ClassXpBefore;
        bool petChanged = settled.PetXpAfter > settled.PetXpBefore;
        if (!heroChanged && !petChanged) return;
        try { NativeUIProbe.PublishProfileHeroLevels(); }
        catch (Exception error) { log?.LogWarning("RUNMODE hero levels refresh: " + error.Message); }
        if (petChanged) NativeUIProbe.PendingSilentPets = true;
        try { NativeUIProbe.RefreshCoreProgression(); }
        catch (Exception error) { log?.LogWarning("RUNMODE collection refresh: " + error.Message); }
    }

    private static bool InPetScene(SceneMgr scene) => scene != null
        && scene.GetMode() == SceneMgr.Mode.GAMEPLAY && !scene.IsTransitionNowOrPending();

    internal static void UpdatePetMoment()
    {
        if (!PetMomentActive) return;
        bool inScene = SceneMgr.IsInitialized() && InPetScene(SceneMgr.Get());
        if (inScene && NativePetMoment.RunFightAwaitingPlayer) petLastProgress = Time.realtimeSinceStartup;
        if (inScene && Time.realtimeSinceStartup - petLastProgress < LocalResultsFlow.PetStallSeconds) return;
        PetMomentActive = false;
        NativePetMoment.RetireRunFight();
        if (!inScene) return;
        log?.LogWarning("RUNMODE pet XP presentation stalled; continuing to adventure");
        LeaveEndScreen();
    }

    internal static void Open()
    {
        RunDefinition definition = Current;
        if (definition == null) return;
        AdventureConfig.Get().SetSelectedAdventureMode((AdventureDbId)definition.Client.Adventure, (AdventureModeDbId)definition.Client.Mode);
        log?.LogInfo("RUNMODE open " + definition.Id + " adventure=" + definition.Client.Adventure + " mode=" + definition.Client.Mode);
        openPending = true;
        NativeUIProbe.Navigate(SceneMgr.Mode.ADVENTURE);
    }

    // Set from Open until the adventure scene has loaded: the scene being loaded is the run mode's.
    private static bool openPending;

    // The adventure scene, waking up, restores the last adventure from the options and falls back to Practice for one the
    // account does not own; coming back from a run fight it then waits for Practice's save data forever. While a run mode is
    // being opened, its own adventure is selected right after, and the scene starts on the run mode's own screen, without
    // loading the chooser first.
    // It gets there the way the client leaves its chooser for a mode's screen (ChangeSubScene), so the chooser lies under the
    // run mode's screen on the subscene back stack, and that stack is never empty while the screen is up. The client's
    // game-started handler reads the stack's top without counting (RemoveSubSceneIfOnTopOfStack: an empty stack throws) before
    // it asks for the game. Resetting the scene straight onto the screen (ResetSubScene) empties the stack, and the fight of a
    // resumed run, which starts from this screen with no hero picker in between, would never start.
    // Left to the client, the first open of a session loads the adventure chooser (the subscene a new AdventureConfig starts
    // on) and is moved on only once the chooser is up (SceneLoaded, below).
    private static void AdventureSceneAwake(AdventureConfig __instance)
    {
        if (!Enabled || !openPending || Current == null) return;
        __instance.SetSelectedAdventureMode((AdventureDbId)Current.Client.Adventure, (AdventureModeDbId)Current.Client.Mode);
        __instance.ResetSubScene();
        __instance.ChangeSubScene(Assets.AdventureData.Adventuresubscene.DUNGEON_CRAWL);
        Trace("adventure scene awake: selected " + Current.Id);
    }

    // A way into the adventure scene that did not go through Open (one of the client's own) opens on the chooser or on the
    // subscene it was left on: the run mode's adventure is selected again and its screen asked for. The client changes over
    // once the adventure's save data is answered; the change itself is traced as it happens (TraceSubscene).
    internal static void SceneLoaded()
    {
        if (!Enabled || Current == null) return;
        var config = AdventureConfig.Get();
        Trace("adventure scene loaded: selected=" + config.GetSelectedAdventure() + "/" + config.GetSelectedMode() + " subscene=" + config.CurrentSubScene);
        // The scene restores the last adventure the player chose on load; select the run mode's again.
        openPending = false;
        if (config.GetSelectedAdventure() != (AdventureDbId)Current.Client.Adventure || config.GetSelectedMode() != (AdventureModeDbId)Current.Client.Mode)
            config.SetSelectedAdventureMode((AdventureDbId)Current.Client.Adventure, (AdventureModeDbId)Current.Client.Mode);
        if (config.CurrentSubScene != Assets.AdventureData.Adventuresubscene.DUNGEON_CRAWL) config.ChangeSubSceneToSelectedAdventure();
        // A card back or run reward still unshown (the game closed before) shows now, unless a run-end sequence is about
        // to show it. A retired run has no run-end sequence (the client skips its end screen for one and never writes
        // RunEndSeen), so it queues here like an already-seen run.
        RunState run = LocalLadder.Profile?.RunOf(Current);
        if (run == null || run.Status == RunStatus.Active || run.Status == RunStatus.Retired || run.RunEndSeen) QueueRunRewards(Current);
    }

    // ---- Rewards ----
    // A run's end-of-run rewards (#27: gold, dust, packs) and the mode's card backs (Dungeon Run: Candle King) show in the
    // client's own reward display; the grants themselves were committed with the run's end (LocalProfileRuns). They wait
    // until the adventure screen is settled and the run-end banner ("Dungeon cleared with ...") is closed, then show
    // together in one batch: the currencies and packs first, the card backs behind them, so neither can overlap or drop
    // the other. Dismissed, they count as shown — and only then: closing the game with the popup up re-presents the same
    // receipts next launch, never re-granting them. Retire can also show on the Modes screen it returns to.
    private static (RunDefinition Definition, bool AfterRetire)? rewardsWaiting;
    private static RunRewardPresentation presentingRewards;

    // Adventure and Modes use large scene defaults. Scale both native animation targets for our item
    // so the run reward keeps the same punch, positioning and click flow at a smaller size on any layout.
    private static void ScaleRunReward(Reward __1, ref Vector3 __3, ref Vector3 __4)
    {
        if (presentingRewards?.OwnsDungeonReward(__1) != true) return;
        float runRewardScale = LocalRewardPresentation.RunRewardScale(__4.x, __4.y, __4.z);
        __3 *= runRewardScale;
        __4 *= runRewardScale;
    }

    private static void QueueRunRewards(RunDefinition definition, bool afterRetire = false)
    {
        if (definition != null) rewardsWaiting = (definition, afterRetire);
    }

    private static void PresentWaitingRunRewards()
    {
        if (presentingRewards != null)
        {
            presentingRewards.Update();
            return;
        }
        if (!(rewardsWaiting is { } waiting) || !NativeUIProbe.SceneSettled) return;
        var mode = SceneMgr.Get().GetMode();
        if (mode != SceneMgr.Mode.ADVENTURE && !(waiting.AfterRetire && mode == SceneMgr.Mode.GAME_MODE)) return;
        var popups = PopupDisplayManager.Get();
        if (popups?.RewardPopups == null || popups.IsShowing || RewardBoxesDisplay.Get() != null
            || BannerManager.Get()?.IsShowing == true || DialogManager.Get()?.ShowingDialog() == true) return;
        RunDefinition definition = waiting.Definition;
        rewardsWaiting = null;
        LocalProfile profile = LocalLadder.Profile;
        if (profile == null) return;
        var receipts = profile.UnshownRunRewards(definition);
        var backs = profile.UnshownRunCardBacks(definition).Where(id => GameDbf.CardBack?.GetRecord(id) != null).ToList();
        var receiptIds = receipts.Select(receipt => receipt.Id).ToList();
        int gold = receipts.Sum(receipt => receipt.Gold), dust = receipts.Sum(receipt => receipt.Dust);
        var items = new List<RewardData>();
        if (gold > 0) items.Add(new GoldRewardData(gold));
        if (dust > 0) items.Add(new ArcaneDustRewardData(dust));
        foreach (var packs in receipts.SelectMany(receipt => receipt.PackTypes).GroupBy(type => type, StringComparer.Ordinal))
            items.Add(new BoosterPackRewardData(BoosterId(packs.Key), packs.Count()));
        items.AddRange(backs.Select(id => (RewardData)new CardBackRewardData(id)));
        if (items.Count == 0)
        {
            // Nothing this client can display (pack art and card back records all missing): keep the receipts' own
            // bookkeeping moving so they are not retried forever, but never clear backs that were not shown.
            if (receipts.Count > 0) try { profile.MarkRunRewardsShown(definition, receiptIds); }
                catch (Exception error) { log?.LogError("RUNMODE run rewards not marked shown: " + error.Message); }
            return;
        }
        string summary = Summary(gold, dust, receipts.Sum(receipt => receipt.PackTypes.Count), backs);
        presentingRewards = new RunRewardPresentation(waiting, items, receiptIds, backs, summary);
        presentingRewards.LoadNext();
    }

    // LoadAndDisplayRewards gives callers only a final dismissal callback. Use the same native item UI with an explicit
    // load callback so the watchdog runs only while the current prefab is loading, including between items.
    private sealed class RunRewardPresentation
    {
        private const float LoadTimeoutSeconds = 60f;
        private readonly (RunDefinition Definition, bool AfterRetire) request;
        private readonly List<RewardData> items;
        private readonly List<string> receiptIds;
        private readonly List<int> backs;
        private readonly string summary;
        private readonly PegasusScene scene = SceneMgr.Get().GetScene();
        private Reward reward;
        private int next;
        private float loadStarted;

        internal RunRewardPresentation((RunDefinition Definition, bool AfterRetire) request, List<RewardData> items,
            List<string> receiptIds, List<int> backs, string summary)
        {
            this.request = request;
            this.items = items;
            this.receiptIds = receiptIds;
            this.backs = backs;
            this.summary = summary;
        }

        private bool InScene => NativeUIProbe.SceneSettled && SceneMgr.Get().GetScene() == scene;

        internal bool OwnsDungeonReward(Reward candidate) =>
            request.Definition.Id == "loot" && candidate != null && ReferenceEquals(reward, candidate);

        internal void Update()
        {
            if (!InScene || (reward is { } && reward == null))
            {
                presentingRewards = null;
                ReleaseReward();
                if (rewardsWaiting == null) rewardsWaiting = request;
            }
            else if (reward is null && Time.realtimeSinceStartup - loadStarted > LoadTimeoutSeconds)
                FallBack("reward asset did not load within " + (int)LoadTimeoutSeconds + " s");
        }

        internal void LoadNext()
        {
            loadStarted = Time.realtimeSinceStartup;
            try { items[next++].LoadRewardObject(Loaded); }
            catch (Exception error) { FallBack(error.ToString()); }
        }

        private void Loaded(Reward loaded, object _)
        {
            if (loaded == null) return;
            if (presentingRewards != this || !InScene)
            {
                UnityEngine.Object.Destroy(loaded.gameObject);
                return;
            }
            reward = loaded;
            try
            {
                if (!PopupDisplayManager.Get().RewardPopups.DisplayRewardObject(reward, OnShown))
                {
                    FallBack("native reward display refused the item");
                    return;
                }
                reward.ScreenEffectsHandle.StartEffect(ScreenEffectParameters.BlurVignetteDesaturatePerspective);
                Trace("run reward shown: " + next + "/" + items.Count + " (" + summary + ")");
            }
            catch (Exception error) { FallBack(error.ToString()); }
        }

        private void OnShown(object _)
        {
            if (presentingRewards != this || reward == null || !InScene) return;
            reward.RegisterClickListener(Dismiss);
            reward.EnableClickCatcher(true);
        }

        private void Dismiss(Reward clicked, object _)
        {
            clicked.RemoveClickListener(Dismiss);
            clicked.EnableClickCatcher(false);
            clicked.RegisterHideListener(OnHidden, null);
            clicked.Hide(animate: true);
        }

        private void OnHidden(object _)
        {
            if (presentingRewards != this || !InScene) return;
            ReleaseReward();
            if (next < items.Count) LoadNext();
            else
            {
                presentingRewards = null;
                Trace("run rewards dismissed");
                RunPresented(request.Definition, receiptIds, backs);
            }
        }

        private void ReleaseReward()
        {
            if (reward != null)
            {
                reward.ScreenEffectsHandle.StopEffect();
                UnityEngine.Object.Destroy(reward.gameObject);
            }
            reward = null;
        }

        private void FallBack(string reason)
        {
            presentingRewards = null;
            ReleaseReward();
            log?.LogWarning("RUNMODE run rewards not presented: " + reason + "; falling back to a notice");
            FallbackNotice(request.Definition, receiptIds, backs, summary);
        }
    }

    // A finished presentation — the display's own callback, or the dismissal of the notice a stalled or failed one fell
    // back to — acknowledges exactly the receipts and card backs of its batch: one added while a popup was up (another run
    // ended) stays unshown for its own presentation. Presentation bookkeeping only; nothing is granted again.
    private static void RunPresented(RunDefinition definition, List<string> receiptIds, List<int> backs)
    {
        LocalProfile profile = LocalLadder.Profile;
        if (definition == null || profile == null) return;
        try
        {
            if (receiptIds != null && receiptIds.Count > 0) profile.MarkRunRewardsShown(definition, receiptIds);
            if (backs != null && backs.Count > 0) profile.MarkRunCardBacksShown(definition, backs);
        }
        catch (Exception error) { log?.LogError("RUNMODE run rewards not marked shown: " + error.Message); }
    }

    // The fallback for a batch the client's display never showed (a load that stalled, or one that threw): a plain notice
    // says what the run already credited, and the batch counts as shown only when the player closes it — until then it is
    // still owed, exactly like a popup still on screen. If even the notice cannot show, the receipts stay unshown and are
    // re-presented the next time the scene settles.
    private static void FallbackNotice(RunDefinition definition, List<string> receiptIds, List<int> backs, string summary) =>
        Notice("The run's rewards were already added to your profile: " + summary + ".",
            () => RunPresented(definition, receiptIds, backs));

    // What the fallback notice says the batch credited.
    private static string Summary(int gold, int dust, int packs, List<int> backs)
    {
        var parts = new List<string>();
        if (gold > 0) parts.Add(gold + " Gold");
        if (dust > 0) parts.Add(dust + " Arcane Dust");
        if (packs > 0) parts.Add(packs + (packs == 1 ? " card pack" : " card packs"));
        if (backs.Count > 0) parts.Add(backs.Count == 1 ? "card back " + backs[0] : "card backs " + string.Join(",", backs));
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    // A pack type's native booster id with the same safety as the match reward boxes (LocalRewardSafety): a booster whose
    // art this client cannot show falls back to the Classic booster rather than breaking the reward display.
    private static int BoosterId(string packType) => LocalRewardSafety.BoosterId(LocalEconomy.RollRewardVersion, packType,
        FairPackRules.NativeBoosterId, NativeRewardUI.BoosterActorAvailable);

    // ---- Save data ----
    // The save keys a shipped run mode owns (Dungeon Run: server 24, client 42).
    internal static bool OwnsKey(GameSaveKeyId key) => Enabled && DefinitionFor(key) != null;

    // Returning from a run fight, the adventure scene briefly has its default adventure (Practice) selected and asks for that
    // adventure's save key, which is none (0). Answered empty; nothing to serve.
    internal static bool IgnoresKey(GameSaveKeyId key) => Enabled && (int)key == 0;

    private static RunDefinition DefinitionFor(GameSaveKeyId key) =>
        RunCatalog.All.FirstOrDefault(definition => definition.Client.ServerKey == (int)key || definition.Client.ClientKey == (int)key);

    private static int Dbf(string id) => SabberStoneCore.Model.Cards.FromId(id).AssetId;
    private static int ClassId(string cls) => (int)Enum.Parse(typeof(SabberStoneCore.Enums.CardClass), cls);
    private static int Health(string id) => SabberStoneCore.Model.Cards.FromId(id)[SabberStoneCore.Enums.GameTag.HEALTH];

    // Puts the run mode's values for this key into the client's save-data cache: the server key gets the run as the Dungeon
    // Crawl display reads it (RunSaveData), the client key the flags the client wrote before (voice lines, tutorials).
    internal static void Serve(GameSaveKeyId key, Action<PegasusShared.GameSaveDataUpdate> apply)
    {
        RunDefinition definition = DefinitionFor(key);
        LocalProfile profile = LocalLadder.Profile;
        if (definition == null || profile == null) return;
        IEnumerable<KeyValuePair<int, long[]>> values;
        if ((int)key == definition.Client.ServerKey)
        {
            RunEngine engine = EngineFor(definition);
            RunState run = profile.RunOf(definition);
            bool idle = run == null || run.Status == RunStatus.Retired || (run.Status != RunStatus.Active && run.RunEndSeen);
            string preview = idle ? engine.PreviewFirstBoss(PendingSeed(definition)) : null;
            int health = run == null ? 0 : engine.FightStartHealth(run);
            var wins = profile.RunWins(definition).Select(w => new RunClassWinCount { Class = w.Class, Bosses = w.Bosses, Runs = w.Runs });
            values = RunSaveData.Project(definition, run, wins, health, Dbf, ClassId, Health, preview);
            Trace("serve " + key + ": run=" + (run == null ? "none" : run.Status + " round " + run.Round + " next " + (run.NextBoss ?? "-")
                + " offer " + (run.Offer?.Kind.ToString() ?? "-")) + (preview == null ? "" : " preview=" + preview));
        }
        else values = profile.RunClientFlags(definition).Select(f => new KeyValuePair<int, long[]>(f.Subkey, f.Values.ToArray()));
        apply(new PegasusShared.GameSaveDataUpdate { Tuple = new List<PegasusShared.GameSaveKey> { new PegasusShared.GameSaveKey { Id = (long)key } } });
        foreach (var value in values)
            apply(new PegasusShared.GameSaveDataUpdate {
                Tuple = new List<PegasusShared.GameSaveKey> { new PegasusShared.GameSaveKey { Id = (long)key }, new PegasusShared.GameSaveKey { Id = value.Key } },
                Value = new PegasusShared.GameSaveDataValue { IntValue = value.Value.ToList() },
            });
    }

    // A value the client wrote to the run mode's keys: a choice, the run-end screen seen, or retire (server key) becomes a run
    // operation; anything on the client key is kept for the next launch. Throws when the save refuses it.
    internal static void Write(GameSaveDataManager.SubkeySaveRequest request)
    {
        RunDefinition definition = DefinitionFor(request.Key);
        LocalProfile profile = LocalLadder.Profile;
        if (definition == null || profile == null) return;
        long[] values = request.Long_Values ?? new long[0];
        if ((int)request.Key == definition.Client.ClientKey)
        {
            profile.SetRunClientFlag(definition, (int)request.Subkey, values);
            return;
        }
        RunWrite write = RunSaveData.Interpret((int)request.Subkey, values);
        Trace("write " + request.Subkey + "=" + string.Join(",", values) + " -> " + write.Kind + (write.Kind == RunWriteKind.ChooseLoot || write.Kind == RunWriteKind.ChooseTreasure ? " " + write.Index : ""));
        // The marker of a fight that did not settle refuses every change of the run: it goes off first, once the save takes it.
        FlushFailedStart();
        RunEngine engine = EngineFor(definition);
        RunState run = profile.RunOf(definition);
        switch (write.Kind)
        {
            case RunWriteKind.ChooseLoot:
            case RunWriteKind.ChooseTreasure:
                bool loot = write.Kind == RunWriteKind.ChooseLoot;
                // A choice for the offer the client showed: loot for a loot offer, a treasure for a treasure offer.
                // The client always shows three slots; with fewer options a slot is an empty crate, and choosing it does nothing.
                if (run?.Offer != null && (run.Offer.Kind == RunRewardKind.Loot) == loot && write.Index >= 0 && write.Index < run.Offer.Options.Count)
                    profile.ChooseRunReward(engine, write.Index);
                break;
            case RunWriteKind.RunEndSeen:
                if (run != null && run.Status != RunStatus.Active && !run.RunEndSeen) profile.MarkRunEndSeen(engine);
                // The client writes this at the end of its run-end sequence (the banner may still be up; the rewards wait).
                QueueRunRewards(definition);
                break;
            case RunWriteKind.Retire:
                // The client skips its run-end screen for a retired run and never writes RunEndSeen, so the reward cannot
                // wait on that marker: it queues the moment the retire itself is saved.
                if (run != null && run.Status == RunStatus.Active)
                {
                    RunState retired = profile.RetireRun(engine);
                    if (retired.BossesDefeated > 0) NativeCrafting.RefreshProfileDust(profile);
                    QueueRunRewards(definition, afterRetire: true);
                }
                break;
        }
    }

    // Write for the client's save requests: false when the save refused the write (logged). The client is then told its save
    // failed, as it is of a server's refusal: its screen stays as it was and it can write again. A busy save or a marker that
    // is still on is no gap in what the plugin serves, so it does not block the native UI.
    internal static bool TryWrite(GameSaveDataManager.SubkeySaveRequest request)
    {
        try { Write(request); return true; }
        catch (Exception error) { log?.LogError("RUNMODE write " + request.Subkey + " not saved: " + error.Message); return false; }
    }

    internal static void Trace(string message) => log?.LogInfo("RUNMODE " + message);

    // ---- Test tools ----
    // The run as a tester reads it (test control's state, hook builds): status, Health of the next fight, next boss, the
    // pending offer and the deck, with card names. Null without a run mode or a save.
    private static RunEngine testEngine;
    internal static JsonNode TestView()
    {
        RunDefinition definition = Current;
        LocalProfile profile = LocalLadder.Profile;
        if (!Enabled || definition == null || profile == null) return null;
        string Name(string id)
        {
            try { return SabberStoneCore.Model.Cards.FromId(id).Name; }
            catch (KeyNotFoundException) { return id; }
        }
        JsonList Names(IEnumerable<string> ids) { var list = new JsonList(); foreach (string id in ids) list.Add(Name(id)); return list; }
        var node = new JsonNode { { "mode", definition.Id } };
        RunState run = profile.RunOf(definition);
        if (run == null) { node["status"] = "none"; return node; }
        if (testEngine == null || testEngine.Definition != definition) testEngine = EngineFor(definition);
        node["status"] = run.Status.ToString();
        node["class"] = run.Class;
        node["round"] = run.Round;
        node["bossesDefeated"] = run.BossesDefeated;
        node["health"] = testEngine.FightStartHealth(run);
        node["nextBoss"] = run.NextBoss == null ? null : Name(definition.Boss(run.NextBoss).Hero) + " (" + run.NextBoss + ")";
        node["lostTo"] = run.LostTo;
        node["runEndSeen"] = run.RunEndSeen;
        node["deckCount"] = run.Deck.Count;
        node["deck"] = Names(run.Deck);
        node["passives"] = Names(run.Passives);
        if (run.Offer != null)
        {
            var options = new JsonList();
            foreach (RunOption option in run.Offer.Options)
                options.Add(new JsonNode { { "title", option.Title == null ? null : Name(option.Title) }, { "cards", Names(option.Cards) } });
            node["offer"] = new JsonNode { { "kind", run.Offer.Kind.ToString() }, { "options", options } };
        }
        return node;
    }
}
