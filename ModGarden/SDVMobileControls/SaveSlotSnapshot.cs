using System;
using System.IO;

namespace SDVMobileControls
{
    internal static class SaveSlotSnapshot
    {
        internal static bool IsValidSaveDirectory(string dir, string saveFolderName)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || string.IsNullOrEmpty(saveFolderName)
                || Path.GetFileName(saveFolderName) != saveFolderName)
                return false;
            string info = Path.Combine(dir, "SaveGameInfo");
            string main = Path.Combine(dir, saveFolderName);
            return File.Exists(info) && new FileInfo(info).Length > 0
                && File.Exists(main) && new FileInfo(main).Length > 0;
        }

        // Publish save_files, QuickSave state and metadata as one generation. In
        // particular, an autosave must never mix new XML with an older slot's JSON.
        internal static void Publish(string slotDir, Action<string> stage)
        {
            string target = Path.GetFullPath(slotDir);
            string parent = Path.GetDirectoryName(target) ?? throw new IOException("Missing snapshot parent directory");
            Directory.CreateDirectory(parent);
            string work = Path.Combine(parent, ".sdv_snapshot_" + Guid.NewGuid().ToString("N"));
            string pending = Path.Combine(work, "new_slot");
            string backup = Path.Combine(work, "original_slot");
            bool movedOld = false, preserveRecovery = false;
            try
            {
                Directory.CreateDirectory(pending);
                stage(pending);
                if (Directory.Exists(target))
                {
                    Directory.Move(target, backup);
                    movedOld = true;
                }
                Directory.Move(pending, target);
            }
            catch (Exception original)
            {
                if (movedOld)
                {
                    try { Directory.Move(backup, target); }
                    catch (Exception rollback)
                    {
                        preserveRecovery = true;
                        throw new IOException("Snapshot publish failed; recovery files retained at " + work,
                            new AggregateException(original, rollback));
                    }
                }
                throw;
            }
            finally
            {
                if (!preserveRecovery)
                {
                    try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
                }
            }
        }
    }
}
