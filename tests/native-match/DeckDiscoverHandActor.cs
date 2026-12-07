using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using PegasusGame;
using SabberStoneCore.Actions;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Decisions;
using SabberStoneCore.Model.Entities;
using SabberStoneCore.Tasks.PlayerTasks;
using EngineEntity = SabberStoneCore.Model.Entities.Entity;
using EngineZone = SabberStoneCore.Enums.Zone;

internal static partial class Program
{
    // Reproduces a playtest bug from 2026-10-24: after Xavius (and Tracking) the chosen card showed as an empty slot in
    // the hand and could not be played. Discover-from-deck used to offer the real deck cards; the client loads a hand
    // actor for every offered card, so the later draw reused that actor and then destroyed it. Offers are now
    // chooser-private SETASIDE proxies linked to the hidden deck originals, and the answer maps back to the
    // original, which is drawn normally. Opponent view: only nameless proxy ids may appear, never deck ids.
    private static void DeckDiscoverHandActor()
    {
        LegacyTrackingOffers();
        var failures = new List<string>();
        foreach (string cardId in new[] { "EDR_856", "CORE_DS1_184", "JAIL_734", "TLC_515", "TIME_701" })
        foreach (bool opponent in new[] { false, true })
        foreach (bool fullHand in cardId == "EDR_856" ? new[] { false, true } : new[] { false })
        {
            string label = cardId + (opponent ? " opponent" : " owner") + (fullHand ? " full-hand" : "");
            void Expect(bool ok, string message) { if (!ok) failures.Add(label + ": " + message); }
            var capture = new Capture();
            var match = new NativeMatch(capture.Send, Cards.HeroCard(CardClass.ROGUE),
                Enumerable.Repeat(Cards.FromId("CS2_182"), 30), 1337);
            match.Start();
            match.SendChoices(capture.Last<EntityChoices>(17).Id, new List<int>());
            if (opponent)
            {
                InvokeProcess(match, EndTurnTask.Any(match.Game.Player1));
                FlushFieldHistory(match);
            }
            var game = match.Game; var owner = game.CurrentPlayer;
            owner.BaseMana = 10; owner.UsedMana = 0;
            foreach (var old in owner.HandZone.Concat(owner.DeckZone).ToArray())
                owner.SetasideZone.Add(old.Zone.Remove(old));
            var deck = new[] { "EDR_852", "CS2_182", "CS2_200" }
                .Select(id => EngineEntity.FromCard(owner, Cards.FromId(id), zone: owner.DeckZone)).ToArray();
            var source = Generic.DrawCard(owner, Cards.FromId(cardId));
            FlushFieldHistory(match);
            int start = capture.Packets.Count;
            if (!opponent)
            {
                typeof(NativeMatch).GetMethod("SendHumanOptions", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(match, null);
                var options = capture.Last<AllOptions>(14);
                int play = options.Options.FindIndex(o => o.MainOption?.Id == source.Id);
                Check(play >= 0, label + " native play option");
                match.SendOption(options.Id, play, 0, -1, source is SabberStoneCore.Model.Entities.Minion ? 1 : 0);
            }
            else
            {
                InvokeProcess(match, owner.Options().First(t => t.PlayerTaskType == PlayerTaskType.PLAY_CARD && t.Source?.Id == source.Id));
                FlushFieldHistory(match);
            }
            var offers = owner.Choice.Choices.ToArray();
            Check(offers.Length == 3, label + " three offers");
            // Sweet Dreams deliberately returns its pick to DECK; select an ordinary hand delivery.
            int selected = offers.First(id => cardId != "EDR_856"
                || game.IdEntityDic[game.IdEntityDic[id][GameTag.DARK_GIFT_ENTITY]].Card.Id != "EDR_100t8");
            var chosen = deck.Single(c => c.Card.Id == game.IdEntityDic[selected].Card.Id);
            int offeredGift = chosen[GameTag.DARK_GIFT_ENTITY];
            var before = DeckDiscoverWireState(DeckDiscoverWireHistory(capture, 0));
            EntityChoices choice = null;
            if (!opponent)
            {
                choice = capture.Last<EntityChoices>(17);
                Check(choice.Entities.Count == offers.Length && choice.ChoiceType == 2 && choice.CountMin == 1 && choice.CountMax == 1,
                    label + " mandatory native GENERAL prompt");
                Expect(choice.Entities.Select((id, i) => before.TryGetValue(id, out var state) && state.Card == game.IdEntityDic[offers[i]].Card.Id).All(ok => ok),
                    "every choice actor must have its named identity before the choice packet");
            }
            if (fullHand)
            {
                while (owner.HandZone.Count < 10) Generic.DrawCard(owner, Cards.FromId("CS2_182"));
                FlushFieldHistory(match);
            }
            if (!opponent && cardId == "EDR_856")
            {
                var pending = DeckDiscoverWireState(DeckDiscoverWireHistory(capture, 0));
                Expect(offers.All(id => pending[game.IdEntityDic[id][GameTag.DARK_GIFT_ENTITY]].Card
                    == game.IdEntityDic[game.IdEntityDic[id][GameTag.DARK_GIFT_ENTITY]].Card.Id),
                    "gift identities stay visible throughout the pending choice");
            }
            int answerStart = capture.Packets.Count;
            if (!opponent) match.SendChoices(choice.Id, new List<int> { choice.Entities[Array.IndexOf(offers, selected)] });
            else
            {
                // The NPC answers through the bot's own task path (NativeMatch.Process -> AnswerDecision).
                InvokeProcess(match, ChooseTask.Pick(owner, selected));
                FlushFieldHistory(match);
            }
            Check(fullHand ? chosen.Zone == owner.GraveyardZone && owner.HandZone.Count == 10
                : owner.HandZone.Contains(chosen) && owner.LastCardDrawn == chosen.Id, label + " draws/burns original deck entity");
            Check(deck.Where(c => c != chosen).All(c => c.Zone == owner.DeckZone), label + " unchosen originals remain in DECK");
            var answer = DeckDiscoverWireHistory(capture, answerStart);
            var all = DeckDiscoverWireHistory(capture, 0);
            var after = DeckDiscoverWireState(all);
            var destination = fullHand ? EngineZone.GRAVEYARD : EngineZone.HAND;
            int hand = answer.FindIndex(e => IsZone(e, chosen.Id, destination)
                || fullHand && e.HasShowEntity && e.ShowEntity.Entity == chosen.Id && SnapshotTag(e, GameTag.ZONE) == (int)destination);
            Check(hand >= 0, label + " native " + destination + " transition");
            if (!opponent || fullHand)
            {
                Expect(answer.Take(hand + 1).Any(e => (e.HasFullEntity || e.HasShowEntity) && SnapshotEntity(e) == chosen.Id
                    && SnapshotName(e) == chosen.Card.Id && (fullHand || SnapshotTag(e, GameTag.ZONE) == (int)destination)),
                    "chosen original needs named reveal before/as it enters " + destination);
                Expect(after[chosen.Id] == (chosen.Card.Id, (int)destination), "chosen entity must end named in " + destination);
            }
            else
            {
                // Retail shows the opponent's choice as card backs: ids of nameless SETASIDE actors only, never deck ids.
                var opposing = capture.Packets.Skip(start).Where(p => p.Id == 17).Select(p => (EntityChoices)p.Message).ToList();
                Expect(opposing.Count == 1 && opposing[0].PlayerId == owner.PlayerId && opposing[0].Entities.Count == offers.Length,
                    "opponent choice is shown once, as the chooser's backs");
                Expect(opposing.SelectMany(c => c.Entities).All(id => !deck.Any(c => c.Id == id) && after.TryGetValue(id, out var shown) && shown.Card == ""),
                    "opposing choice actors are nameless and never real deck entities");
                Expect(capture.Packets.Skip(start).Any(p => p.Id == 13 && ((EntitiesChosen)p.Message).PlayerId == owner.PlayerId
                    && ((EntitiesChosen)p.Message).ChooseEntities.Id == opposing[0].Id), "opponent choice is concealed by EntitiesChosen");
                Expect(all.Where(e => deck.Any(c => c.Id == SnapshotEntity(e))).All(e => string.IsNullOrEmpty(SnapshotName(e))),
                    "opponent never sees original deck/hand identities");
                Expect(all.Where(e => offers.Contains(SnapshotEntity(e))).All(e => string.IsNullOrEmpty(SnapshotName(e))),
                    "opponent never sees offered identities");
                Expect(after[chosen.Id] == ("", (int)EngineZone.HAND), "opponent sees chosen card hidden in HAND");
            }
            if (!opponent)
            {
                Expect(choice.Entities.All(id => before[id].Zone == (int)EngineZone.SETASIDE && !deck.Any(c => c.Id == id)),
                    "native choice uses separate SETASIDE actors, never real deck IDs");
                int chosenProxy = choice.Entities[Array.IndexOf(offers, selected)];
                Expect(choice.Entities.All(id => !owner.HandZone.Any(c => c.Id == id) && after[id].Zone == (id == chosenProxy
                    ? (int)EngineZone.REMOVEDFROMGAME : (int)EngineZone.SETASIDE)),
                    "offer proxies never enter HAND/PLAY; the chosen proxy is retired so its big card cannot linger");
                Expect(answer.Count(e => IsZone(e, chosenProxy, EngineZone.REMOVEDFROMGAME)) == 1
                    && answer.FindIndex(e => IsZone(e, chosenProxy, EngineZone.REMOVEDFROMGAME)) > hand,
                    "chosen proxy retires once, after the original's " + destination + " transition");
                var offeredHistory = DeckDiscoverWireHistory(capture, start).TakeWhile(e => !IsZone(e, chosen.Id, destination)).ToList();
                for (int i = 0; i < offers.Length; i++)
                {
                    int id = choice.Entities[i];
                    if (deck.Any(c => c.Id == offers[i]))
                        Expect(offeredHistory.Any(e => e.HasFullEntity && SnapshotEntity(e) == id
                            && SnapshotTag(e, GameTag.LINKED_ENTITY) == offers[i]
                            && SnapshotTag(e, GameTag.CREATOR) == choice.Source), "proxy links original and creator");
                    if (cardId == "EDR_856")
                        Expect(offeredHistory.Any(e => e.HasFullEntity && SnapshotEntity(e) == id
                            && SnapshotTag(e, GameTag.DARK_GIFT_ENTITY) == game.IdEntityDic[offers[i]][GameTag.DARK_GIFT_ENTITY]),
                            "proxy displays original's Dark Gift");
                }
                Expect(capture.Last<EntitiesChosen>(13).ChooseEntities.Entities.Single() == choice.Entities[Array.IndexOf(offers, selected)],
                    "native answer acknowledges proxy ID");
            }
            Expect(all.Where(e => deck.Any(c => c.Id == SnapshotEntity(e) && (!fullHand || c != chosen)) && SnapshotTag(e, GameTag.ZONE) == (int)EngineZone.DECK)
                .All(e => string.IsNullOrEmpty(SnapshotName(e))), "originals never named in DECK on either connection");
            foreach (var rejected in deck.Where(c => c != chosen))
                Expect(after[rejected.Id] == ("", (int)EngineZone.DECK),
                    "unchosen entity " + rejected.Id + " must end hidden in DECK");
            if (cardId == "EDR_856")
            {
                var gift = game.IdEntityDic.Values.OfType<SabberStoneCore.Model.Entities.Enchantment>()
                    .Single(e => e.Target == chosen && e.Creator?.Id == offeredGift);
                Expect(answer.Any(e => (e.HasFullEntity || e.HasShowEntity) && SnapshotEntity(e) == gift.Id
                    && (opponent || fullHand ? SnapshotName(e) == "" : SnapshotName(e) == gift.Card.Id
                        && SnapshotTag(e, GameTag.ATTACHED) == chosen.Id)), "gift attachment identity/target obeys owner privacy");
            }
            DumpDrawHistory(label.Replace(' ', '-'), capture, start);
            DumpDeckDiscoverPackets(label.Replace(' ', '-'), capture, start);
            capture.SerializeAll();
            Console.WriteLine($"CHECK {label}: source={source.Id} offers={string.Join(",", offers)} chosen={chosen.Id}; hand reveal/privacy checked");
        }
        Check(failures.Count == 0, string.Join("\n", failures));
    }

    private static List<PowerHistoryData> DeckDiscoverWireHistory(Capture capture, int cursor)
    {
        var result = new List<PowerHistoryData>();
        foreach (var packet in capture.Packets.Skip(cursor).Where(p => p.Id == 19))
        {
            using var stream = new MemoryStream(); packet.Message.Serialize(stream); stream.Position = 0;
            var wire = new PowerHistory(); wire.Deserialize(stream); result.AddRange(wire.List);
        }
        return result;
    }

    private static void LegacyTrackingOffers()
    {
        var capture = new Capture();
        var encounter = new EncounterSpec {
            PlayerHero = "HERO_05", PlayerStartingHealth = 25,
            PlayerDeck = new[] { "NEW1_022", "EX1_536", "CS2_119", "DS1_185", "DS1_178",
                "EX1_531", "EX1_538", "EX1_539", "NEW1_031", "LOE_105", "EX1_544", "LOE_029" },
            PlayerHand = new[] { "DS1_184" },
            NpcHero = "LOOTA_BOSS_11h", NpcDeck = Enumerable.Repeat("EX1_392", 30).ToArray(),
            NpcStartingHealth = 20, MissionId = 2663, FirstPlayer = 1,
        };
        var match = new NativeMatch(capture.Send, "mage", "warrior", 4242) { Encounter = encounter };
        match.Start();
        match.SendChoices(capture.Last<EntityChoices>(17).Id, new List<int>());
        var owner = match.Game.Player1;
        Check(ReferenceEquals(match.ActiveEncounter, encounter), "legacy Tracking uses the Dungeon Run encounter");
        var tracking = owner.HandZone.Single(card => card.Card.Id == "DS1_184");
        var top = owner.DeckZone.Reverse().Take(3).ToArray();
        var options = capture.Last<AllOptions>(14);
        int play = options.Options.FindIndex(option => option.MainOption?.Id == tracking.Id);
        Check(play >= 0, "legacy Tracking is playable");
        int playStart = capture.Packets.Count;
        match.SendOption(options.Id, play, 0, -1, 0);
        HandDeliveredChoiceWire(capture, match, owner, "legacy Tracking", top, pick: 1, fullHand: false, playStart);
        Console.WriteLine("PASS legacy Tracking presents three named choices and delivers the selected card");

        // The same wire contract for the sibling shapes: a deck too small to fill the choice, a full hand that burns
        // the delivery, Master's Call's Discover-from-deck, and the Classic printing of the same card.
        string[] pool = { "EX1_536", "CS2_119", "DS1_185" };
        HandDeliveredSetasideScenario("Tracking one-card deck", "DS1_184", pool.Take(1).ToArray(), fullHand: false);
        HandDeliveredSetasideScenario("Tracking two-card deck", "DS1_184", pool.Take(2).ToArray(), fullHand: false);
        HandDeliveredSetasideScenario("Tracking full hand", "DS1_184", pool, fullHand: true);
        HandDeliveredSetasideScenario("Master's Call non-all-Beast", "TRL_339",
            new[] { "CS2_182", "CS2_182", "CS2_200" }, fullHand: false);
        VanTrackingChildRun();
        Console.WriteLine("PASS hand-delivered SETASIDE choices: short decks, full hand, Master's Call, Classic printing");
    }

    // A GENERAL choice answered into HAND whose offers are deck cards the source itself moved to SETASIDE (legacy
    // Tracking and its Classic printing, Master's Call): the offers were only ever anonymous actors on the wire, so
    // each needs a named SETASIDE display proxy, the chosen original is delivered by its own entity, and the proxies
    // retire without ever entering HAND.
    private static void HandDeliveredSetasideScenario(string label, string sourceCard, string[] deck, bool fullHand)
    {
        var capture = new Capture();
        var match = new NativeMatch(capture.Send, Cards.HeroCard(CardClass.HUNTER),
            Enumerable.Repeat(Cards.FromId("CS2_182"), 30), 1337);
        match.Start();
        match.SendChoices(capture.Last<EntityChoices>(17).Id, new List<int>());
        var game = match.Game; var owner = game.Player1;
        Check(owner == game.CurrentPlayer, label + ": human starts");
        owner.BaseMana = 10; owner.UsedMana = 0;
        foreach (var old in owner.HandZone.Concat(owner.DeckZone).ToArray())
            owner.SetasideZone.Add(old.Zone.Remove(old));
        foreach (string id in deck) EngineEntity.FromCard(owner, Cards.FromId(id), zone: owner.DeckZone);
        var source = EngineEntity.FromCard(owner, Cards.FromId(sourceCard), zone: owner.HandZone);
        FlushFieldHistory(match);
        typeof(NativeMatch).GetMethod("SendHumanOptions", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(match, null);
        var options = capture.Last<AllOptions>(14);
        int play = options.Options.FindIndex(option => option.MainOption?.Id == source.Id);
        Check(play >= 0, label + ": native play option");
        int playStart = capture.Packets.Count;
        match.SendOption(options.Id, play, 0, -1, 0);
        HandDeliveredChoiceWire(capture, match, owner, label,
            owner.Choice.Choices.Select(id => game.IdEntityDic[id]).ToArray(), pick: 0, fullHand, playStart);
    }

    // The wire contract shared by every hand-delivered SETASIDE choice. Mirrors DeckDiscoverHandActor's own
    // assertions: named proxies before the packet, LINKED_ENTITY/CREATOR links, the chosen original's own HAND (or
    // burn) transition, unchosen proxies that never enter HAND, and the chosen proxy retiring after the delivery.
    // playStart is the packet cursor from before the source was played.
    private static void HandDeliveredChoiceWire(Capture capture, NativeMatch match, Controller owner, string label,
        IPlayable[] offers, int pick, bool fullHand, int playStart)
    {
        var game = match.Game;
        var choice = capture.Last<EntityChoices>(17);
        Check(choice.ChoiceType == 2 && choice.CountMin == 1 && choice.CountMax == 1
            && choice.Entities.Count == offers.Length
            && owner.Choice.Choices.SequenceEqual(offers.Select(card => card.Id)),
            label + ": requires one of its " + offers.Length + " moved cards");
        var all = DeckDiscoverWireHistory(capture, 0);
        var before = DeckDiscoverWireState(all);
        Check(choice.Entities.All(id => before.TryGetValue(id, out var state)
            && state.Zone == (int)EngineZone.SETASIDE
            && offers.Any(card => card.Card.Id == before[id].Card)),
            label + ": names every client offer in SETASIDE before the choice packet");
        Check(choice.Entities.All(id => offers.All(card => card.Id != id))
            && offers.All(card => before[card.Id].Card == ""),
            label + ": only display actors carry card identities");
        var chosen = offers[pick];
        int chosenProxy = choice.Entities[pick];
        var destination = fullHand ? EngineZone.GRAVEYARD : EngineZone.HAND;
        if (fullHand)
        {
            while (owner.HandZone.Count < 10) Generic.DrawCard(owner, Cards.FromId("CS2_182"));
            FlushFieldHistory(match);
        }
        int answerStart = capture.Packets.Count;
        match.SendChoices(choice.Id, new List<int> { chosenProxy });
        var answer = DeckDiscoverWireHistory(capture, answerStart);
        var after = DeckDiscoverWireState(DeckDiscoverWireHistory(capture, 0));
        int hand = answer.FindIndex(e => IsZone(e, chosen.Id, destination)
            || fullHand && e.HasShowEntity && e.ShowEntity.Entity == chosen.Id && SnapshotTag(e, GameTag.ZONE) == (int)destination);
        Check(hand >= 0, label + ": native " + destination + " transition of the chosen original");
        Check(answer.Take(hand + 1).Any(e => (e.HasFullEntity || e.HasShowEntity) && SnapshotEntity(e) == chosen.Id
            && SnapshotName(e) == chosen.Card.Id),
            label + ": chosen original is named before/as it enters " + destination);
        Check((fullHand ? chosen.Zone == owner.GraveyardZone && owner.HandZone.Count == 10
                : owner.HandZone.Contains(chosen))
            && after[chosen.Id] == (chosen.Card.Id, (int)destination),
            label + ": delivers the original to " + destination);
        Check(choice.Entities.Where(id => id != chosenProxy).All(id => after[id].Zone == (int)EngineZone.SETASIDE
            && !owner.HandZone.Any(card => card.Id == id)),
            label + ": unchosen proxies stay in SETASIDE and never enter HAND");
        Check(offers.Where(card => card != chosen).All(card => card.Zone == owner.SetasideZone && after[card.Id].Card == ""),
            label + ": rejected originals stay out of the deck and remain hidden");
        Check(answer.Count(e => IsZone(e, chosenProxy, EngineZone.REMOVEDFROMGAME)) == 1
            && answer.FindIndex(e => IsZone(e, chosenProxy, EngineZone.REMOVEDFROMGAME)) > hand,
            label + ": chosen proxy retires once, after the original's " + destination + " transition");
        Check(capture.Last<EntitiesChosen>(13).ChooseEntities.Entities.Single() == chosenProxy,
            label + ": native answer acknowledges the proxy ID");
        var offeredHistory = DeckDiscoverWireHistory(capture, playStart)
            .TakeWhile(e => !IsZone(e, chosen.Id, destination)
                && !(fullHand && e.HasShowEntity && e.ShowEntity.Entity == chosen.Id && SnapshotTag(e, GameTag.ZONE) == (int)destination)).ToList();
        for (int i = 0; i < offers.Length; i++)
            Check(offeredHistory.Any(e => e.HasFullEntity && SnapshotEntity(e) == choice.Entities[i]
                && SnapshotTag(e, GameTag.LINKED_ENTITY) == offers[i].Id
                && SnapshotTag(e, GameTag.CREATOR) == choice.Source),
                label + ": proxy " + i + " carries LINKED_ENTITY and CREATOR");
        Console.WriteLine("CHECK " + label + ": named proxies, own-entity delivery, proxy retirement on the wire");
    }

    // The Classic printing VAN_DS1_184 runs the same legacy Tracking power. Its definitions need the installed
    // Classic catalog, so the scenario runs in a child process with a synthetic schema-2 catalog (the engine's card
    // registry is process-global and cannot be uninstalled).
    private static void VanTrackingChildRun()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath)
        { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--van-tracking-only");
        using var child = System.Diagnostics.Process.Start(start);
        string output = child.StandardOutput.ReadToEnd(), error = child.StandardError.ReadToEnd();
        Check(child.WaitForExit(120000) && child.ExitCode == 0, "classic VAN Tracking child run:\n" + output + error);
    }

    private static void VanTrackingOffers()
    {
        var path = Path.GetTempFileName();
        try
        {
            var root = new XElement("ClassicCatalog", new XAttribute("schema", "2"));
            for (int i = 0; i < 503; i++)
            {
                bool tracking = i == 0;
                string id = tracking ? "VAN_DS1_184" : i == 502 ? "VAN_EX1_tk9" : $"VAN_fixture_{i}";
                root.Add(new XElement("Entity", new XAttribute("CardID", id), new XAttribute("ID", 990000 + i),
                    CatalogTag(GameTag.CARD_SET, 1646),
                    CatalogTag(GameTag.CARDTYPE, tracking ? (int)CardType.SPELL : (int)CardType.MINION),
                    CatalogTag(GameTag.CLASS, tracking ? (int)CardClass.HUNTER : (int)CardClass.NEUTRAL),
                    tracking ? CatalogTag(GameTag.COST, 1) : CatalogTag(GameTag.ATK, 1),
                    tracking ? CatalogTag(GameTag.HEALTH, 0) : CatalogTag(GameTag.HEALTH, 3),
                    CatalogTag(GameTag.COLLECTIBLE, i < 382 ? 1 : 0)));
            }
            root.Save(path);
            SabberStoneCore.Loader.InstalledClassicDefinitions.InstallCache(path, (_, _) => true);
            ClassicCompatibility.Disable("synthetic catalog: classic profile features are not under test here");
            var printing = Cards.FromId("VAN_DS1_184");
            Check(printing.Implemented, "synthetic catalog binds VAN_DS1_184 to the base Tracking power");
            HandDeliveredSetasideScenario("classic VAN Tracking", "VAN_DS1_184",
                new[] { "CS2_182", "CS2_200", "CS2_118" }, fullHand: false);
            Console.WriteLine("PASS classic VAN_DS1_184 Tracking presents named choices through proxies");
        }
        finally { File.Delete(path); }
    }

    private static XElement CatalogTag(GameTag tag, int value) =>
        new XElement("Tag", new XAttribute("enumID", (int)tag), new XAttribute("value", value));

    private static Dictionary<int, (string Card, int Zone)> DeckDiscoverWireState(IEnumerable<PowerHistoryData> rows)
    {
        var state = new Dictionary<int, (string Card, int Zone)>();
        foreach (var row in rows)
        {
            int id = SnapshotEntity(row);
            if (id != 0)
            {
                var snapshot = row.HasFullEntity ? row.FullEntity : row.HasShowEntity ? row.ShowEntity : row.ChangeEntity;
                var zone = snapshot.Tags.LastOrDefault(t => t.Name == (int)GameTag.ZONE);
                state[id] = (snapshot.Name, zone?.Value ?? state.GetValueOrDefault(id).Zone);
            }
            if (row.HasHideEntity) state[row.HideEntity.Entity] = ("", row.HideEntity.Zone);
            if (row.HasTagChange && row.TagChange.Tag == (int)GameTag.ZONE)
                state[row.TagChange.Entity] = (state.GetValueOrDefault(row.TagChange.Entity).Card ?? "", row.TagChange.Value);
        }
        return state;
    }

    private static void DumpDeckDiscoverPackets(string label, Capture capture, int cursor)
    {
        string root = Environment.GetEnvironmentVariable("HS_DRAW_HISTORY_OUTPUT");
        if (string.IsNullOrEmpty(root)) return;
        string directory = Path.Combine(root, label);
        Directory.CreateDirectory(directory);
        var rows = new List<string>();
        foreach (var (packet, i) in capture.Packets.Skip(cursor).Select((packet, i) => (packet, i)))
        {
            using (var stream = File.Create(Path.Combine(directory, $"packet-{i}-{packet.Id}.bin"))) packet.Message.Serialize(stream);
            rows.Add($"{i}: packet={packet.Id} " + (packet.Message is EntityChoices choices
                ? $"CHOICES id={choices.Id} source={choices.Source} hideChosen={choices.HideChosen} entities={string.Join(",", choices.Entities)}"
                : packet.Message is EntitiesChosen chosen ? $"CHOSEN id={chosen.ChooseEntities.Id} entities={string.Join(",", chosen.ChooseEntities.Entities)}"
                : packet.Message.GetType().Name));
        }
        File.WriteAllLines(Path.Combine(directory, "packets.txt"), rows);
    }
}
