using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace HideoutExtensions.Tests
{
    internal static class SaveFileTests
    {
        private static string Fresh(string name)
        {
            string folder = Path.Combine(Path.GetTempPath(), "HideoutExtensions.Tests", name);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, "plan.json");
        }

        [Test]
        private static void WrittenFileReadsBack()
        {
            string path = Fresh("roundtrip");
            var plans = new Dictionary<string, AreaMover.Placement> { ["Gym"] = new AreaMover.Placement { X = 1.5f, Z = -2, Yaw = 90 } };
            SaveFile.Write(path, JsonConvert.SerializeObject(plans));
            var read = SaveFile.Read<Dictionary<string, AreaMover.Placement>>(path, "test");
            Assert.Near(1.5f, read["Gym"].X, 0, "x");
            Assert.Near(90, read["Gym"].Yaw, 0, "yaw");
            Assert.False(File.Exists(path + ".tmp"), "no temporary file left behind");
        }

        [Test]
        private static void SecondWriteReplacesFirst()
        {
            string path = Fresh("replace");
            SaveFile.Write(path, "{\"a\":1}");
            SaveFile.Write(path, "{\"b\":2}");
            var read = SaveFile.Read<Dictionary<string, int>>(path, "test");
            Assert.Equal(1, read.Count, "entries");
            Assert.True(read.ContainsKey("b"), "the second save is what's there");
            Assert.False(File.Exists(path + ".tmp"), "no temporary file left behind");
        }

        [Test]
        private static void StampSeesSomethingElsesWriteOnce()
        {
            string path = Fresh("stamp");
            SaveFile.Write(path, "{\"a\":1}");
            var stamp = new FileStamp();
            stamp.Took(path);
            Assert.False(stamp.Changed(), "nothing's written it since");
            // Another game's copy swapped in (as the shared hideout writes one), a moment later.
            string other = path + ".other";
            File.WriteAllText(other, "{\"b\":2}");
            File.SetLastWriteTimeUtc(other, File.GetLastWriteTimeUtc(path).AddSeconds(2));
            File.Replace(other, path, null);
            Assert.True(stamp.Changed(), "written by something else");
            Assert.False(stamp.Changed(), "only once: it counts as read now");
            // Saved here: taken again, so it isn't read back.
            SaveFile.Write(path, "{\"c\":3}");
            stamp.Took(path);
            Assert.False(stamp.Changed(), "this mod's own save");
        }

        [Test]
        private static void StampWithNoFileNeverChanges()
        {
            Assert.False(new FileStamp().Changed(), "never taken");
        }

        [Test]
        private static void MissingFileIsNothing()
        {
            string path = Fresh("missing");
            Assert.Null(SaveFile.Read<Dictionary<string, int>>(path, "test"), "read");
            Assert.False(Setup.Logged.Any(l => l.StartsWith("Warning")), "nothing to warn about");
        }

        [Test]
        private static void SaveCutShortBeforeItsFirstSwapIsRecovered()
        {
            string path = Fresh("tmp");
            File.WriteAllText(path + ".tmp", "{\"kept\":7}");
            var read = SaveFile.Read<Dictionary<string, int>>(path, "test");
            Assert.Equal(7, read["kept"], "the temporary file's contents");
            Assert.True(File.Exists(path) && !File.Exists(path + ".tmp"), "it's been moved into place");
        }

        [Test]
        private static void UnreadableFileIsKeptAside()
        {
            string path = Fresh("bad");
            File.WriteAllText(path, "{ this isn't json");
            Assert.Null(SaveFile.Read<Dictionary<string, int>>(path, "the rooms are as built"), "read");
            Assert.True(File.Exists(path + ".bad"), ".bad copy");
            Assert.Equal("{ this isn't json", File.ReadAllText(path + ".bad"), ".bad contents");
            Assert.True(Setup.Logged.Any(l => l.Contains("the rooms are as built")), "the warning says what happens");
        }
    }
}
