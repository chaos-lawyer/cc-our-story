// Licensed under the MIT License.
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class PrivateFontsTests {
    [Fact]
    public void OnlyKnownFilesInCompletePrivatePackAreServed() {
        var root = Directory.CreateTempSubdirectory();
        try {
            var directory = root.CreateSubdirectory("fonts");
            string FilePath(string name) => Path.Combine(directory.FullName, name + ".woff2");
            File.WriteAllText(FilePath("heart"), "local");
            using (var partial = new PrivateFonts(root.FullName).Open("heart")) {
                Assert.True(partial == null || partial.Length != 5);
            }
            foreach (var name in new[] { "han4e00", "han5600", "han5e00", "han6600", "han6e00",
                "han7600", "han7e00", "han8600", "han8e00", "han9600", "other", "unexpected" }) {
                File.WriteAllText(FilePath(name), name);
            }
            var fonts = new PrivateFonts(root.FullName);
            Assert.True(fonts.Enabled);
            using (var reader = new StreamReader(fonts.Open("heart")!)) {
                Assert.Equal("local", reader.ReadToEnd());
            }
            Assert.Null(fonts.Open("unexpected"));
            Assert.Null(fonts.Open("../fonts/heart"));
            File.Delete(FilePath("heart"));
            Assert.Null(fonts.Open("heart"));
            if (!OperatingSystem.IsWindows()) {
                File.CreateSymbolicLink(FilePath("heart"), FilePath("unexpected"));
                Assert.Null(fonts.Open("heart"));
            }
        } finally {
            root.Delete(true);
        }
    }
}
