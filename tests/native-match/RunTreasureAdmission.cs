using System;
using System.Collections.Generic;
using System.Linq;
using PegasusGame;
using SabberStoneCore.Actions;
using SabberStoneCore.Model;
using SabberStoneCore.Tasks.PlayerTasks;
using Minion = SabberStoneCore.Model.Entities.Minion;
using SabberStoneCore.Enums;

internal static partial class Program
{
    private static void TrackerFacts()
    {
        var capture = new Capture();
        var match = new NativeMatch(capture.Send, Cards.FromId("HERO_08"), Enumerable.Repeat(Cards.FromId("CS2_182"), 30), 97) { StartingPlayer = 1 };
        match.Start();
        match.SendChoices(capture.Last<EntityChoices>(17).Id, new List<int>());
        var game = match.Game; var me = game.Player1; var them = game.Player2;
        var original = me.HandZone.First(card => card.Card.Id == "CS2_182");
        var wisp = HandProgressRules.TransformHeld(original, Cards.FromId("CS2_231"));
        Check(wisp.Id == original.Id && game.Process(PlayCardTask.Any(me, wisp)), "play transformed starting card without changing entity id");
        // An in-place deck transform (like Envoy of the Glade) drawn afterwards must not credit Drawn to the original card.
        int drawnBeforeDeckTransform = match.CardStats.Drawn.Count;
        var deckCard = me.DeckZone[0];
        Generic.ChangeEntityBlock(me, deckCard, Cards.FromId("CS2_231"), true);
        var drawnDeckCard = Generic.Draw(me, deckCard);
        Check(drawnDeckCard.Id == deckCard.Id && drawnDeckCard.Card.Id == "CS2_231"
            && match.CardStats.Drawn.Count == drawnBeforeDeckTransform,
            "drawing a deck-transformed starting card does not credit Drawn to the original card");
        them.Hero.Card = Cards.FromId(them.BaseClass == CardClass.MAGE ? "HERO_01" : "HERO_08");
        Check(match.CardStats.OpponentClass == them.BaseClass.ToString() && match.CardStats.Played.Count == 0,
            "matchup uses the starting hero class and does not credit the original hand card for the transformed play");

        var ogre = (Minion)SabberStoneCore.Model.Entities.Entity.FromCard(them, Cards.FromId("CS2_200"));
        Generic.SummonBlock(game, ogre, -1, null);
        Check(Generic.TransformBlock(them, Cards.FromId("CS2_tk1"), ogre), "Polymorph fixture");
        var sheep = them.BoardZone.Interactable.Single(m => m.Card.Id == "CS2_tk1");
        Check(Generic.ReturnToHandBlock(them, sheep), "return public Sheep");
        sheep[TemporaryRules.Temporary] = 1;
        // Private returns can rotate the client actor independently of the engine entity.
        var alias = (int)typeof(NativeMatch).GetMethod("NewPrivateReturnId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(match, new object[] { sheep.Id, them.PlayerId });
        var chips = new Dictionary<int, Chip>();
        // Hidden Temporary tags that native transport never exposed must not leak into OpponentHandChips.
        OpponentHandChips.Collect(game, match, chips);
        Check(!chips.ContainsKey(sheep.Id) && chips.TryGetValue(alias, out var hiddenChip) && !hiddenChip.Tags.Contains(ChipTag.Temporary)
            && hiddenChip.Detail.Contains("It is Sheep."), "wire actor keeps last public form without leaking hidden Temporary");
        // Once native transport exposes GHOSTLY on the visible entity, the red Temporary chip appears.
        var clientTags = (Dictionary<int, Dictionary<int, int>>)typeof(NativeMatch)
            .GetField("clientTransportTags", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(match);
        clientTags[sheep.Id] = new Dictionary<int, int> { [(int)GameTag.GHOSTLY] = 1 };
        chips.Clear();
        OpponentHandChips.Collect(game, match, chips);
        Check(!chips.ContainsKey(sheep.Id) && chips.TryGetValue(alias, out var visibleChip) && visibleChip.Tags.Contains(ChipTag.Temporary)
            && visibleChip.Detail.Contains("It is Sheep."), "wire actor shows Temporary when exposed by native transport");
        // Privately transforming an opponent opening-hand card into The Coin must not leak "Coin" onto its chip.
        var realCoin = them.HandZone.Single(c => c.Card.Id == "GAME_005");
        var hiddenNonCoin = them.HandZone.First(c => c.Id != realCoin.Id && c.Id != sheep.Id);
        var transformedCoin = HandProgressRules.TransformHeld(hiddenNonCoin, Cards.FromId("GAME_005"));
        chips.Clear();
        OpponentHandChips.Collect(game, match, chips);
        Check(chips.TryGetValue(realCoin.Id, out var coinChip) && coinChip.Label == "Coin", "real second-player Coin keeps Coin chip");
        Check(chips.TryGetValue(transformedCoin.Id, out var fakeCoinChip) && fakeCoinChip.Label != "Coin",
            "privately transformed opening-hand Coin must not leak Coin chip");
        Console.WriteLine("PASS tracker facts: transformed play/draw, base class, transport-visible Temporary, and hidden Coin privacy");
    }

    private static void RunTreasureAdmission(string onlyCard = null)
    {
        foreach (string id in new[] { "LOOTA_834", "LOOTA_836", "LOOTA_805", "LOOTA_813", "LOOTA_843", "LOOTA_820", "LOOTA_839", "EX1_279" })
        {
            if (onlyCard != null && onlyCard != id) continue;
            bool takeover = id == "EX1_279";
            var encounter = new EncounterSpec {
                PlayerHero = "HERO_08", PlayerDeck = MageRunDeck.Split(','), PlayerStartingHealth = 25,
                PlayerHand = new[] { id }, NpcHero = takeover ? "LOOTA_BOSS_15h" : "LOOTA_BOSS_18h",
                NpcDeck = GiantRatDeck.Split(','), NpcBoard = new[] { "CS2_120", "CS2_171" },
                NpcCoin = false, FirstPlayer = 1, MissionId = 2663,
            };
            var capture = new Capture();
            var match = new NativeMatch(capture.Send, "warrior", "warrior", 4242) {
                Encounter = encounter, DebugScenario = DebugScenario.Parse("humanMana=10\nhumanSeat=first"), BotTrace = _ => { },
            };
            match.Start();
            Check(match.PlayerDeckName == "Dungeon Run", "run tracker must not display the placeholder Warrior deck");
            match.SendChoices(capture.Last<EntityChoices>(17).Id, new List<int>());

            var game = match.Game;
            var human = game.Player1;
            var boss = game.Player2;
            var card = human.HandZone.Single(other => other.Card.Id == id);
            var minion = boss.BoardZone.First();
            int hand = human.HandZone.Count;
            var previousDeck = human.DeckZone.Select(other => other.Id).ToHashSet();
            if (takeover)
            {
                boss.Hero.Damage = boss.Hero.BaseHealth - 10;
                FlushFieldHistory(match);
            }
            var options = capture.Last<AllOptions>(14);
            int play = options.Options.FindIndex(option => option.MainOption?.Id == card.Id);
            Check(play >= 0, "run admission offers " + id);
            int target = takeover ? boss.Hero.Id : id is "LOOTA_805" or "LOOTA_813" ? minion.Id : 0;
            match.SendOption(options.Id, play, target, -1, 0);

            bool resolved = id switch {
                "LOOTA_834" => human.HandZone.Count == hand + 2,
                "LOOTA_836" => human.HandZone.IsFull,
                "LOOTA_805" => minion.Controller == human,
                "LOOTA_813" => human.BoardZone.Any(copy => copy.Card.Id == minion.Card.Id && copy.Id != minion.Id),
                "LOOTA_843" => boss.BoardZone.IsEmpty && human.DeckZone.Any(shuffled => shuffled.Card.Id == id),
                "LOOTA_820" => human.DeckZone.Any(redealt => !previousDeck.Contains(redealt.Id)),
                "LOOTA_839" => human.BoardZone.Count > 0,
                "EX1_279" => game.State == State.RUNNING && boss.Hero.Card.Id == "LOOTA_BOSS_32h"
                    && game[GameTag.MISSION_EVENT] == 103,
                _ => false,
            };
            Check(resolved, "the run admission fixture exercises " + id);
            AdmitFixture("dungeon-run", id, human.PlayerId, capture.HistorySnapshots(), game);
        }
    }
}
