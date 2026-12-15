using SDVMobileControls;

int passed = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
void Case(string name, Action<string> test)
{
    string root = Path.Combine(Path.GetTempPath(), "garden-save-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try { test(root); Console.WriteLine("PASS " + name); passed++; }
    finally { Directory.Delete(root, true); }
}
void Prepare(string root, bool oldState = true)
{
    Directory.CreateDirectory(Path.Combine(root, "live", "mod-data"));
    Directory.CreateDirectory(Path.Combine(root, "snapshot", "mod-data"));
    File.WriteAllText(Path.Combine(root, "live", "Farm_1"), "current day");
    File.WriteAllText(Path.Combine(root, "live", "mod-data", "only-current.json"), "current sidecar");
    File.WriteAllText(Path.Combine(root, "snapshot", "Farm_1"), "snapshot day");
    File.WriteAllText(Path.Combine(root, "snapshot", "mod-data", "only-snapshot.json"), "snapshot sidecar");
    if (oldState) File.WriteAllText(Path.Combine(root, "quicksave.json"), "current state");
}
bool Restore(string root, Func<bool> request, Action<string>? state = null, Action? invalidate = null) =>
    SaveRestoreTransaction.Run(Path.Combine(root, "snapshot"), Path.Combine(root, "live"),
        Path.Combine(root, "quicksave.json"), state ?? (p => File.WriteAllText(p, "snapshot state")),
        request, invalidate ?? (() => { }));
void CheckOriginal(string root)
{
    Check(File.ReadAllText(Path.Combine(root, "live", "Farm_1")) == "current day", "live save changed");
    Check(File.Exists(Path.Combine(root, "live", "mod-data", "only-current.json")), "mod sidecar lost");
    Check(!File.Exists(Path.Combine(root, "live", "mod-data", "only-snapshot.json")), "stale snapshot file remained");
}
Case("rejected load restores save, mod sidecars and separate QuickSave JSON", root =>
{
    Prepare(root);
    Check(!Restore(root, () => false), "request should fail");
    CheckOriginal(root);
    Check(File.ReadAllText(Path.Combine(root, "quicksave.json")) == "current state", "QuickSave JSON was not rolled back");
});
Case("failed staging never touches live save", root =>
{
    Prepare(root);
    try { Restore(root, () => throw new Exception("load must not run"), _ => throw new IOException("disk full")); }
    catch (IOException) { }
    CheckOriginal(root);
    Check(File.ReadAllText(Path.Combine(root, "quicksave.json")) == "current state", "state changed during staging");
});
Case("load exception rolls back and propagates", root =>
{
    Prepare(root);
    bool threw = false;
    try { Restore(root, () => throw new InvalidOperationException("loader failure")); }
    catch (InvalidOperationException) { threw = true; }
    Check(threw, "loader error swallowed");
    CheckOriginal(root);
    Check(File.ReadAllText(Path.Combine(root, "quicksave.json")) == "current state", "state mismatch after exception");
});
Case("rollback removes state file when no original state existed", root =>
{
    Prepare(root, false);
    Check(!Restore(root, () => false), "request should fail");
    CheckOriginal(root);
    Check(!File.Exists(Path.Combine(root, "quicksave.json")), "new state survived rollback");
});
Case("accepted load sees complete consistent snapshot and drops stale sidecars", root =>
{
    Prepare(root);
    Check(Restore(root, () =>
    {
        Check(File.ReadAllText(Path.Combine(root, "live", "Farm_1")) == "snapshot day", "wrong XML at load");
        Check(File.ReadAllText(Path.Combine(root, "quicksave.json")) == "snapshot state", "wrong state at load");
        Check(!File.Exists(Path.Combine(root, "live", "mod-data", "only-current.json")), "stale sidecar at load");
        return true;
    }), "accepted request failed");
    Check(!Directory.GetDirectories(root, ".sdv_restore_*").Any(), "temporary backup leaked on success");
});
Case("symbolic links in a snapshot are rejected before live data changes", root =>
{
    Prepare(root);
    File.CreateSymbolicLink(Path.Combine(root, "snapshot", "link"), Path.Combine(root, "live", "Farm_1"));
    bool threw = false;
    try { Restore(root, () => true); } catch (IOException) { threw = true; }
    Check(threw, "snapshot link accepted");
    CheckOriginal(root);
});
Case("rollback failure preserves complete backup and reports recovery location", root =>
{
    Prepare(root);
    bool threw = false;
    try
    {
        Restore(root, () =>
        {
            File.Delete(Path.Combine(root, "quicksave.json"));
            Directory.CreateDirectory(Path.Combine(root, "quicksave.json"));
            return false;
        });
    }
    catch (IOException e) { threw = e.Message.Contains("recovery files retained"); }
    Check(threw, "rollback failure was not surfaced");
    string recovery = Directory.GetDirectories(root, ".sdv_restore_*").Single();
    Check(File.ReadAllText(Path.Combine(recovery, "original_save", "Farm_1")) == "current day", "recovery XML lost");
    Check(File.ReadAllText(Path.Combine(recovery, "original_state")) == "current state", "recovery state lost");
});
Case("failed autosave state/metadata staging preserves the entire previous slot", root =>
{
    Prepare(root);
    File.WriteAllText(Path.Combine(root, "live", "meta.txt"), "old metadata");
    File.WriteAllText(Path.Combine(root, "live", "quicksave.json"), "old slot state");
    bool threw = false;
    try
    {
        SaveSlotSnapshot.Publish(Path.Combine(root, "live"), stage =>
        {
            File.WriteAllText(Path.Combine(stage, "Farm_1"), "new XML");
            throw new IOException("JSON copy or metadata write failed");
        });
    }
    catch (IOException) { threw = true; }
    Check(threw, "staging error swallowed");
    CheckOriginal(root);
    Check(File.ReadAllText(Path.Combine(root, "live", "meta.txt")) == "old metadata", "old metadata lost");
    Check(File.ReadAllText(Path.Combine(root, "live", "quicksave.json")) == "old slot state", "old slot state lost");
});
Case("autosave publishes XML, metadata and JSON together", root =>
{
    Prepare(root);
    File.WriteAllText(Path.Combine(root, "live", "quicksave.json"), "stale state");
    SaveSlotSnapshot.Publish(Path.Combine(root, "live"), stage =>
    {
        File.WriteAllText(Path.Combine(stage, "Farm_1"), "new XML");
        File.WriteAllText(Path.Combine(stage, "meta.txt"), "new metadata");
        File.WriteAllText(Path.Combine(stage, "quicksave.json"), "new state");
    });
    Check(File.ReadAllText(Path.Combine(root, "live", "Farm_1")) == "new XML", "new XML missing");
    Check(File.ReadAllText(Path.Combine(root, "live", "meta.txt")) == "new metadata", "new metadata missing");
    Check(File.ReadAllText(Path.Combine(root, "live", "quicksave.json")) == "new state", "new JSON missing");
    Check(!Directory.Exists(Path.Combine(root, "live", "mod-data")), "old generation sidecars survived");
    Check(!Directory.GetDirectories(root, ".sdv_snapshot_*").Any(), "staging folder leaked");
});
Case("snapshot without QuickSave JSON never reuses the previous autosave state", root =>
{
    Prepare(root);
    File.WriteAllText(Path.Combine(root, "live", "quicksave.json"), "stale state");
    SaveSlotSnapshot.Publish(Path.Combine(root, "live"), stage => File.WriteAllText(Path.Combine(stage, "Farm_1"), "new XML"));
    Check(!File.Exists(Path.Combine(root, "live", "quicksave.json")), "stale JSON retained");
});
Case("failed final snapshot rename restores the previous slot", root =>
{
    Prepare(root);
    bool threw = false;
    try { SaveSlotSnapshot.Publish(Path.Combine(root, "live"), stage => Directory.Delete(stage)); }
    catch (IOException) { threw = true; }
    Check(threw, "publish error swallowed");
    CheckOriginal(root);
});
Case("mod sidecar cannot stand in for the missing main save XML", root =>
{
    File.WriteAllText(Path.Combine(root, "SaveGameInfo"), "info");
    File.WriteAllText(Path.Combine(root, "mod-data.json"), "nonempty sidecar");
    Check(!SaveSlotSnapshot.IsValidSaveDirectory(root, "Farm_1"), "sidecar accepted as main save");
});
Case("exact nonempty save pair accepts arbitrary mod sidecars", root =>
{
    File.WriteAllText(Path.Combine(root, "SaveGameInfo"), "info");
    File.WriteAllText(Path.Combine(root, "Farm_1"), "save XML");
    File.WriteAllText(Path.Combine(root, "mod-data.json"), "sidecar");
    Check(SaveSlotSnapshot.IsValidSaveDirectory(root, "Farm_1"), "valid pair rejected");
    Check(!SaveSlotSnapshot.IsValidSaveDirectory(root, "AnotherFarm_2"), "wrong named save accepted");
    Check(!SaveSlotSnapshot.IsValidSaveDirectory(root, "../Farm_1"), "non-leaf save name accepted");
});
Case("empty main save or missing SaveGameInfo rejects snapshot", root =>
{
    File.WriteAllText(Path.Combine(root, "SaveGameInfo"), "info");
    File.WriteAllText(Path.Combine(root, "Farm_1"), "");
    Check(!SaveSlotSnapshot.IsValidSaveDirectory(root, "Farm_1"), "empty main XML accepted");
    File.WriteAllText(Path.Combine(root, "Farm_1"), "XML");
    File.Delete(Path.Combine(root, "SaveGameInfo"));
    Check(!SaveSlotSnapshot.IsValidSaveDirectory(root, "Farm_1"), "missing info accepted");
});
Console.WriteLine($"{passed} save transaction regression cases passed");
