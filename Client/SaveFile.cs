using System;
using System.IO;
using Newtonsoft.Json;

namespace HideoutExtensions
{
    /// <summary>
    /// The mod's own save files (area layout, floor plans). Written to a temporary file first and then swapped in, so quitting
    /// or a crash mid-save can't leave half a file; one that can't be read is kept aside (.bad) rather than saved over.
    /// </summary>
    /// <summary>
    /// When one of the save files was last read or written here, so one written since by something else (another player's change,
    /// in a hideout shared with them, put there by the mod that shares it) can be read again.
    /// </summary>
    internal sealed class FileStamp
    {
        private string path;
        private DateTime at;

        /// <summary>Read or written here just now.</summary>
        public void Took(string file) { path = file; at = SaveFile.WrittenAt(file); }

        /// <summary>Whether it's been written by something else since (then it counts as read).</summary>
        public bool Changed()
        {
            if (path == null) return false;
            DateTime now = SaveFile.WrittenAt(path);
            if (now == at) return false;
            at = now;
            return true;
        }
    }

    internal static class SaveFile
    {
        /// <summary>The file's contents, or null if there's none or it can't be read (<paramref name="otherwise"/> says what happens then).</summary>
        public static T Read<T>(string path, string otherwise) where T : class
        {
            try
            {
                // A save that got as far as its temporary file but not the swap: that's the newest.
                if (!File.Exists(path) && File.Exists(path + ".tmp")) File.Move(path + ".tmp", path);
                if (!File.Exists(path)) return null;
                return JsonConvert.DeserializeObject<T>(File.ReadAllText(path));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't read {path}, so {otherwise}: {e.Message}");
                try { File.Copy(path, path + ".bad", true); Plugin.Log.LogWarning($"It's kept as {path}.bad."); }
                catch (Exception) { }
                return null;
            }
        }

        /// <summary>When a file was last written (MinValue if it isn't there or can't be looked at).</summary>
        public static DateTime WrittenAt(string path)
        {
            try { return path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
            catch (Exception) { return DateTime.MinValue; }
        }

        public static void Write(string path, string text)
        {
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, text);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't save {path}: {e.Message}");
                // File.Replace can't on some drives: write it straight.
                try { File.WriteAllText(path, text); File.Delete(temp); }
                catch (Exception e2) { Plugin.Log.LogError($"Couldn't save {path} at all: {e2.Message}"); }
            }
        }
    }
}
