using System.Xml.Serialization;

internal static class DungeonRunFeatChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException || error is InvalidOperationException) { return; }
        throw new Exception("Expected rejected Dungeon Run feat operation.");
    }

    internal static void Run(string root)
    {
        const string relative = "data/runs/loot-v1.json";
        string text = File.ReadAllText(Path.Combine(RepoRoot.Find(relative), relative));
        var definition = RunDefinition.Parse(text);
        // This exercises settlement with the shipped roster. The runs suite checks actual card admission.
        var engine = new RunEngine(RunAdmission.Evaluate(definition, _ => true, _ => true));
        Check(definition.Classes.Select(row => row.Class).SequenceEqual(DungeonRunAchievements.Classes.Select(name => name.ToUpperInvariant()))
            && definition.Bosses.Where(row => row.Rounds.Contains(8)).Select(row => row.Id)
                .SequenceEqual(DungeonRunAchievements.Bosses.Select(row => row.Id)), "Dungeon Run feats must cover the shipped classes and final bosses.");

        string path = Path.Combine(root, "dungeon-feats.xml");
        string mage = DungeonRunAchievements.ClassFeat("Mage");
        string firstBoss = DungeonRunAchievements.BossFeat("the-darkness");
        string tie = DungeonRunAchievements.AfterTie;
        string third = DungeonRunAchievements.ThreeClears;
        string allClasses = DungeonRunAchievements.AllClasses;
        string allBosses = DungeonRunAchievements.AllBosses;
        LocalAchievementFeats Feats(LocalProfile profile) => LocalAchievementFeats.Create(profile.Achievements, profile.FeatsSnapshot());
        string[] Earned(LocalProfile profile) => profile.FeatsSnapshot().DungeonRunFeatUnlocks.Select(row => row.Id).ToArray();

        int SeedFor(string cls, string hero, string boss, bool tieFirst)
        {
            for (int seed = 0; seed < 100; seed++)
            {
                var state = engine.Start(cls, hero, seed);
                if (tieFirst) engine.ResolveFight(state, RunFightResult.Tied);
                while (state.Round < 8)
                {
                    if (state.Offer != null) engine.Choose(state, 0);
                    else engine.ResolveFight(state, RunFightResult.Won);
                }
                if (state.NextBoss == boss) return seed;
            }
            throw new Exception("No test seed for " + boss);
        }

        string StageFinal(LocalProfile profile, string cls, string hero, string boss, bool tieFirst = false, bool debugFirst = false)
        {
            var state = profile.StartRun(engine, cls, hero, SeedFor(cls, hero, boss, tieFirst));
            if (tieFirst || debugFirst)
            {
                var fight = profile.BeginRunFight(engine);
                state = profile.ResolveRunFight(engine, fight.Id, tieFirst ? RunFightResult.Tied : RunFightResult.Won, out _,
                    debugFight: debugFirst);
            }
            while (state.Round < 8 || state.Offer != null)
            {
                state = state.Offer != null ? profile.ChooseRunReward(engine, 0)
                    : profile.ResolveRunFight(engine, profile.BeginRunFight(engine).Id, RunFightResult.Won);
            }
            return profile.BeginRunFight(engine).Id;
        }

        LocalProfileData legacy;
        using (var profile = new LocalProfile(path))
        {
            string fight = StageFinal(profile, "MAGE", "HERO_08", "the-darkness", tieFirst: true);
            Check(Earned(profile).Length == 0 && profile.PendingNonMatchAchievementNotice == null, "Ties and individual boss wins must not grant run feats.");
            byte[] before = File.ReadAllBytes(path);
            profile.CommitFailure = stage => { if (stage == "replace") throw new IOException("test fault"); };
            Reject(() => profile.ResolveRunFight(engine, fight, RunFightResult.Won));
            Check(Earned(profile).Length == 0 && profile.PendingNonMatchAchievementNotice == null
                && profile.RunFightUnderway(definition) && File.ReadAllBytes(path).SequenceEqual(before), "Failed final settlement must preserve the fight and queue.");

            profile.CommitFailure = null;
            profile.ResolveRunFight(engine, fight, RunFightResult.Won);
            Reject(() => profile.ResolveRunFight(engine, fight, RunFightResult.Won));
            Check(Earned(profile).SequenceEqual(new[] { mage, firstBoss, tie }) && profile.Achievements.Unlocks.Count == 0
                && profile.History.Count == 0, "One clear must credit class, final boss and tie once without touching the old ledger.");
            var feats = Feats(profile);
            Check(feats.Find(mage).Earned && feats.Find(mage).SubcategoryId == "dungeon-run"
                && feats.Find(allClasses).Progress == 1 && feats.Find(allBosses).Progress == 1 && feats.Find(third).Progress == 1,
                "Native Feats must show earned status and aggregate progress.");
            legacy = profile.FeatsSnapshot();
            legacy.DungeonRunFeatUnlocks.Clear();
        }

        using (var profile = new LocalProfile(path))
        {
            var pending = profile.PendingNonMatchAchievementNotice;
            Check(pending?.AchievementId == mage
                && LocalAchievementPresentation.Build(new[] { pending }).Caption == "Dungeon Run: Mage",
                "The pending points-only feat must survive restart and render through the standard toast.");

            Reject(() => profile.AcknowledgeNonMatchAchievementNotice(tie));
            profile.CommitFailure = stage => { if (stage == "flush") throw new IOException("test fault"); };
            Reject(() => profile.AcknowledgeNonMatchAchievementNotice(mage));
            Check(profile.PendingNonMatchAchievementNoticeId == mage, "Failed notice acknowledgement must preserve the queue.");
            profile.CommitFailure = null;
            foreach (string id in new[] { mage, firstBoss, tie })
                Check(profile.PendingNonMatchAchievementNotice?.AchievementId == id && profile.AcknowledgeNonMatchAchievementNotice(id)
                    && !profile.AcknowledgeNonMatchAchievementNotice(id), "Each clear notice must acknowledge once in order.");
        }

        using (var profile = new LocalProfile(path))
        {
            Check(profile.PendingNonMatchAchievementNotice == null, "Acknowledged notices must stay acknowledged after restart.");
            string debugFight = StageFinal(profile, "MAGE", "HERO_08", "azari-the-devourer", debugFirst: true);
            profile.ResolveRunFight(engine, debugFight, RunFightResult.Won);
            Check(profile.RunOf(definition).DebugRun && profile.RunWins(definition).Single().Runs == 2
                && Feats(profile).Find(third).Progress == 1 && Earned(profile).Length == 3,
                "An earlier debug fight must exclude the whole clear from feats and preserve the ordinary win tally.");
        }

        using (var profile = new LocalProfile(path))
        {
            Check(profile.RunOf(definition).DebugRun && Feats(profile).Find(third).Progress == 1 && Earned(profile).Length == 3,
                "A debug clear must remain ineligible on reload.");
            string loss = StageFinal(profile, "WARRIOR", "HERO_01", "xol-the-unscathed");
            profile.ResolveRunFight(engine, loss, RunFightResult.Lost);
            profile.StartRun(engine, "WARRIOR", "HERO_01", 17);
            profile.RetireRun(engine);
            Check(Earned(profile).Length == 3, "Loss and retirement must not grant run feats.");

            foreach (var boss in DungeonRunAchievements.Bosses.Where(row => row.Id != "the-darkness"))
            {
                bool mageRun = boss.Id == "azari-the-devourer" || boss.Id == "xol-the-unscathed";
                string fight = StageFinal(profile, mageRun ? "MAGE" : "WARRIOR", mageRun ? "HERO_08" : "HERO_01", boss.Id);
                profile.ResolveRunFight(engine, fight, RunFightResult.Won);
                Check(Earned(profile).Contains(DungeonRunAchievements.BossFeat(boss.Id))
                    && Earned(profile).Contains(third) == (boss.Id == "xol-the-unscathed"), "Final boss and three-clears credit must follow qualifying clears.");
            }
            Check(Earned(profile).Count(id => id == firstBoss) == 1 && Earned(profile).Contains(allBosses)
                && !Earned(profile).Contains(allClasses), "Five distinct final bosses must unlock their aggregate once.");
        }

        string legacyPath = Path.Combine(root, "dungeon-feats-legacy.xml");
        legacy.Runs.Single().Wins = DungeonRunAchievements.Classes.Select(name => new LocalRunClassWins {
            Class = name.ToUpperInvariant(), Runs = name == "Mage" ? 3 : 1, Bosses = name == "Mage" ? 24 : 8
        }).ToList();
        var serializer = new XmlSerializer(typeof(LocalProfileData));
        using (var file = File.Create(legacyPath)) serializer.Serialize(file, legacy);
        Check(!File.ReadAllText(legacyPath).Contains("<DungeonRunFeatUnlocks"), "Old-format fixture must omit optional feats.");
        byte[] oldBytes = File.ReadAllBytes(legacyPath);
        Reject(() => { using var profile = new LocalProfile(legacyPath, stage => { if (stage == "replace") throw new IOException("test fault"); }); });
        Check(oldBytes.SequenceEqual(File.ReadAllBytes(legacyPath)), "Failed backfill must leave old save bytes intact.");
        using (var profile = new LocalProfile(legacyPath))
        {
            var feats = Feats(profile);
            Check(Earned(profile).Length == 13 && feats.Find(allClasses).Earned && feats.Find(third).Earned
                && feats.Find(firstBoss).Earned && feats.Find(tie).Earned && feats.Find(allBosses).Progress == 1,
                "Legacy tallies must backfill class feats, and only the retained win can prove a final boss or tie.");
        }

        string missingPath = Path.Combine(root, "dungeon-feats-no-history.xml");
        legacy.Runs.Single().Run = null;
        using (var file = File.Create(missingPath)) serializer.Serialize(file, legacy);
        using (var profile = new LocalProfile(missingPath))
            Check(Earned(profile).Length == 11 && !Earned(profile).Contains(tie) && !Earned(profile).Contains(firstBoss),
                "A tallied clear with no retained run cannot prove a boss or a tie.");
        IncompleteResumeChecks(root, engine);
        Console.WriteLine("PASS Dungeon Run feats: live qualification, legacy evidence, progress, debug exclusions, and save-first notice retries");
    }

    private static void IncompleteResumeChecks(string root, RunEngine ready)
    {
        RunDefinition definition = ready.Definition;
        // An admission with no loot bucket labels still allows fights and treasures in developer builds.
        var incomplete = new RunEngine(RunAdmission.Evaluate(definition, _ => true, _ => false), allowIncomplete: true);
        Check(ready.Admission.IsReady && !incomplete.Admission.IsReady, "Resume proof must switch to an incomplete admission.");

        foreach (bool throughReward in new[] { false, true })
        {
            string path = Path.Combine(root, throughReward ? "dungeon-resume-reward.xml" : "dungeon-resume-fight.xml");
            using (var profile = new LocalProfile(path))
            {
                profile.StartRun(ready, "MAGE", "HERO_08", 29);
                if (throughReward)
                    profile.ResolveRunFight(ready, profile.BeginRunFight(ready).Id, RunFightResult.Won);
            }

            using (var profile = new LocalProfile(path))
            {
                Check(!profile.RunOf(definition).DebugRun, "Starting ready must keep the resumed run eligible.");
                Action advance;
                if (throughReward)
                    advance = () => profile.ChooseRunReward(incomplete, 0);
                else
                {
                    profile.CancelRunFight(definition, profile.BeginRunFight(incomplete).Id);
                    profile.ResolveRunFight(incomplete, profile.BeginRunFight(incomplete).Id, RunFightResult.Interrupted);
                    Check(!profile.RunOf(definition).DebugRun, "Canceled and interrupted fights must keep the run eligible.");
                    string fightId = profile.BeginRunFight(incomplete).Id;
                    advance = () => profile.ResolveRunFight(incomplete, fightId, RunFightResult.Won);
                }
                byte[] before = File.ReadAllBytes(path);
                profile.CommitFailure = stage => { if (stage == "replace") throw new IOException("test fault"); };
                Reject(advance);
                Check(!profile.RunOf(definition).DebugRun && File.ReadAllBytes(path).SequenceEqual(before),
                    "A failed incomplete-admission transition must preserve the eligible run and exact save.");
                profile.CommitFailure = null;
                advance();
            }

            using (var profile = new LocalProfile(path))
            {
                RunState state = profile.RunOf(definition);
                Check(state.DebugRun, "A saved fight or reward choice under incomplete admission must mark the resumed run.");
                while (state.Status == RunStatus.Active)
                    state = state.Offer != null ? profile.ChooseRunReward(ready, 0)
                        : profile.ResolveRunFight(ready, profile.BeginRunFight(ready).Id, RunFightResult.Won);
                Check(state.Status == RunStatus.Won && profile.RunWins(definition).Single().Runs == 1
                    && profile.PendingNonMatchAchievementNotice == null && profile.FeatsSnapshot().DungeonRunFeatUnlocks.Count == 0,
                    "Returning to ready admission must preserve the win tally and block feat credit for the incomplete run.");
            }
        }
        Console.WriteLine("PASS Dungeon Run feats: incomplete admission on resumed fights and rewards, including interrupted fights and save retries");
    }
}
