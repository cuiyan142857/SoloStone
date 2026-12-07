using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SoloStone;

static partial class Program
{
    static void MakeUpgradeBundle(string folder, string version)
    {
        Directory.CreateDirectory(folder);
        var payload = new Payload { Schema = 1, BepInExVersion = "fake", DoorstopVersion = "fake", SourceRevision = "test-" + version, Files = new Dictionary<string, string>() };
        foreach (string relative in new[] { "winhttp.dll", "doorstop_config.ini", "client.config", "BepInEx/unstripped_corlib/mscorlib.dll", "BepInEx/core/BepInEx.dll", "BepInEx/core/BepInEx.Preloader.dll", "BepInEx/core/0Harmony.dll", "BepInEx/plugins/SoloStone.Plugin.dll", "BepInEx/plugins/SabberStoneCore.dll" })
        {
            string file = Path.Combine(folder, "payload", relative); Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "fake " + version + " " + relative); payload.Files[relative] = Hashes.FileHash(file);
        }
        payload.PluginSha256 = payload.Files["BepInEx/plugins/SoloStone.Plugin.dll"];
        payload.EngineSha256 = payload.Files["BepInEx/plugins/SabberStoneCore.dll"];
        Json.Save(Path.Combine(folder, "payload.json"), payload);
        Json.Save(Path.Combine(folder, "release.json"), new ReleaseInfo { Schema = 1, Version = version, SaveSchema = 18 });
    }

    static void ClientUpgradeTests(string temp)
    {
        // 1. Pure 3-case disk-space classification
        long gb = 1024L * 1024 * 1024;
        var s1 = ClientUpgrade.EvaluateSpace(15 * gb, 20 * gb, 14 * gb, 0);
        Check(s1.Kind == UpgradeSpaceKind.WithRollback && s1.ExtraForRollback == 0 && s1.Shortfall == 0, "space: enough free space gives WithRollback");
        var s2 = ClientUpgrade.EvaluateSpace(15 * gb, 5 * gb, 14 * gb, 11 * gb);
        Check(s2.Kind == UpgradeSpaceKind.WithRollback, "space: existing backup space counts toward WithRollback");
        var s3 = ClientUpgrade.EvaluateSpace(15 * gb, 5 * gb, 14 * gb, 0);
        Check(s3.Kind == UpgradeSpaceKind.NoRollbackOnly && s3.ExtraForRollback == 10 * gb && s3.Shortfall == 0, "space: tight free space gives NoRollbackOnly with exact extra needed");
        var s4 = ClientUpgrade.EvaluateSpace(15 * gb, 1 * gb, 12 * gb, 0);
        Check(s4.Kind == UpgradeSpaceKind.Insufficient && s4.Shortfall == 2 * gb, "space: insufficient even after replacing gives Insufficient with exact shortfall");

        // 2. CLI option parsing for upgrade-client and delete-client-backup
        var oUp = Options.Parse(new[] { "upgrade-client", "--root", Path.Combine(temp, "r"), "--source", Path.Combine(temp, "s"), "--no-rollback", "--accept-warning", "--quiet" });
        Check(oUp.Command == "upgrade-client" && oUp.NoRollback && oUp.AcceptWarning && oUp.Quiet, "options: upgrade-client flags parse");
        var oDel = Options.Parse(new[] { "delete-client-backup", "--root", Path.Combine(temp, "r"), "--quiet" });
        Check(oDel.Command == "delete-client-backup" && oDel.Quiet, "options: delete-client-backup parses");
        Refuses(() => Options.Parse(new[] { "setup", "--no-rollback" }), "options: --no-rollback refused outside upgrade-client");

        // 3. Full 37.0.0 -> 37.2.0 client upgrade with rollback backup, restore, and delete
        string dir = Path.Combine(temp, "client-upgrade");
        string src370 = Path.Combine(dir, "retail-37.0");
        string src372 = Path.Combine(dir, "retail-37.2");
        string root = Path.Combine(dir, "solostone");
        string saves = Path.Combine(dir, "saves");
        string bundle370 = Path.Combine(dir, "bundle-0.5.0");
        string bundle372 = Path.Combine(dir, "bundle-0.6.0");
        Directory.CreateDirectory(saves);
        string saveFile = Path.Combine(saves, "profile.xml");
        File.WriteAllText(saveFile, "<profile>keep-me</profile>");

        var tested370 = FakeClient(src370, "37.0.0");
        var tested372 = FakeClient(src372, "37.2.0");
        MakeUpgradeBundle(bundle370, "0.5.0");
        MakeUpgradeBundle(bundle372, "0.6.0");

        var initial = Installer.Setup(SetupOf(src370, root, bundle370, tested370, saves));
        Check(initial.ClientVersion == "37.0.0", "upgrade setup: initial 37.0.0 installed");

        // Plan against 37.2 with plenty of space -> WithRollback
        var planOk = ClientUpgrade.Plan(root, src372, tested372, null, new NoBindingManifest(), new string[0], saves, new string[0], freeBytesOverride: 40 * gb);
        Check(planOk.Ready && planOk.Space == UpgradeSpaceKind.WithRollback && planOk.SourceVerdict.Kind == VerdictKind.Allow, "upgrade plan: 37.2 WithRollback ready");

        // Plan with Battle.net running -> blocked with RetryRunning
        var planBusy = ClientUpgrade.Plan(root, src372, tested372, null, new NoBindingManifest(), new string[0], saves, new[] { ClientPolicy.BattleRunning }, freeBytesOverride: 40 * gb);
        Check(!planBusy.Ready && planBusy.RetryRunning, "upgrade plan: running Battle.net blocks with retry");

        // Plan with tight space -> NoRollbackOnly
        var planTight = ClientUpgrade.Plan(root, src372, tested372, null, new NoBindingManifest(), new string[0], saves, new string[0], freeBytesOverride: 100 * 1024 * 1024);
        Check(planTight.Space == UpgradeSpaceKind.NoRollbackOnly || planTight.Space == UpgradeSpaceKind.Insufficient, "upgrade plan: low free space is not WithRollback");

        Refuses(() => ClientUpgrade.Upgrade(new ClientUpgradeOptions {
            Root = root, Source = src372, Bundle = bundle372, SaveRoot = saves,
            Check = Policy(tested372), FreeBytesOverride = 40 * gb
        }), "a standalone client upgrade must use the installed SoloStone release");

        // Execute 37.0 -> 37.2 upgrade with rollback backup
        var up = ClientUpgrade.Upgrade(new ClientUpgradeOptions {
            Root = root, Source = src372, Bundle = bundle370, SaveRoot = saves,
            Check = Policy(tested372), FreeBytesOverride = 40 * gb
        });
        Check(up.Record.ClientVersion == "37.2.0" && up.PreviousVersion == "37.0.0" && up.BackupCreated, "upgrade: 37.0 -> 37.2 succeeded with backup");
        Check(up.Record.InstallId == initial.InstallId, "upgrade: preserves installId");
        Check(!up.FirewallUpdateNeeded, "upgrade: identical exe list needs no UAC firewall change");
        Check(ClientVersion.Read(up.Record.Client) == "37.2.0", "upgrade: live copy is now 37.2.0");
        Check(File.ReadAllText(saveFile) == "<profile>keep-me</profile>", "upgrade: saves untouched");
        ClientIdentity.Verify(up.Record.Client, up.Record.IdentityFiles);
        var backupInfo = ClientUpgrade.BackupInfo(root);
        Check(backupInfo != null && backupInfo.ClientVersion == "37.0.0" && Directory.Exists(backupInfo.BackupPath), "upgrade: backup info reports 37.0.0 copy");

        // Roll back client copy from 37.2.0 back to 37.0.0
        var rb = ClientUpgrade.RestoreBackup(root, new string[0]);
        Check(rb.RestoredVersion == "37.0.0" && rb.ReplacedVersion == "37.2.0", "client rollback: restored 37.0.0");
        Check(ClientVersion.Read(rb.Record.Client) == "37.0.0", "client rollback: live copy is back on 37.0.0");
        Check(ClientUpgrade.BackupInfo(root) == null, "client rollback: backup record cleared after restore");
        ClientIdentity.Verify(rb.Record.Client, rb.Record.IdentityFiles);

        // Upgrade again to 37.2.0 with backup, then DeleteBackup
        var up2 = ClientUpgrade.Upgrade(new ClientUpgradeOptions {
            Root = root, Source = src372, Bundle = bundle370, SaveRoot = saves,
            Check = Policy(tested372), FreeBytesOverride = 40 * gb
        });
        Check(up2.BackupCreated && ClientUpgrade.BackupInfo(root) != null, "upgrade 2: backup recreated");
        long freed = ClientUpgrade.DeleteBackup(root, new string[0]);
        Check(freed > 0 && ClientUpgrade.BackupInfo(root) == null && !Directory.Exists(up2.Record.Backup), "delete backup: removes backup folder and record");

        // 4. Low-disk path (NoRollbackOnly): refuses without AllowNoRollback, succeeds with AllowNoRollback
        string rootLow = Path.Combine(dir, "solostone-low");
        var initialLow = Installer.Setup(SetupOf(src370, rootLow, bundle370, tested370, saves));
        long curBytes = Safety.Tree(initialLow.Client).Sum(p => new FileInfo(p).Length);
        long reqBytes = Installer.SourceFiles(src372).Sum(p => new FileInfo(p).Length) + TargetCheck.Headroom;
        // Pick a freeBytes value that is < reqBytes, yet freeBytes + curBytes >= reqBytes
        long tightFree = reqBytes - Math.Max(1, curBytes / 2);
        Refuses(() => ClientUpgrade.Upgrade(new ClientUpgradeOptions {
            Root = rootLow, Source = src372, Bundle = bundle370, SaveRoot = saves,
            Check = Policy(tested372), AllowNoRollback = false, FreeBytesOverride = tightFree
        }), "low-disk upgrade: refused when AllowNoRollback=false");
        Check(ClientVersion.Read(initialLow.Client) == "37.0.0", "low-disk refusal left 37.0.0 untouched");

        var upLow = ClientUpgrade.Upgrade(new ClientUpgradeOptions {
            Root = rootLow, Source = src372, Bundle = bundle370, SaveRoot = saves,
            Check = Policy(tested372), AllowNoRollback = true, FreeBytesOverride = tightFree
        });
        Check(upLow.Record.ClientVersion == "37.2.0" && !upLow.BackupCreated && ClientUpgrade.BackupInfo(rootLow) == null, "low-disk upgrade: succeeded without backup");
        Check(ClientVersion.Read(upLow.Record.Client) == "37.2.0", "low-disk upgrade: live copy is 37.2.0");
        Check(File.ReadAllText(saveFile) == "<profile>keep-me</profile>", "low-disk upgrade: saves untouched");

        // 5. Uninstall removes any remaining client backup copy too
        string rootUn = Path.Combine(dir, "solostone-un");
        Installer.Setup(SetupOf(src370, rootUn, bundle370, tested370, saves));
        var upUn = ClientUpgrade.Upgrade(new ClientUpgradeOptions {
            Root = rootUn, Source = src372, Bundle = bundle370, SaveRoot = saves,
            Check = Policy(tested372), FreeBytesOverride = 40 * gb
        });
        Check(Directory.Exists(upUn.Record.Backup), "uninstall cleanup: backup exists before uninstall");
        Installer.Uninstall(rootUn, new string[0]);
        Check(!Directory.Exists(upUn.Record.Backup), "uninstall cleanup: backup removed with uninstall");

        // 6. LauncherModel UI state for upgrade + delete backup + rollback
        var ops = new FakeLauncherOps();
        ops.Report.ClientBackupVersion = "37.0.0";
        ops.Report.ClientBackupBytes = 14L * gb;
        ops.Report.ClientBackupRestorable = true;
        var model = new LauncherModel();
        var runner = new LauncherRunner(model, ops, a => a());
        runner.Start(CancellationToken.None);
        Check(model.CanUpgradeClient && model.CanDeleteClientBackup && model.CanRollback, "launcher model: enables upgrade, delete backup, and rollback");
        model.OpenUpgrade();
        Check(model.UpgradeOpen && !model.CanPlay, "launcher model: opening upgrade disables Play");
        ops.UpgradePlanResult = new ClientUpgradePlan {
            Source = src372, Target = root, CurrentClientVersion = "37.0.0",
            SourceVerdict = AllowVerdict(), Space = UpgradeSpaceKind.NoRollbackOnly, ExtraBytesForRollback = 8 * gb
        };
        runner.CheckClientUpgrade(src372);
        Check(model.CanRunClientUpgrade && model.UpgradeGoText == Texts.UpgradeClientNoRollback, "launcher model: tight space switches button text to Upgrade without rollback");
        Check(model.UpgradeStatusText.Contains("8.0 GB") && model.UpgradeStatusText.Contains(Texts.UpgradeClientNoRollback), "launcher model: tight space message explains both choices");
        runner.DeleteClientBackup();
        Check(!model.HasClientBackup && !model.CanDeleteClientBackup, "launcher model: delete backup clears backup state");
    }
}
