using System;
using System.Collections.Generic;
using System.IO;

namespace SRMLInstaller
{
    // Restore deployed files if assembly patching or another resource operation fails.
    sealed class ResourceChanges : IDisposable
    {
        // Previous contents of each changed file, or null if it did not exist.
        readonly Stack<KeyValuePair<string, byte[]>> changes = new Stack<KeyValuePair<string, byte[]>>();

        public void Replace(string path, Stream source)
        {
            var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (source == null) File.Delete(path);
            else FileOperations.WriteAtomically(path, source);
            changes.Push(new KeyValuePair<string, byte[]>(path, original));
        }

        public void Delete(string path)
        {
            if (File.Exists(path)) Replace(path, null);
        }

        public void Commit() => changes.Clear();

        public void Dispose()
        {
            // Runs while the original failure is unwinding, so report restore
            // problems instead of throwing and replacing that exception.
            foreach (var change in changes)
            {
                var path = change.Key;
                try
                {
                    var original = change.Value;
                    if (original == null) File.Delete(path);
                    else using (var source = new MemoryStream(original)) FileOperations.WriteAtomically(path, source);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine($"Could not restore '{path}': {error.Message}");
                }
            }
        }
    }
}
