using System.Xml.Linq;
using SabberStoneCore.Config;
using SabberStoneCore.Enums;
using SabberStoneCore.Loader;
using SabberStoneCore.Model;

internal static class SyntheticCatalog
{
    internal static void Run()
    {
        var path = Path.GetTempFileName();
        try {
            var root = new XElement("ClassicCatalog", new XAttribute("schema", 2));
            string[] minions = "CS2_118 CS2_119 CS2_120 CS2_121 CS2_125 CS2_131 CS2_168 CS2_171 CS2_172 CS2_179 CS2_182 CS2_200 CS2_201 CS2_231 CS2_222".Split(' ');
            for (int i = 0; i < 503; i++) {
                string id = i < minions.Length ? "VAN_" + minions[i]
                    : i == 502 ? "VAN_EX1_tk9" : $"VAN_fixture_{i}";
                root.Add(new XElement("Entity", new XAttribute("CardID", id), new XAttribute("ID", 990000 + i),
                    Tag(GameTag.CARD_SET, 1646), Tag(GameTag.CARDTYPE, (int)CardType.MINION),
                    Tag(GameTag.CLASS, (int)CardClass.NEUTRAL), Tag(GameTag.ATK, 1),
                    Tag(GameTag.HEALTH, 3), Tag(GameTag.COLLECTIBLE, i < 382 ? 1 : 0)));
            }
            root.SetAttributeValue("schema", 3);
            var crocolisk = root.Elements("Entity").Single(e => (string)e.Attribute("CardID") == "VAN_CS2_120");
            crocolisk.SetAttributeValue("base", "CS2_120");
            crocolisk.Elements("Tag").Single(t => (int)t.Attribute("enumID") == (int)GameTag.HEALTH).Attribute("value").Remove();
            root.SetAttributeValue("factsSha256", new string('0', 64));
            root.Save(path);
            try {
                ClassicMatchCatalog.ReadCache(path);
                throw new InvalidOperationException("Classic overlay accepted a different facts hash.");
            }
            catch (InvalidDataException) { }
            root.SetAttributeValue("factsSha256", CardFacts.EmbeddedSha256.Value);
            root.Save(path);
            try {
                InstalledClassicDefinitions.InstallPinnedCache(path, (_, _) => true);
                throw new InvalidOperationException("The explicit Classic cache bypassed the pinned rules.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("do not match HearthSim")) { }
            InstalledClassicDefinitions.InstallCache(path, (_, _) => true);
            var deck = minions.SelectMany(id => Enumerable.Repeat(Cards.FromId("VAN_" + id), 2)).ToList();
            var config = new GameConfig { FormatType = FormatType.FT_CLASSIC,
                Player1Deck = deck.ToList(), Player2Deck = deck.ToList(), SkipMulligan = true };
            var classic = new Game(config);
            var standard = new Game(new GameConfig { FormatType = FormatType.FT_STANDARD });
            var original = Cards.FromId("CS2_120");
            var variant = Cards.FromId("VAN_CS2_120");
            if (variant.Health != original.Health || variant.ATK != 1 || original.ATK != 2 || variant.Cost != 0)
                throw new InvalidDataException("Classic overlay did not inherit, override and omit the expected tags.");
            if (!Cards.IsFormatLegal(variant, FormatType.FT_CLASSIC) ||
                Cards.IsFormatLegal(original, FormatType.FT_CLASSIC) || Cards.IsFormatLegal(variant, FormatType.FT_STANDARD) ||
                ClassicMatchCatalog.Resolve(classic, original) != variant || ClassicMatchCatalog.Resolve(standard, original) != original ||
                !Cards.RandomPool(classic).All.Any(c => c.Id == variant.Id) || Cards.RandomPool(standard).All.Any(c => c.Id == variant.Id))
                throw new InvalidDataException("Synthetic Classic identity, admission or pool isolation failed.");
            Console.WriteLine("PASS synthetic Classic identity, legality and pools");
            classic.StartGame();
            var restored = Game.LoadSnapshot(classic.SaveSnapshot(), config);
            if (restored.PoolFormat != GenerationFormat.Classic || !Cards.RandomPool(restored).All.Contains(variant))
                throw new InvalidDataException("Restoring with the original Classic configuration changed the pool.");
            Console.WriteLine("PASS Classic snapshot with the original configuration");
        }
        finally { File.Delete(path); }
    }

    private static XElement Tag(GameTag tag, int value) =>
        new XElement("Tag", new XAttribute("enumID", (int)tag), new XAttribute("value", value));
}
