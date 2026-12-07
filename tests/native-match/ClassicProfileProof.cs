using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using ClassicTestGame = SabberStoneCore.Model.Game;

internal static partial class Program
{
    private static void ClassicProfileProof()
    {
        var temp = Directory.CreateTempSubdirectory("classic-profile-");
        try { VerifyClassicProfile(Path.Combine(temp.FullName, "save.xml")); }
        finally { temp.Delete(true); }
    }

    private static void ClassicRulesAcrossLocales()
    {
        const string id = "VAN_CS2_032";
        const string english = "All minions take 4 damage.";
        const string german = "Alle Diener erleiden 4 Schaden.";
        var card = (CardDbfRecord)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CardDbfRecord));
        var text = (DbfLocValue)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(DbfLocValue));
        HarmonyLib.AccessTools.Field(typeof(CardDbfRecord), "m_noteMiniGuid").SetValue(card, id);
        HarmonyLib.AccessTools.Field(typeof(CardDbfRecord), "m_textInHand").SetValue(card, text);
        var locales = HarmonyLib.AccessTools.Field(typeof(DbfLocValue), "m_locValues");
        locales.SetValue(text, new[] { english, german });
        InstalledClassicCatalog.BeforeStripLocales(card);
        // Model the record after the client selects German and releases the other strings.
        locales.SetValue(text, null);
        HarmonyLib.AccessTools.Field(typeof(DbfLocValue), "m_currentLocaleValue").SetValue(text, german);
        HarmonyLib.AccessTools.Field(typeof(DbfLocValue), "m_stripped").SetValue(text, true);
        string rules = InstalledClassicCatalog.EngineRules(card);
        Check(rules == english && CardFrequency.IsAreaThreat(rules.ToLowerInvariant()),
            "Classic area damage remains recognizable after a non-English client strips the DBF record");
        Check(!LocalNativeText.TryGetOverride(true, id, value => value, "deDE", out _),
            "the client displays its own localized Classic printing");
    }

    private static void ClassicPilotPositions()
    {
        ClassicTestGame Position(CardClass hero, int mana, int health, params string[] hand)
        {
            var ownDeck = LocalDecks.ClassicStarters.Single(d => LocalDecks.HeroClass(d.Hero) == hero);
            var otherDeck = LocalDecks.ClassicStarters.Single(d => d.Hero == "HERO_01");
            var game = new ClassicTestGame(new SabberStoneCore.Config.GameConfig {
                FormatType = FormatType.FT_CLASSIC, PoolFormat = SabberStoneCore.Config.GenerationFormat.Classic,
                Player1HeroClass = hero, Player2HeroClass = CardClass.WARRIOR, Player1Deck = ownDeck.CardIds.Select(id => Cards.FromId(id)).ToList(),
                Player2Deck = otherDeck.CardIds.Select(id => Cards.FromId(id)).ToList(),
                StartPlayer = 1, Shuffle = false, SkipMulligan = true, RandomSeed = 7, History = false });
            game.StartGame();
            var player = game.CurrentPlayer;
            foreach (var old in player.HandZone.ToArray()) player.SetasideZone.Add(player.HandZone.Remove(old));
            foreach (var card in hand) SabberStoneCore.Model.Entities.Entity.FromCard(player, Cards.FromId(card), zone: player.HandZone);
            player.BaseMana = mana; player.UsedMana = 0;
            player.Opponent.Hero.Damage = 30 - health;
            return game;
        }
        FairBotState View(ClassicTestGame game) => FairBotState.Create(game, game.CurrentPlayer.PlayerId, 17, DeckStyle.Control,
            new FairOptions { RemoveOpponentSecrets = true, TrackOwnDeck = true });
        var druid = Position(CardClass.DRUID, 9, 14, "VAN_EX1_571", "VAN_CS2_011");
        Check(LethalSolver.Find(View(druid), 4000).Outcome == LethalOutcome.Found, "Classic nine-mana 14-damage Force/Roar lethal");
        var rogue = Position(CardClass.ROGUE, 6, 12, "VAN_EX1_116", "VAN_EX1_144");
        Check(LethalSolver.Find(View(rogue), 4000).Outcome == LethalOutcome.Found, "Classic six-mana Leeroy/Shadowstep lethal");
        double Score(string id, ClassicTestGame game)
        {
            var facts = View(game).Facts;
            return DeckPlans.ClassicPosition(id, facts.Own, facts.Opponent, facts.Own.Hand, facts.Own.Secrets);
        }
        var roar = Position(CardClass.DRUID, 9, 18, "VAN_EX1_571", "VAN_CS2_011");
        double empty = Score(DeckPlans.Savage, roar);
        var body = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(
            roar.CurrentPlayer, Cards.FromId("VAN_EX1_012"), zone: roar.CurrentPlayer.BoardZone);
        body.AttackDamage = 2; body.IsExhausted = false;
        Check(Score(DeckPlans.Savage, roar) > empty, "ready two-attack minion makes Force/Roar reach 18");
        body.IsFrozen = true;
        Check(Score(DeckPlans.Savage, roar) == empty, "frozen minion cannot supply Force/Roar damage");
        body.IsFrozen = false;
        var blocker = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(
            roar.CurrentPlayer.Opponent, Cards.FromId("VAN_CS2_121"), zone: roar.CurrentPlayer.Opponent.BoardZone);
        blocker.HasTaunt = true;
        Check(Score(DeckPlans.Savage, roar) == empty, "a taunt blocks the clear-board combo estimate");
        var burst = Position(CardClass.MAGE, 2, 7, "VAN_CS2_031", "VAN_CS2_024");
        double finish = Score(DeckPlans.Freeze, burst);
        burst.CurrentPlayer.BaseMana = 1;
        Check(Score(DeckPlans.Freeze, burst) < finish, "Frostbolt plus Ice Lance needs three mana next turn");
        burst.CurrentPlayer.BaseMana = 2;
        burst.CurrentPlayer.Opponent.Hero.Armor = 1;
        Check(Score(DeckPlans.Freeze, burst) < finish, "armor prevents a seven-damage finish");
        burst.CurrentPlayer.Opponent.Hero.Armor = 0;
        burst.CurrentPlayer.Hero.Damage = 26;
        var attacker = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(
            burst.CurrentPlayer.Opponent, Cards.FromId("VAN_CS2_182"), zone: burst.CurrentPlayer.Opponent.BoardZone);
        attacker.AttackDamage = 4;
        double exposed = Score(DeckPlans.Freeze, burst);
        attacker.IsFrozen = true;
        Check(Score(DeckPlans.Freeze, burst) > exposed, "freezing a lethal attacker opens the burn window");
        var rag = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(
            burst.CurrentPlayer.Opponent, Cards.FromId("VAN_EX1_298"), zone: burst.CurrentPlayer.Opponent.BoardZone);
        rag.IsFrozen = true;
        Check(Score(DeckPlans.Freeze, burst) == exposed, "frozen Ragnaros still threatens its end-turn damage");
        foreach (var id in new[] { "VAN_EX1_298", "VAN_EX1_045" }) {
            var game = Position(CardClass.MAGE, 8, 30);
            var locked = (SabberStoneCore.Model.Entities.Minion)SabberStoneCore.Model.Entities.Entity.FromCard(
                game.CurrentPlayer, Cards.FromId(id), zone: game.CurrentPlayer.BoardZone);
            locked.IsExhausted = false;
            bool CanSwing() => game.CurrentPlayer.Options().Any(t => t.PlayerTaskType ==
                SabberStoneCore.Tasks.PlayerTasks.PlayerTaskType.MINION_ATTACK && t.Source.Id == locked.Id);
            Check(locked.CantAttack && !CanSwing(), "printed attack restriction " + id);
            locked.Silence();
            Check(!locked.CantAttack && CanSwing(), "silence lifts printed attack restriction " + id);
        }
        var lance = Position(CardClass.MAGE, 2, 4, "VAN_CS2_031");
        Check(Score(DeckPlans.Freeze, lance) == Score(DeckPlans.Freeze, Position(CardClass.MAGE, 2, 4)),
            "lone Ice Lance freezes without dealing damage");
        var mage = Position(CardClass.MAGE, 9, 30, "VAN_CS2_029", "VAN_EX1_561");
        double unprotected = Score(DeckPlans.Freeze, mage);
        SabberStoneCore.Model.Entities.Entity.FromCard(mage.CurrentPlayer, Cards.FromId("VAN_EX1_295"), zone: mage.CurrentPlayer.SecretZone);
        Check(unprotected > 0 && Score(DeckPlans.Freeze, mage) > unprotected, "Freeze Mage values Alexstrasza burn and active Ice Block");
        var warlock = Position(CardClass.WARLOCK, 3, 30, "VAN_EX1_105", "VAN_EX1_620", "VAN_EX1_058");
        double safe = Score(DeckPlans.Handlock, warlock);
        warlock.CurrentPlayer.Hero.Damage = 20;
        Check(Score(DeckPlans.Handlock, warlock) > safe, "Handlock recognizes discounted Molten Giant and taunt");
        warlock.CurrentPlayer.Hero.Damage = 28;
        Check(Score(DeckPlans.Handlock, warlock) < safe, "Handlock avoids tapping into lethal range");
    }

    private static void VerifyClassicProfile(string path)
    {
        ClassicRulesAcrossLocales();
        ClassicJaraxxusHistory();
        NpcWorldIntegrationTests.ClassicQueues();
        ClassicPilotPositions();
        var starters = LocalDecks.ClassicStarters;
        Check(starters.Count == 9 && starters.Select(d => d.Hero).Distinct().Count() == 9, "nine Classic starters");
        var classicIds = LocalDecks.ClassicCards.Value.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        Check(LocalDecks.ClassicLedger.Value.Count == classicIds.Count && LocalDecks.ClassicCards.Value.All(card =>
            LocalDecks.ClassicLedger.Value.TryGetValue(card.Id, out var saved) && saved.Rarity == card.Rarity && saved.Class == card.Class),
            "stored Classic identities, class and rarity match every installed collectible");
        var sandboxOptions = new ProfileOptions { AllCards = true };
        string sandboxPath = Path.Combine(Path.GetDirectoryName(path), "sandbox.xml");
        using (var sandbox = new LocalProfile(sandboxPath, sandboxOptions))
            sandbox.PersistNewProfile(sandboxOptions);
        using (var sandbox = new LocalProfile(sandboxPath, sandboxOptions))
            Check(classicIds.Count == 382 && LocalDecks.ClassicCards.Value.All(c => sandbox.OwnedCount(c.Id) == c.MaxAllowedInDeck),
                "sandbox collection grants a full Classic playset, including non-pack cards");
        var collectionPool = NativeUIProjection.NativeCollectiblePool(Array.Empty<string>());
        Check(classicIds.Count == 382 && collectionPool.Count(classicIds.Contains) == 382
            && classicIds.All(id => NativeUIProjection.IsNativeCollectible(id, null)),
            "all Classic collectibles are registered before ownership");
        Check(NativeUIProjection.DisplayableSetIds(Array.Empty<int>(), Array.Empty<LocalCardCount>()).Contains(1646),
            "Classic collection set remains available with no owned cards");
        var starter = starters.First(d => d.Hero == "HERO_08");
        var combined = NativeUIProjection.PlayerLoanerKeys.Concat(starters.Select(d => d.Id)).ToList();
        var ordered = NativeUIProjection.ExpectedNativeSortOrders(Array.Empty<System.Collections.Generic.KeyValuePair<long,long>>(), combined);
        Check(ordered.Values.Distinct().Count() == combined.Count && !NativeUIProjection.IsDisabledFormatMode("CLASSIC")
            && NativeUIProjection.IsDisabledFormatMode("WILD"), "Classic picker availability and distinct tray slots");
        foreach (var deck in starters) {
            long id = NativeUIProjection.DeckId(deck.Id);
            Check(NativeUIProjection.IsLoanerId(id) && NativeUIProjection.IsExactLoaner(id, deck.Hero, deck.CardIds)
                && NativeUIProbe.ExpectedHeader(id, deck, deck.Name, ordered[id]).FormatType == PegasusShared.FormatType.FT_CLASSIC,
                "Classic starter projects with correct native format " + deck.Id);
        }
        var nativeDeck = new CollectionDeck { FormatType = PegasusShared.FormatType.FT_CLASSIC };
        var validForFormat = typeof(CollectionDeck).GetMethod("IsValidForFormat", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        Check((bool)validForFormat.Invoke(nativeDeck, new object[] { PegasusShared.FormatType.FT_CLASSIC })
            && !(bool)validForFormat.Invoke(nativeDeck, new object[] { PegasusShared.FormatType.FT_STANDARD }),
            "native Ranked picker accepts a Classic header only in Classic");
        var formats = typeof(VisualsFormatType).Assembly.GetType("VisualsFormatTypeExtensions", true);
        Check((VisualsFormatType)formats.GetMethod("ToVisualsFormatType").Invoke(null, new object[] { PegasusShared.FormatType.FT_CLASSIC, true }) == VisualsFormatType.VFT_CLASSIC
            && (VisualsFormatType)formats.GetMethod("ToVisualsFormatType").Invoke(null, new object[] { PegasusShared.FormatType.FT_CLASSIC, false }) == VisualsFormatType.VFT_CASUAL,
            "installed client selects Classic ranked and Casual visuals");
        var options = new ProfileOptions { InfiniteDust = true };
        // Exercise an existing save with a pre-Classic Standard deck, including the missing-format representation.
        using (var original = new LocalProfile(path, options)) {
            original.CreateDraft("Old Standard", "HERO_08");
        }
        var xml = System.Xml.Linq.XDocument.Load(path);
        xml.Descendants("Format").Remove();
        foreach (var type in xml.Descendants("PackType").Where(e => e.Value == FairPackRules.Classic).ToArray()) type.Parent.Remove();
        xml.Save(path);
        int standardStars, classicStars;
        string unseenClassic;
        long draftId;
        using (var p = new LocalProfile(path, options)) {
            Check((p.CustomDecks.Single().Format ?? LocalProfile.StandardFormat) == LocalProfile.StandardFormat, "old Standard save loads");
            p.DeleteDraft(p.CustomDecks.Single().Id);
            foreach (var deck in starters) {
                Check(deck.Build().Count == 30 && deck.CardIds.GroupBy(id => id).All(g => p.OwnedCount(g.Key) >= g.Count()), "free starter " + deck.Id);
                NativeUIProjection.ValidateStart(p, deck.Id, deck, false);
            }
            var draft = p.CreateDraft("Classic Mage", starter.Hero, LocalProfile.ClassicFormat);
            draftId = draft.Id;
            p.SaveDraft(draft.Id, draft.Name, draft.Hero, starter.CardIds, draft.SortOrder);
            Check(p.IsDeckComplete(draft.Id), "personal Classic deck");
            var snapshot = p.ResolveCustomDeck();
            NativeUIProjection.ValidateStart(p, "custom:" + draft.Id, snapshot, true);
            var personal = new NativeMatch((_, __) => { }, snapshot, starters[0].Id, 17);
            personal.Start();
            Check(personal.Game.FormatType == FormatType.FT_CLASSIC, "personal Classic game");
            void Refuses(Action action) {
                try { action(); } catch (InvalidOperationException) { return; }
                throw new Exception("Classic deck validation accepted an invalid deck");
            }
            Refuses(() => p.CreateDraft("bad", "HERO_10", LocalProfile.ClassicFormat));
            Refuses(() => p.SaveDraft(draft.Id, draft.Name, draft.Hero, new[] { "CS2_120" }, 1));
            Refuses(() => p.SaveDraft(draft.Id, draft.Name, draft.Hero, Enumerable.Repeat(starter.CardIds[0], 3), 1));
            Refuses(() => p.SaveDraft(draft.Id, draft.Name, draft.Hero, new[] { "VAN_EX1_572", "VAN_EX1_572" }, 1));
            Refuses(() => p.SaveDraft(draft.Id, draft.Name, draft.Hero, starter.CardIds, 1, new[] { new LocalSideboard { Source = starter.CardIds[0] } }));
            var standard = p.Begin("mage", "priest", 0);
            p.Settle(standard.Id, "Won", 12, false);
            p.AcknowledgeRewardPresentation(standard.Id);
            standardStars = p.Ladder.StarIndex;
            p.SetPreferredPlayMode(true, true);
            Check(p.IsClassicPreferred && p.PrefersCasual, "Classic Casual preference");
            p.SetPreferredPlayMode(false, false);
            Check(!p.IsClassicPreferred && !p.PrefersCasual, "Standard preference");
            p.SetPreferredPlayMode(false, true);
            int i = 0; bool checkedFloor = false;
            while (!p.ClassicLadder.LegendReached && i++ < 165) {
                var m = p.Begin(starter.Id, starters[0].Id, i, null, null, null, CasualRules.ClassicRanked);
                var r = p.Settle(m.Id, "Won", 12, false);
                Check(p.Settle(m.Id, "Won", 12, false).Id == r.Id && r.Ladder != null && r.DeckHero == starter.Hero, "ranked receipt");
                p.AcknowledgeRewardPresentation(m.Id);
                if (!checkedFloor && r.Ladder.FloorsReached.Count > 0) {
                    int floor = int.Parse(r.Ladder.FloorsReached.Last());
                    for (int loss = 0; loss < 4; loss++) {
                        var next = p.Begin(starter.Id, starters[0].Id, loss, null, null, null, CasualRules.ClassicRanked);
                        p.Settle(next.Id, "Lost", 12, false);
                        p.AcknowledgeRewardPresentation(next.Id);
                    }
                    Check(p.ClassicLadder.StarIndex >= floor && p.ClassicLadder.StreakWins == 0 && p.Ladder.StarIndex == standardStars, "Classic ranked floor and loss streak reset");
                    checkedFloor = true;
                }
            }
            Check(checkedFloor && p.ClassicLadder.LegendReached && p.Ladder.StarIndex == standardStars && p.RankedHistory.Count == 1, "Classic Legend isolation");
            var tiers = p.ClassicRankedHistory.SelectMany(m => m.TierRewards).ToList();
            Check(tiers.Count > 1 && tiers.Count == tiers.Select(t => t.MilestoneId).Distinct().Count() &&
                tiers.All(t => t.Grants.Any(g => g.Ref == FairPackRules.Classic)), "Classic tier grants");
            classicStars = p.ClassicLadder.StarIndex;
            var standardAgain = p.Begin("mage", "priest", i);
            p.Settle(standardAgain.Id, "Lost", 12, false);
            p.AcknowledgeRewardPresentation(standardAgain.Id);
            standardStars = p.Ladder.StarIndex;
            Check(p.ClassicLadder.StarIndex == classicStars && p.RankedHistory.Count == 2, "return to Standard");
            var casual = p.Begin(starter.Id, starters[0].Id, i, null, null, null, CasualRules.ClassicMode);
            p.Settle(casual.Id, "Lost", 12, false);
            p.AcknowledgeRewardPresentation(casual.Id);
            Check(p.ClassicLadder.StarIndex == classicStars && p.ClassicCasualHistory.Count == 1 && p.CasualHistory.Count == 0, "casual isolation");
            LocalProfile.NpcLegendNumber = (rating, count) => count + 1;
            try { Check(p.ClassicLegendNumber == p.ClassicRankedHistory.Count + 1, "Classic Legend field epoch"); }
            finally { LocalProfile.NpcLegendNumber = null; }
            var pool = FairPackRules.Eligible(FairPackRules.Classic, FairPackRules.RuleVersion);
            Check(pool.Count == 249 && pool.All(c => LocalDecks.IsLegalClassicCard(c.Id) && c.Rarity != Rarity.FREE), "Classic pack pool");
            int gold = p.Gold;
            Check(p.PackCounters.All(row => row.PackType != FairPackRules.Classic), "old save needs no Classic counters until first opening");
            var request = Guid.NewGuid().ToString();
            p.Purchase("pack-classic", 1, 100, request);
            p.Purchase("pack-classic", 1, 100, request);
            Check(p.Gold == gold - 100, "idempotent pack purchase");
            p.CommitChange(next => { next.UnopenedPacks.Add(new LocalPackCount { PackType = FairPackRules.Legacy, Count = 1 }); return true; });
            var stacks = NativeUIProjection.ProjectedPackStacks(p.PackInventory.Select(row => (row.PackType, row.Count)).ToArray(), null, 0, false);
            Check(stacks.Single(s => s.boosterId == 23).count == 1 && stacks.Single(s => s.boosterId == 1).count > 0,
                "old Legacy and purchased Classic packs are both visible");
            var pack = p.OpenPack(NativeUIProjection.PackTypeForBooster(1));
            Check(p.PackInventory.Single(row => row.PackType == FairPackRules.Legacy).Count == 1,
                "opening Classic first keeps the Legacy inventory");
            p.OpenPack(NativeUIProjection.PackTypeForBooster(23));
            Check(pack.Cards.Count == 5 && pack.Cards.All(c => pool.Any(row => row.Id == c.Id)), "open Classic pack");
            string craft = pool.First(c => c.Rarity == Rarity.COMMON && p.OwnedCount(c.Id) == 0).Id;
            var ledger = new LocalCraftingLedger(p);
            Check(ledger.CommitBatch(craft, CraftDirection.Craft, 1, 0).Ok && ledger.CommitBatch(craft, CraftDirection.Disenchant, 1, 1).Ok, "Classic crafting");
            Check(ledger.CommitBatch(craft, CraftDirection.Craft, 1, 0).Ok && LocalCrafting.CommitUpgrade(p, craft, 1, 1, 0).Ok && p.OwnedCount(craft, 1) == 1, "Classic Golden upgrade");
            unseenClassic = craft;
            p.CommitChange(next => {
                if (!next.UnseenCards.Any(row => row.Id == craft && row.Premium == 1))
                    next.UnseenCards.Add(new LocalCardSeen { Id = craft, Premium = 1, Seen = 0 });
                return true;
            });
            Check(p.UnseenCards.Any(row => row.Id == craft && row.Premium == 1), "fixture has a Classic Golden NEW marker");

            var code = NativeDeckCodeImport.Plan(starter.Hero, "Classic code", null,
                starter.CardIds.GroupBy(id => id).Select(group => (group.Key, group.Count())), null, classic: true);
            Check(code.IsClassic && code.Dropped == 0 && code.Cards.Count == 30, "Classic deck code admits all 30 cards");
            var imported = p.CreateDraftFromCode(code.Name, code.Hero, code.Cards, code.Sideboards, code.IsClassic);
            Check(imported.Format == LocalProfile.ClassicFormat && p.IsDeckComplete(imported.Id),
                "Classic code creates a complete Classic draft");

            var classicRecipes = LocalShop.Default.Recipes.Where(r => r.IsClassic).ToArray();
            Check(classicRecipes.Length == 12
                && classicRecipes.Count(r => r.Tag == "meta") == 9
                && classicRecipes.Count(r => r.Tag == "fan") == 3
                && LocalDecks.ClassicHeroes.All(hero => classicRecipes.Any(r => r.Tag == "meta" && r.Hero == hero)),
                "twelve curated 2014 Classic shop recipes cover all nine classes");
            p.CommitChange(next => { next.GoldBalance = 50000; return true; });
            int classicDeckPrice = p.PurchasePrice("deck-classic-zoo-warlock");
            Check(classicDeckPrice > 100, "Classic ready-made deck prices missing VAN_ cards plus recipe");
            var deckReceipt = p.Purchase("deck-classic-zoo-warlock", 1, classicDeckPrice, "classic-shop-deck-1");
            Check(deckReceipt.Granted.DeckId.HasValue
                && deckReceipt.Granted.RecipeId == "classic-zoo-warlock"
                && deckReceipt.Granted.Cards.Count > 0
                && deckReceipt.Granted.Cards.All(c => c.CardId.StartsWith("VAN_", StringComparison.Ordinal)),
                "Classic shop deck grants only VAN_ cards and a saved deck");
            var boughtClassic = p.GetDraft(deckReceipt.Granted.DeckId.Value);
            Check(boughtClassic != null
                && boughtClassic.Format == LocalProfile.ClassicFormat
                && boughtClassic.SourceRecipeId == "classic-zoo-warlock"
                && boughtClassic.Cards.Count == 30
                && p.IsDeckComplete(boughtClassic.Id),
                "purchased Classic shop deck is saved as a complete Classic deck");
            var boughtSnapshot = LocalProfile.LedgerDeck(boughtClassic.Name, boughtClassic.Hero, boughtClassic.Cards, boughtClassic.Sideboards, true, boughtClassic.Format);
            NativeUIProjection.ValidateStart(p, "custom:" + boughtClassic.Id, boughtSnapshot, true);
            var boughtMatch = new NativeMatch((_, __) => { }, boughtSnapshot, starters[0].Id, 19);
            boughtMatch.Start();
            Check(boughtMatch.Game.FormatType == FormatType.FT_CLASSIC, "purchased Classic shop deck plays a Classic match");
            var zooRecipe = LocalShop.Default.Recipe("classic-zoo-warlock");
            var zooBuilt = LocalShop.Default.Library.BuildDeck(zooRecipe, _ => 2).Deck;
            var zooInput = new LocalCustomDeck { Name = zooBuilt.Name, Hero = zooBuilt.Hero, Cards = zooBuilt.CardIds.ToList() };
            var zooDeduped = p.SaveDeckFromRecipe("classic-zoo-warlock", zooInput);
            Check(zooDeduped.Id == boughtClassic.Id && zooDeduped.Format == LocalProfile.ClassicFormat,
                "Classic 2-arg SaveDeckFromRecipe deduplicates against existing Classic recipe deck");
            p.DeleteDraft(boughtClassic.Id);
            var zooAllocated = p.SaveDeckFromRecipe("classic-zoo-warlock", zooInput);
            Check(zooAllocated.Format == LocalProfile.ClassicFormat && zooAllocated.SourceRecipeId == "classic-zoo-warlock" && zooAllocated.Cards.Count == 30,
                "Classic 2-arg SaveDeckFromRecipe allocates a new Classic-format deck");
        }
        using (var p = new LocalProfile(path, options)) {
            Check(p.IsClassicPreferred && !p.PrefersCasual && p.GetDraft(draftId).Format == LocalProfile.ClassicFormat &&
                p.IsDeckComplete(draftId) && p.ClassicLadder.StarIndex == classicStars && p.Ladder.StarIndex == standardStars &&
                p.FeatsSnapshot().ClassicLegendDeck.Cards.SequenceEqual(starter.CardIds), "persisted Classic profile");
        }
        string v18Path = Path.Combine(Path.GetDirectoryName(path), "v18.xml");
        var v18 = XDocument.Load(path);
        v18.Root.Element("Version").Value = "18";
        v18.Save(v18Path);
        var v18Bytes = File.ReadAllBytes(v18Path);
        using (var upgraded = new LocalProfile(v18Path, options))
            Check(upgraded.IsClassicPreferred && upgraded.GetDraft(draftId).Format == LocalProfile.ClassicFormat &&
                XDocument.Load(v18Path).Root.Element("Version").Value == "19", "V18 upgrades with Classic preference and decks intact");
        Check(File.ReadAllBytes(v18Path + ".v18.bak").SequenceEqual(v18Bytes), "V18 migration saves a byte-exact backup");

        foreach (var cause in new[] { "catalog", "ui" }) {
            string copy = Path.Combine(Path.GetDirectoryName(path), cause + ".xml");
            File.Copy(path, copy);
            int packs;
            using (var p = new LocalProfile(copy, options)) {
                if (cause == "catalog") p.BeginNativePack(FairPackRules.Classic);
                else p.Begin(starter.Id, starters[0].Id, 17, null, null, null, CasualRules.ClassicRanked);
                packs = p.PackInventory.Where(row => row.PackType == FairPackRules.Classic).Sum(row => row.Count);
            }
            var before = XDocument.Load(copy);
            var command = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (string arg in new[] { typeof(Program).Assembly.Location, "--classic-fallback", copy, cause }) command.ArgumentList.Add(arg);
            if (cause == "catalog") command.Environment.Remove("SOLOSTONE_CLASSIC_MATCH_CACHE");
            using var child = System.Diagnostics.Process.Start(command);
            child.WaitForExit();
            Check(child.ExitCode == 0, "Standard fallback in a fresh process: " + cause);
            using var restored = new LocalProfile(copy, options);
            Check(restored.GetDraft(draftId).Cards.SequenceEqual(starter.CardIds) && restored.IsDeckComplete(draftId)
                && restored.ClassicLadder.StarIndex == classicStars && restored.IsClassicPreferred
                && restored.PackInventory.Single(row => row.PackType == FairPackRules.Classic).Count == packs
                && restored.RankedHistory.Count == 3 && !restored.PackRevealPending && restored.Pending == null,
                "Classic and new Standard progress coexist after support returns");
            Check(restored.UnseenCards.Any(row => row.Id == unseenClassic && row.Premium == 1),
                "Standard fallback preserves the Classic Golden NEW marker");
            var after = XDocument.Load(copy);
            foreach (string field in new[] { "Collection", "CustomDecks", "ClassicLadderState", "ClassicLegendDeck", "PackCounters", "Purchases" })
                Check(before.Root.Element(field) != null && XNode.DeepEquals(before.Root.Element(field), after.Root.Element(field)),
                    "fallback preserves saved " + field);
        }
        var corrupt = XDocument.Load(path);
        corrupt.Descendants("ClassicLadderState").Single().Element("StarIndex").Value = "7";
        corrupt.Save(path);
        bool rejected = false;
        try { using var invalid = new LocalProfile(path, options); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "corrupt Classic ladder rejected on load");
        Console.WriteLine("PASS Classic decks, ladder, milestones, packs, crafting and reload");
    }

    private static void ClassicFallback(string path, string cause)
    {
        if (cause == "catalog") {
            var partial = new SabberStoneCore.Loader.InstalledClassicDefinitions();
            partial.AddCard(42, "VAN_fixture", "fixture", "");
            ClassicCompatibility.CheckCatalog(partial.Install);
        } else {
            var rows = ClientBindings.ReadRows(typeof(Program).Assembly.GetManifestResourceStream("classic-bindings.txt"));
            const string picker = "M\tAssembly-CSharp\tDeckPickerTrayDisplay\tOnFormatTypePickerPopupEvent\t(System.String)";
            var stripped = new ClientBindings.Client { Type = (assembly, name) => null };
            var blockers = ClientBindings.CheckFeatures(new[] { picker }, stripped, rows, (feature, reason) => {
                if (feature == "mode") ClassicCompatibility.Disable(reason);
            });
            Check(blockers.Count == 0, "missing Classic picker permits shared startup");
        }
        Check(!ClassicCompatibility.Enabled && LocalDecks.ClassicStarters.Count == 0 && !FairPackRules.IsKnown(FairPackRules.Classic),
            "Classic is unavailable before engine and profile initialization");
        using var p = new LocalProfile(path, new ProfileOptions { InfiniteDust = true });
        p.RecoverInterrupted();
        p.SetPreferredPlayMode(false, false);
        Check(!p.HasPendingMatch && !p.PackRevealPending && !p.CustomDecks.Any(d => d.Format == LocalProfile.ClassicFormat)
            && !p.OwnedCards.Any(c => c.Id.StartsWith("VAN_")) && !p.PackInventory.Any(row => row.PackType == FairPackRules.Classic)
            && !LocalShop.Default.Products.Any(product => product.IsClassicOffer)
            && !LocalShop.Default.Recipes.Any(recipe => recipe.IsClassic), "dormant items stay out of native projections");
        var deck = LocalDecks.Get("mage");
        var match = new NativeMatch((_, __) => { }, deck, "priest", 17);
        match.Start();
        Check(!match.IsClassic && match.Game.PoolFormat == SabberStoneCore.Config.GenerationFormat.Standard && match.Game.Player1.DeckZone.Count > 0, "Standard game starts with its deck");
        Check(match.Game.Process(SabberStoneCore.Tasks.PlayerTasks.ConcedeTask.Any(match.Game.Player2)), "Standard match accepts the opponent concession");
        var standard = p.Begin("mage", "priest", 17);
        p.Settle(standard.Id, "Won", 12, false);
        p.AcknowledgeRewardPresentation(standard.Id);
    }
}
