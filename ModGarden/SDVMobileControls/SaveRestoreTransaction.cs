using System;
using System.IO;

namespace SDVMobileControls
{
    // Prepare the entire replacement before moving the live save. A failed load request
    // restores BOTH the save directory and its separate QuickSave state file.
    internal static class SaveRestoreTransaction
    {
        internal static bool Run(string snapshotDir, string targetDir, string statePath,
            Action<string> stageState, Func<bool> requestLoad, Action invalidateCache)
        {
            string source = Path.GetFullPath(snapshotDir).TrimEnd(Path.DirectorySeparatorChar);
            string target = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar);
            if (source == target || source.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || target.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Snapshot and live save directories must be separate");
            if (!Directory.Exists(target) || string.IsNullOrEmpty(statePath))
                throw new IOException("Missing live save or QuickSave state path");
            if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Live save directory is a symbolic link");

            string parent = Path.GetDirectoryName(target) ?? throw new IOException("Missing live save parent directory");
            string work = Path.Combine(parent, ".sdv_restore_" + Guid.NewGuid().ToString("N"));
            string stagedSave = Path.Combine(work, "new_save");
            string backupSave = Path.Combine(work, "original_save");
            string stagedState = Path.Combine(work, "new_state");
            string backupState = Path.Combine(work, "original_state");
            bool movedLive = false, stateChanged = false, preserveRecovery = false;
            bool hadState = File.Exists(statePath);
            try
            {
                Directory.CreateDirectory(work);
                CopyTree(source, stagedSave);
                stageState(stagedState);
                if (!File.Exists(stagedState)) throw new IOException("Missing staged QuickSave state");
                if (hadState) File.Copy(statePath, backupState);

                Directory.Move(target, backupSave);
                movedLive = true;
                Directory.Move(stagedSave, target);
                AtomicCopy(stagedState, statePath);
                stateChanged = true;
                invalidateCache();
                if (requestLoad()) return true; // Accepted request; asynchronous game loading is owned by QuickSaveManager.

                RollBack();
                return false;
            }
            catch (Exception original)
            {
                try { RollBack(); }
                catch (Exception rollback)
                {
                    preserveRecovery = true;
                    throw new IOException("Restore failed; recovery files retained at " + work,
                        new AggregateException(original, rollback));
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

            void RollBack()
            {
                if (!movedLive) return; // Staging/backup failed: the live directory was never modified.
                // Restore the state before moving the original save back. If this fails,
                // retain the complete recovery directory and report its path.
                if (stateChanged)
                {
                    if (hadState) AtomicCopy(backupState, statePath);
                    else if (File.Exists(statePath)) File.Delete(statePath);
                    stateChanged = false;
                }
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(backupSave, target);
                movedLive = false;
                invalidateCache();
            }
        }

        private static void AtomicCopy(string source, string destination)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(destination))
                ?? throw new IOException("Missing QuickSave parent directory");
            Directory.CreateDirectory(parent);
            string temp = Path.Combine(parent, ".sdv_state_" + Guid.NewGuid().ToString("N"));
            try
            {
                File.Copy(source, temp);
                File.Move(temp, destination, overwrite: true);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }

        private static void CopyTree(string source, string destination)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Snapshot contains a symbolic link");
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Snapshot contains a symbolic link");
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            foreach (string directory in Directory.GetDirectories(source))
                CopyTree(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
