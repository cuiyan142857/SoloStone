using System;
using System.Collections.Generic;
using System.Linq;

// The class-card source the run rules ship with: NativeRunModes and tests/runs both hand it to RunAdmission.Evaluate, so
// the plugin's class pools and the suite's are the same cards. Every deckable Wild collectible card of a class, one id per
// name (a reprint shares its original's name). Cards.IsFormatLegal(c, FormatType.FT_WILD) keeps playable Hero cards (the
// Death Knights) while excluding base hero portraits and hero skins (HERO* ids; skins are never collectible) and Classic
// VAN_ cards (legal in the Classic format only), so no extra filtering is needed here.
public static class RunClassCards
{
    public static IEnumerable<string> ClassCards(string cardClass) =>
        SabberStoneCore.Model.Cards.All.Where(c =>
            SabberStoneCore.Model.Cards.IsFormatLegal(c, SabberStoneCore.Enums.FormatType.FT_WILD)
            && c.Class.ToString() == cardClass)
#if ENGINE_SOURCE
            .Where(SabberStoneCore.Model.OfflinePoolPolicy.Load().AllowsCard)
#endif
            .GroupBy(c => c.Name).Select(g => g.Select(c => c.Id).OrderBy(id => id, StringComparer.Ordinal).First())
            .OrderBy(id => id, StringComparer.Ordinal).ToList();
}
