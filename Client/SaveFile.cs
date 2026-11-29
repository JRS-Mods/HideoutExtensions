using System;
using System.IO;
using Newtonsoft.Json;

namespace HideoutExtensions
{
    /// <summary>
    /// The mod's own save files (area layout, floor plans). Written to a temporary file first and then swapped in, so quitting
    /// or a crash mid-save can't leave half a file; one that can't be read is kept aside (.bad) rather than saved over.
    /// </summary>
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
