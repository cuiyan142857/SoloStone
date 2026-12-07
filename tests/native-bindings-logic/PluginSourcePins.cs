using System.Text.RegularExpressions;

// Plugin source-text pins: what plugin/*.cs must (or must not) contain. They read source files only, so they need no client.
internal static class PluginSourcePins
{
    // The source a release build (SOLOSTONE_RELEASE defined) compiles: #if !SOLOSTONE_RELEASE blocks (and #if SOLOSTONE_RELEASE
    // #else branches) dropped; any other condition is kept whole, so the check errs toward finding lab code.
    internal static string ReleaseSource(string source)
    {
        var kept = new List<string>(); var stack = new Stack<(bool known, bool active)>(); bool on = true;
        foreach (string raw in source.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("#if ", StringComparison.Ordinal))
            {
                string condition = line.Substring(4).Trim();
                bool known = condition == "SOLOSTONE_RELEASE" || condition == "!SOLOSTONE_RELEASE";
                bool active = !known || condition == "SOLOSTONE_RELEASE";
                stack.Push((known, on)); on = on && active; continue;
            }
            // #elif: its condition is not evaluated; inside a SOLOSTONE_RELEASE test it is kept (errs toward finding lab code).
            if (line.StartsWith("#elif", StringComparison.Ordinal) && stack.Count > 0)
            { var top = stack.Peek(); if (top.known) on = top.active; continue; }
            if (line.StartsWith("#else", StringComparison.Ordinal) && stack.Count > 0)
            { var top = stack.Peek(); if (top.known) on = top.active && !on; continue; }
            if (line.StartsWith("#endif", StringComparison.Ordinal) && stack.Count > 0) { on = stack.Pop().active; continue; }
            if (on) kept.Add(raw.TrimEnd('\r'));
        }
        return string.Join("\n", kept);
    }
    internal static void Run(string root)
    {
        var failures = new List<string>();
        // Lab test-control helpers (gold-grant, shop-quantity-type, held press) must not exist in a public release build.
        var releaseText = string.Join("\n", Directory.GetFiles(Path.Combine(root, "plugin"), "*.cs", SearchOption.AllDirectories)
            .Select(file => ReleaseSource(File.ReadAllText(file))));
        foreach (string labOnly in new[] { "GrantGoldForTest", "MaximumTestGoldGrant", "TypeQuantityForTest", "HandleCraftingTest",
            "\"OnInputComplete\"", "HoldUntil", "AmountDiagnostics", "GrantCardTokensForTest", "DoublePress", "DoubleRelease", "\"board-props\"",
            "\"sandbox-stage\"", "SandboxStage", "sandboxStartConfig", "sandboxNpcDifficulty", "\"npcHandMods\"", "NpcHandMods",
            "RecordAcceptedOption", "lastAcceptedOption" })
            if (releaseText.Contains(labOnly)) failures.Add("lab-only test-control code reaches the release build: " + labOnly);
        if (!ReleaseSource("#if !SOLOSTONE_RELEASE\nA\n#else\nB\n#endif\n#if SOLOSTONE_RELEASE\nC\n#endif\n#if X\nD\n#endif").Equals("B\nC\nD")
            || !ReleaseSource("#if !SOLOSTONE_RELEASE\nA\n#elif X\nE\n#endif").Equals("E"))
            failures.Add("release source filter is wrong");
        string achievementToastSource = File.ReadAllText(Path.Combine(root, "plugin/NativeAchievementToast.cs"));
        if (!achievementToastSource.Contains("AchievementToast.prefab:9fa72c338c657d54fb9f63de21c1e4f8")
            || achievementToastSource.Contains("ShowFake("))
            failures.Add("owned achievement toast must use the pinned prefab without stock ShowFake");
        if (!achievementToastSource.Contains("ReferenceEquals(profile, NativeUIProbe.RewardProfile)"))
            failures.Add("non-match notice acknowledgement is not scoped to the profile that started it");
        int contextMonitor = achievementToastSource.IndexOf("if (step.Active && !step.ContextReady)", StringComparison.Ordinal);
        int attemptUpdate = achievementToastSource.IndexOf("step.Update();", StringComparison.Ordinal);
        int contextOwner = achievementToastSource.IndexOf("ownerProfile = owner", StringComparison.Ordinal);
        int widgetCreate = achievementToastSource.IndexOf("WidgetInstance.Create(ToastPrefab)", StringComparison.Ordinal);
        if (contextMonitor < 0 || attemptUpdate < 0 || contextMonitor > attemptUpdate
            || contextOwner < 0 || widgetCreate < 0 || contextOwner > widgetCreate
            || !achievementToastSource.Contains("step.CancelForContext()")
            || !achievementToastSource.Contains("MatchAchievementToastContextReady(ownerProfile, ownerMatch)"))
            failures.Add("loading/shown match and non-match toasts do not retire before timeout/continuation when HUB safety ends");
        if (!achievementToastSource.Contains("Time.realtimeSinceStartup - queuedAt > AttemptTimeout")
            || achievementToastSource.Contains("AttemptTimeout && toast == null"))
            failures.Add("achievement toast timeout does not cover the whole automatic shown attempt");
        int readyContext = achievementToastSource.IndexOf("ContextFailure(\"ready\")", StringComparison.Ordinal);
        int initializeToast = achievementToastSource.IndexOf("toast.Initialize(", StringComparison.Ordinal);
        int hideContext = achievementToastSource.IndexOf("ContextFailure(\"hide\")", StringComparison.Ordinal);
        int normalHide = achievementToastSource.IndexOf("lifetime.ObserveNormalHide", StringComparison.Ordinal);
        int destroyContext = achievementToastSource.IndexOf("ContextFailure(\"destroy\")", StringComparison.Ordinal);
        int completeDestroy = achievementToastSource.IndexOf("lifetime.Destroyed", StringComparison.Ordinal);
        if (readyContext < 0 || initializeToast < 0 || readyContext > initializeToast
            || hideContext < 0 || normalHide < 0 || hideContext > normalHide
            || destroyContext < 0 || completeDestroy < 0 || destroyContext > completeDestroy)
            failures.Add("achievement toast callback boundaries can show or complete after safe HUB context is lost");
        string hideBoundary = hideContext >= 0 && normalHide > hideContext
            ? achievementToastSource.Substring(hideContext, normalHide - hideContext) : "";
        if (!hideBoundary.Contains("FailWithoutHiding(unsafeContext)") || hideBoundary.Contains("Fail(token"))
            failures.Add("achievement toast unsafe Hide boundary recursively enters the native Hide cleanup");
        string rewardUiSource = File.ReadAllText(Path.Combine(root, "plugin/NativeRewardUI.cs"));
        if (!rewardUiSource.Contains("NativeAchievementToast.Active || NativeResultsUI.BlocksEscape")
            || Regex.Matches(rewardUiSource, "NativeAchievementToast.Active \\|\\| NativeResultsUI.BlocksEscape").Count < 2)
            failures.Add("achievement toast and stable-HUB continuation do not own both Home and Escape input");
        if (Regex.IsMatch(achievementToastSource,
            @"AchievementManager\s*\.\s*Get|\bJournal\b|\bRewardTrack|\bQuestManager\b|\bNetCache\b|\bTelemetry"))
            failures.Add("achievement toast source references an online progression/service path");
        if (!achievementToastSource.Contains("NATIVE_ACHIEVEMENT_SOUND_SUMMARY", StringComparison.Ordinal)
            || !achievementToastSource.Contains("InspectVisualController", StringComparison.Ordinal)
            || !achievementToastSource.Contains("InspectPlayMaker", StringComparison.Ordinal)
            || !achievementToastSource.Contains("stateSoundDepth > 0", StringComparison.Ordinal)
            || achievementToastSource.Contains("SoundManager.Get().LoadAndPlayClip", StringComparison.Ordinal))
            failures.Add("achievement toast does not observe owned serialized sound paths without adding fallback playback");
        string formatLock = File.ReadAllText(Path.Combine(root, "plugin/NativeFormatLock.cs"));
        foreach (string required in new[] { "clickable.Active = false", "element.SetEnabled(true, true)", "renderer.SetPropertyBlock(greyBlock)" })
            if (!formatLock.Contains(required)) failures.Add("Format picker lock lost its native disabled state: " + required);
        string shopSource = File.ReadAllText(Path.Combine(root, "plugin/NativeShop.cs"));
        int openStart = shopSource.IndexOf("private static bool Open(Box __instance)", StringComparison.Ordinal);
        int openEnd = shopSource.IndexOf("private static Action<ShopType> BoxListener", openStart, StringComparison.Ordinal);
        string open = openStart < 0 || openEnd < 0 ? "" : shopSource.Substring(openStart, openEnd - openStart);
        if (open.Length == 0) failures.Add("Shop Open method not found for its pins (renamed?)");
        foreach (string required in new[] { "NativeShopOpenText.OpenBlocker(Profile.PackRevealPending)",
            "m_id = NativeShopOpenText.PackRevealPopupId", "ShowUniquePopup(new AlertPopup.PopupInfo",
            "Refuse(\"pack reveal pending\")" })
            if (!open.Contains(required)) failures.Add("Shop Open must explain the unfinished reveal: " + required);
        string uiTree = File.ReadAllText(Path.Combine(root, "plugin/NativeUiTree.cs"));
        if (!uiTree.Contains("NativeShopOpenText.DialogButtonId(popupId, \"okay\")"))
            failures.Add("Unfinished reveal OK must have its semantic control id");
        // #119: Nefarian's Creation draws the first-picked dragon's art; the hook must stay installed and read the part tag.
        string creationPath = Path.Combine(root, "plugin/NativeCreationPortrait.cs");
        string creation = File.Exists(creationPath) ? File.ReadAllText(creationPath) : "";
        foreach (string required in new[] { "\"CATA_470t1\"", "FirstPartTag = 471", "\"UpdatePortraitTexture\"", "SetPortraitTexture(texture)", "\"HistoryCard\"", "\"LoadTile\"", "\"m_portraitTexture\"",
            "\"m_usingInitialPortraitMaterial\"", "PortraitMaterial(premium)", "SetPortraitMaterial(material, -1)",
            "TAG_PREMIUM.DIAMOND ? TAG_PREMIUM.GOLDEN",
            "UseFirstDragonPremiumMaterial(__instance, entity, texture)", "material.mainTexture == null", "material.mainTexture = partTexture" })
            if (!creation.Contains(required)) failures.Add("Creation portrait hook lost: " + required);
        var bridge = ReleaseSource(File.ReadAllText(Path.Combine(root, "plugin/ClientBridge.cs")));
        if (!bridge.Contains("NativeCreationPortrait.Install(harmony, log)"))
            failures.Add("Creation portrait hook is not installed by ClientBridge");
        var presence = ReleaseSource(File.ReadAllText(Path.Combine(root, "plugin/NativeNpcPresence.cs")));
        if (!bridge.Contains("match.NativeHumanSorrySupported = NativeNpcPresence.HumanSorrySupported")
            || !presence.Contains("\"DetermineAvailableEmotes\"), nameof(SelectSorryEmote)")
            || !presence.Contains("nameof(EmoteHandler.ShowEmotes)), nameof(RefreshSorryEmote)")
            || !presence.Contains("nameof(BeforeDetermineEmotes), postfix: false")
            || !bridge.Contains("NativeNpcPresence.RestoreSorryEmote();"))
            failures.Add("Release must refresh and install the native Wow-to-Sorry menu slot");
        // #185 (review follow-up): the menu idle kick is suppressed at its own source, InactivePlayerKicker.CheckInactivity,
        // and the game-server connection hooks stay installed. DisconnectFromGameServer keeps its retail meaning outside a
        // staged match: the client's own cleanup for Unload and GameCanceled must still run.
        string bridgeRaw = File.ReadAllText(Path.Combine(root, "plugin/ClientBridge.cs"));
        if (!bridgeRaw.Contains("\"IsConnectedToGameServer\", nameof(Connected)") || !bridgeRaw.Contains("\"DisconnectFromGameServer\", nameof(Disconnect)"))
            failures.Add("the game-server connection hooks must stay installed (QueueDispatcher.IsConnectedToGameServer, Network.DisconnectFromGameServer)");
        if (!bridgeRaw.Contains("\"CheckInactivity\", nameof(SuppressIdleKick)"))
            failures.Add("the client's idle kicker must be patched at its own source (InactivePlayerKicker.CheckInactivity, #185)");
        int disconnectAt = bridgeRaw.IndexOf("private static bool Disconnect(Network.DisconnectReason __0)", StringComparison.Ordinal);
        int disconnectEnd = bridgeRaw.IndexOf("private static bool DropSend(", disconnectAt, StringComparison.Ordinal);
        string disconnectBody = disconnectAt < 0 || disconnectEnd < 0 ? "" : bridgeRaw.Substring(disconnectAt, disconnectEnd - disconnectAt);
        if (!disconnectBody.Contains("if (!staged) return true;"))
            failures.Add("DisconnectFromGameServer stays scoped to staged matches: outside one the client's own cleanup (Unload, GameCanceled) must run (#185 review)");
        if (!disconnectBody.Contains("private static bool SuppressIdleKick() => false;"))
            failures.Add("the idle-kick guard must stay trivial and off (InactivePlayerKicker.Update calls it every frame, #185 review)");
        DeckImportPins(root, failures);
        RunModePins(root, failures);
        CollectionUiPins(root, failures);
        if (failures.Count != 0) throw new Exception(string.Join("\n", failures));
        Console.WriteLine("PASS plugin source-text pins (achievement toast, reward UI, format lock, shop open, creation portrait, deck-code import, Dungeon Run, collection reprints)");
    }
    // #184 / #272: the collection-side fixes live in client glue the suites here only compile partially, so pin their wiring.
    // The merge itself is pure projection (tests/projection/ReprintMergeChecks.cs); these keep the hooks installed and the
    // persisted flag routed through the one onboarding read/write pair that owns client options.
    private static void CollectionUiPins(string root, List<string> failures)
    {
        string probe = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        foreach (string required in new[] {
            "Hook(harmony, typeof(Options), \"SetBool\", nameof(MarkRemoveCardTipSeen), new[] { typeof(Option), typeof(bool) })",
            "Required(typeof(CollectionManager), \"FilterOutCardWithCoreOrWondersCounterparts\", new[] { typeof(List<CollectibleCard>) })",
            "nameof(MergeClassicReprints)",
            "(id, premium) => listed.TryGetValue((id, premium), out int owned) ? owned : -1",
            "Profile?.SeenRemoveCardTip ?? false" })
            if (!probe.Contains(required)) failures.Add("Collection UI fix lost its wiring: " + required);
        string profile = File.ReadAllText(Path.Combine(root, "plugin/LocalProfile.cs"));
        foreach (string required in new[] { "public bool SeenRemoveCardTip", "public bool MarkRemoveCardTipSeen()",
            "SeenRemoveCardTip = data.SeenRemoveCardTip" })
            if (!profile.Contains(required)) failures.Add("remove-card tip flag lost its save plumbing: " + required);
        string projection = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProjection.cs"));
        foreach (string required in new[] { "case \"HAS_REMOVED_CARD_FROM_DECK\":", "internal static bool MergesIntoCoreReprint(",
            "if (coreOwned < 0) return false;" })
            if (!projection.Contains(required)) failures.Add("projection lost the collection fix: " + required);
    }

    // Dungeon Run review fixes. plugin/NativeRunModes.cs is client glue no suite here compiles: tests/native-bindings checks its built code
    // against the client, and these pins keep the same fixes in front of CI.
    private static void RunModePins(string root, List<string> failures)
    {
        string runs = File.ReadAllText(Path.Combine(root, "plugin/NativeRunModes.cs"));
        string probe = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string ladder = File.ReadAllText(Path.Combine(root, "plugin/LocalLadder.cs"));
        string results = File.ReadAllText(Path.Combine(root, "plugin/NativeResultsUI.cs"));
        // One member's text, from its first line to the closing brace a class member ends with.
        string Body(string source, string opening)
        {
            int start = source.IndexOf(opening, StringComparison.Ordinal);
            int end = start < 0 ? -1 : source.IndexOf("\n    }", start, StringComparison.Ordinal);
            return start < 0 || end < 0 ? "" : source.Substring(start, end - start);
        }
        // The client reads the top of its subscene back stack without a count when a game starts. A scene reset straight onto
        // the run screen empties that stack, so the fight of a resumed run never starts: the scene takes the client's own step
        // from its chooser instead.
        string awake = Body(runs, "private static void AdventureSceneAwake(");
        int reset = awake.IndexOf("__instance.ResetSubScene();", StringComparison.Ordinal);
        int change = awake.IndexOf("__instance.ChangeSubScene(Assets.AdventureData.Adventuresubscene.DUNGEON_CRAWL);", StringComparison.Ordinal);
        if (reset < 0 || change < reset || runs.Contains("ResetSubScene(Assets.AdventureData.Adventuresubscene.", StringComparison.Ordinal))
            failures.Add("Dungeon Run: the adventure scene must reach the run screen by ResetSubScene() then ChangeSubScene; a reset straight onto it empties the client's subscene back stack");
        // The client's own Back answers only for a display that is up, is the current subscene, and is not changing over.
        string back = Body(runs, "private static bool NavigateBack(");
        int showing = back.IndexOf("CurrentSubScene != Assets.AdventureData.Adventuresubscene.DUNGEON_CRAWL", StringComparison.Ordinal);
        int mat = back.IndexOf("TRANSITIONING_FROM_PREV_STATE) return true;", StringComparison.Ordinal);
        int leave = back.IndexOf("NativeModesMenu.Open();", StringComparison.Ordinal);
        if (!back.Contains("AdventureDungeonCrawlDisplay.Get() == null", StringComparison.Ordinal) || showing < 0 || mat < showing || leave < mat)
            failures.Add("Dungeon Run: the navigation Back handler must answer only on the run screen that is showing, and not while its play mat changes over");
        string support = Body(runs, "private static void RetireSupported(");
        if (!runs.Contains("AccessTools.PropertyGetter(typeof(AdventureDataDbfRecord), nameof(AdventureDataDbfRecord.DungeonCrawlIsRetireSupported))", StringComparison.Ordinal)
            || !runs.Contains("postfix: new HarmonyMethod(typeof(NativeRunModes), nameof(RetireSupported))", StringComparison.Ordinal)
            || !support.Contains("if (__result || !Enabled || Current is not { } definition) return;", StringComparison.Ordinal)
            || !support.Contains("__result = __instance.AdventureId == definition.Client.Adventure && __instance.ModeId == definition.Client.Mode;", StringComparison.Ordinal))
            failures.Add("Dungeon Run: the Retire getter must preserve native support and enable it only for the enabled run's adventure and mode");
        // Retire saves first: the screen is left only once the save answered, so a refused save leaves Retire to be chosen again.
        string retire = Body(runs, "private static bool RetireAnswered(");
        if (!retire.Contains("SaveSubkey(", StringComparison.Ordinal)
            || !runs.Contains("AccessTools.Method(typeof(AdventureDungeonCrawlDisplay), \"HandleRetireSuccessOrFail\")", StringComparison.Ordinal)
            || !runs.Contains("\"OnRetirePopupResponse\"), prefix: new HarmonyMethod(typeof(NativeRunModes), nameof(RetireAnswered))", StringComparison.Ordinal))
            failures.Add("Dungeon Run: Retire must save before the screen is left, with the client's own failure handling for a refused save");
        string present = Body(runs, "private static void PresentWaitingRunRewards(");
        string write = Body(runs, "internal static void Write(");
        if (!present.Contains("!NativeUIProbe.SceneSettled", StringComparison.Ordinal)
            || !present.Contains("waiting.AfterRetire && mode == SceneMgr.Mode.GAME_MODE", StringComparison.Ordinal)
            || !write.Contains("QueueRunRewards(definition, afterRetire: true)", StringComparison.Ordinal))
            failures.Add("Dungeon Run: a saved Retire must allow rewards on the settled Modes screen");
        string presentation = Body(runs, "private sealed class RunRewardPresentation");
        if (!presentation.Contains("reward is null && Time.realtimeSinceStartup - loadStarted > LoadTimeoutSeconds", StringComparison.Ordinal)
            || !presentation.Contains("items[next++].LoadRewardObject(Loaded)", StringComparison.Ordinal)
            || !presentation.Contains("reward = loaded;", StringComparison.Ordinal)
            || !presentation.Contains("if (next < items.Count) LoadNext();", StringComparison.Ordinal))
            failures.Add("Dungeon Run: the watchdog must time each load and pause while the native item is open");
        string rewardScale = Body(runs, "private static void ScaleRunReward(");
        if (!rewardScale.Contains("if (presentingRewards?.OwnsDungeonReward(__1) != true) return;", StringComparison.Ordinal)
            || !presentation.Contains("request.Definition.Id == \"loot\" && candidate != null && ReferenceEquals(reward, candidate)", StringComparison.Ordinal)
            || !rewardScale.Contains("LocalRewardPresentation.RunRewardScale(__4.x, __4.y, __4.z)", StringComparison.Ordinal)
            || !rewardScale.Contains("__3 *= runRewardScale;", StringComparison.Ordinal)
            || !rewardScale.Contains("__4 *= runRewardScale;", StringComparison.Ordinal))
            failures.Add("Dungeon Run: scale both native animation targets only for the run's own reward.");
        if (!presentation.Contains("DisplayRewardObject(reward, OnShown)", StringComparison.Ordinal)
            || !presentation.Contains("reward.RegisterClickListener(Dismiss);", StringComparison.Ordinal)
            || !presentation.Contains("reward.EnableClickCatcher(true);", StringComparison.Ordinal)
            || !presentation.Contains("clicked.RegisterHideListener(OnHidden, null);", StringComparison.Ordinal)
            || !presentation.Contains("RunPresented(request.Definition, receiptIds, backs);", StringComparison.Ordinal))
            failures.Add("Dungeon Run: preserve native click handling and acknowledge the batch after dismissal.");
        // A run fight marker whose rollback the save refused refuses every match start until a relaunch: each start and each
        // scene change rolls it back first, and a refused run write is a failed save, not a blocked UI.
        if (!Body(ladder, "bool casual = false, bool arena = false)").Contains("NativeRunModes.FlushFailedStart();", StringComparison.Ordinal)
            || !Body(probe, "public static void Navigate(").Contains("NativeRunModes.FlushFailedStart();", StringComparison.Ordinal)
            || !Body(probe, "private static bool SavePreferences(").Contains("NativeRunModes.TryWrite(request)", StringComparison.Ordinal))
            failures.Add("Dungeon Run: every match start and every scene change must roll back a refused run fight marker first (FlushFailedStart), and a refused run write is answered as a failed save (TryWrite)");

        string scoop = Body(results, "private static void BeforeScoopShow(");
        string presentXp = Body(runs, "internal static bool PresentFightXp(");
        string settle = Body(runs, "private static bool TrySettleFight(");
        string continued = Body(runs, "private static bool EndScreenContinue(");
        if (!results.Contains("typeof(EndGameTwoScoop), \"Show\", nameof(BeforeScoopShow)", StringComparison.Ordinal)
            || !scoop.Contains("showXPBar = NativeRunModes.PresentFightXp();", StringComparison.Ordinal)
            || !presentXp.Contains("if (!TrySettleFight() || !(fightXp is { } xp)) return false;", StringComparison.Ordinal)
            || !presentXp.Contains("PublishHeroXp(xp.Hero, xp.ClassXpBefore, xp.ClassXpAfter)", StringComparison.Ordinal)
            || !settle.Contains("out RunFightXp xp, additions,", StringComparison.Ordinal)
            || !settle.Contains("conceded: outcome.Conceded, debugFight: match.DebugScenario != null || match.NpcConcededForTest);\n            fightXp = xp;", StringComparison.Ordinal)
            || !continued.Contains("if (!TrySettleFight())", StringComparison.Ordinal))
            failures.Add("Dungeon Run: the scoop needs committed XP and Continue must retry an unsaved result");

        string heroXp = Body(probe, "internal static bool PublishHeroXp(");
        if (!Body(probe, "internal static bool PublishResultsHeroLevels(").Contains("return PublishHeroXp(", StringComparison.Ordinal)
            || !heroXp.Contains("if (xpAfter <= xpBefore) return false;", StringComparison.Ordinal)
            || !heroXp.Contains("level.PrevLevel = ResultsLevel(xpBefore);", StringComparison.Ordinal)
            || !heroXp.Contains("level.CurrentLevel = ResultsLevel(xpAfter);", StringComparison.Ordinal))
            failures.Add("Dungeon Run: both results paths must use the same positive XP cache projection");

        string rewardText = Body(results, "private static bool BeforeHeroRewardText(");
        if (!runs.Contains("FightXpHero => phase == FightPhase.Ended && fightXp is { } xp\n        && xp.ClassXpAfter > xp.ClassXpBefore", StringComparison.Ordinal)
            || !rewardText.Contains("NativeRunModes.FightXpHero", StringComparison.Ordinal)
            || !rewardText.Contains(".Class != __0", StringComparison.Ordinal)
            || !rewardText.Contains("LocalResultsXp.NextCoreRewardText(hero, __1)", StringComparison.Ordinal))
            failures.Add("Dungeon Run: only the settled XP class uses the local Core reward tooltip");

        string noPet = Body(runs, "private static bool NoPetEndgame(");
        string exit = Body(runs, "internal static void Update(");
        int refresh = exit.IndexOf("NativeUIProbe.PublishProfileHeroLevels();", StringComparison.Ordinal);
        int gameplay = exit.IndexOf("scene.GetMode() == SceneMgr.Mode.GAMEPLAY", StringComparison.Ordinal);
        if (!noPet.Contains("__result = false;\n        return false;", StringComparison.Ordinal) || gameplay < 0 || refresh <= gameplay
            || !exit.Contains("NativeUIProbe.PendingSilentPets = true;", StringComparison.Ordinal)
            || !exit.Contains("NativeUIProbe.RefreshCoreProgression();", StringComparison.Ordinal))
            failures.Add("Dungeon Run: keep the pet endgame suppressed and refresh hero levels, collection and pet progress on exit");
    }
    // Deck-code import (#140): the clipboard import is served, never granting and never touching the server or the format.
    private static void DeckImportPins(string root, List<string> failures)
    {
        string probe = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string editor = File.ReadAllText(Path.Combine(root, "plugin/NativeDeckEditor.cs"));
        string hooks = File.ReadAllText(Path.Combine(root, "plugin/NativeDeckCodeHooks.cs"));
        string profile = File.ReadAllText(Path.Combine(root, "plugin/NativeDeckCodeProfile.cs"));
        string plan = File.ReadAllText(Path.Combine(root, "plugin/NativeDeckCodeImport.cs"));
        if (probe.Contains("BlockDeckImport", StringComparison.Ordinal) || editor.Contains("BlockDeckImport", StringComparison.Ordinal)
            || hooks.Contains("BlockDeckImport", StringComparison.Ordinal))
            failures.Add("the clipboard create must not be blocked any more (BlockDeckImport is gone)");
        foreach (string row in new[] {
            "Hook(harmony, typeof(CollectionManagerDisplay), \"CreateDeckFromClipboard\", nameof(PlanDeckCodeImport))",
            "Hook(harmony, typeof(CollectionManagerDisplay), \"OnDeckCreatedFromClipboard\", nameof(ProjectImportedDeck))",
            "Hook(harmony, typeof(CollectionInputMgr), \"PasteDeckInEditModeFromShareableDeck\", nameof(BlockDeckEditPaste))" })
            if (!probe.Contains(row, StringComparison.Ordinal)) failures.Add("deck-code import hook row missing: " + row);
        int createStart = editor.IndexOf("private static bool CreateLocalDraft(", StringComparison.Ordinal);
        int createEnd = editor.IndexOf("// Live 2026-10-25", createStart, StringComparison.Ordinal);
        string create = createStart < 0 || createEnd < 0 ? "" : editor.Substring(createStart, createEnd - createStart);
        if (create.Length == 0) failures.Add("CreateLocalDraft not found for its deck-code pins (renamed?)");
        foreach (string required in new[] { "Profile.CreateDraftFromCode(", "NativeUIProjection.OwnsCreateSource(", "TakePendingImport()" })
            if (!create.Contains(required, StringComparison.Ordinal)) failures.Add("CreateLocalDraft must serve a planned pasted deck: " + required);
        foreach (string forbidden in new[] { "Network.", "SetFormatType", "OfflineDataCache", "Grant" })
            if (create.Contains(forbidden, StringComparison.Ordinal) || hooks.Contains(forbidden, StringComparison.Ordinal)
                || profile.Contains(forbidden, StringComparison.Ordinal) || plan.Contains(forbidden, StringComparison.Ordinal))
                failures.Add("deck-code import must never touch the server, the format or grants: " + forbidden);
        if (System.Text.RegularExpressions.Regex.Matches(profile, @"\bCommit\(").Count != 1 || profile.Contains("CreateDraft(", StringComparison.Ordinal))
            failures.Add("CreateDraftFromCode must write through exactly one commit, with no empty draft first");
        string classicUi = File.ReadAllText(Path.Combine(root, "plugin/NativeClassicFormatUi.cs"));
        if (!classicUi.Contains("nameof(NativeUIProbe.AllowClassicClipboardPaste)", StringComparison.Ordinal)
            || !hooks.Contains("AllowClassicClipboardGate(", StringComparison.Ordinal))
            failures.Add("Classic clipboard gate postfix (AllowClassicClipboardPaste -> AllowClassicClipboardGate) missing");
        if (!probe.Contains("nameof(TidyRefusedImport)", StringComparison.Ordinal) || !probe.Contains("nameof(LeaveCollectionImportState)", StringComparison.Ordinal)
            || !editor.Contains("importCreated = true;", StringComparison.Ordinal))
            failures.Add("a refused or failed import must restore the client's callbacks (postfix), and leaving the Collection must drop the fill skip");
        foreach (string required in new[] { "IsInEditMode() == true) return true;", "nativeFillSkip.TryConsume(", "nativeFillSkip.Arm(__0);", "RestoreDeckCreatedCallbacks(", "RemoveDeckCreatedListener(", "Invoke(__instance, \"RejectDeckFromClipboard\")" })
            if (!hooks.Contains(required, StringComparison.Ordinal)) failures.Add("deck-code hooks lost a review fix: " + required);
        if (plan.Contains("KeepsWildOnlyCards", StringComparison.Ordinal) || !plan.Contains("Cards.FromId(id).Collectible", StringComparison.Ordinal))
            failures.Add("Usable must require collectible cards and carry no Wild switch (the profile ledger decides, PR #136)");
        // Sharing a deck (#220): the client's own Copy stays (observed by a finalizer that rethrows), and the pasted-text
        // reader only takes over when the client's own rule would pick a line that is not a code.
        foreach (string row in new[] {
            "Hook(harmony, typeof(ShareableDeck), \"ParseDataFromDeckString\", nameof(FindPastedDeckCode))",
            "Required(typeof(DeckOptionsMenu), \"OnCopyButtonReleased\")", "finalizer: new HarmonyMethod(typeof(NativeUIProbe), nameof(ObserveDeckCopy))" })
            if (!probe.Contains(row, StringComparison.Ordinal)) failures.Add("deck share hook row missing: " + row);
        if (!hooks.Contains("if (!rescued) return true;", StringComparison.Ordinal))
            failures.Add("FindPastedDeckCode must leave text the client reads to the client");
        if (!hooks.Contains("string code = data == null ? \"\" : found;", StringComparison.Ordinal))
            failures.Add("the copy observer must keep and log only a deck code, never other clipboard text");
        foreach (string forbidden in new[] { "systemCopyBuffer =", "CopyToClipboard" })
            if (hooks.Contains(forbidden, StringComparison.Ordinal)) failures.Add("the share observer must never write the clipboard: " + forbidden);
    }
}
