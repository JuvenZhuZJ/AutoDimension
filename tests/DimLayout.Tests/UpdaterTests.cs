using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using DimLayout.Core;
using Xunit;

namespace DimLayout.Tests
{
    public sealed class UpdaterTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "dl-" + Guid.NewGuid().ToString("N"));
        private string Bundle => Path.Combine(_root, "DimLayout.bundle");
        private string Source => Path.Combine(_root, "src", "update.xml");
        private string Xml => File.ReadAllText(Path.Combine(Bundle, "PackageContents.xml"));

        public UpdaterTests()
        {
            // 使用儲存庫中真正的 PackageContents.xml 模板
            DirectoryInfo d = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(d.FullName, "dist.proj"))) d = d.Parent;
            Directory.CreateDirectory(Path.Combine(Bundle, "Contents", "1.0.0", "net48"));
            Directory.CreateDirectory(Path.GetDirectoryName(Source));
            File.WriteAllText(Path.Combine(Bundle, "PackageContents.xml"),
                File.ReadAllText(Path.Combine(d.FullName, "bundle", "PackageContents.xml")).Replace("0.0.0", "1.0.0"));
            File.WriteAllText(Path.Combine(Bundle, "Contents", "1.0.0", "net48", "DimLayout.dll"), "old");
        }
        public void Dispose() => Directory.Delete(_root, true);

        private void Publish(string ver, string sha = null, params string[] entries)
        {
            if (entries.Length == 0) entries = new[] { "net48/DimLayout.dll", "net8.0-windows/DimLayout.dll", "net10.0-windows/DimLayout.dll" };
            string zip = Path.Combine(_root, "src", "p.zip");
            File.Delete(zip);
            using (ZipArchive z = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (string e in entries) using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write("new " + ver);
            sha ??= Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
            File.WriteAllText(Source, $"<update version=\"{ver}\" package=\"p.zip\" sha256=\"{sha}\" />");
        }
        private Updater U(string bundle, string cur = "1.0.0.0") => new Updater(Source, new Version(cur), bundle);

        [Fact]
        public void InstallsSideBySideAndSwitches()
        {
            Publish("1.2.0");
            Assert.Equal(UpdateStatus.Installed, U(Bundle).Run());
            Assert.Equal("new 1.2.0", File.ReadAllText(Path.Combine(Bundle, "Contents", "1.2.0", "net48", "DimLayout.dll")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(Bundle, "Contents", "1.0.0", "net48", "DimLayout.dll")));
            Assert.Contains("./Contents/1.2.0/net48/DimLayout.dll", Xml);
            Assert.Contains("./Contents/1.2.0/net8.0-windows/DimLayout.dll", Xml);
            Assert.Contains("./Contents/1.2.0/net10.0-windows/DimLayout.dll", Xml);
            Assert.True(File.Exists(Path.Combine(Bundle, "Contents", "1.2.0", "net10.0-windows", "DimLayout.dll")));
            Assert.DoesNotContain("1.0.0/", Xml);
            Assert.Equal(new Version(1, 2, 0), Updater.InstalledVersion(Bundle));
            Assert.Equal(UpdateStatus.AlreadyInstalled, U(Bundle).Run());   // 未重新啟動前再次檢查
        }

        [Theory] [InlineData("1.0.0")] [InlineData("0.9.0")]
        public void NeverDowngrades(string v) { Publish(v); Assert.Equal(UpdateStatus.UpToDate, U(Bundle).Run()); }

        [Fact]
        public void BadHashOrBadPackageLeavesOldVersion()
        {
            string before = Xml;
            Publish("2.0.0", new string('0', 64));
            Assert.Throws<InvalidDataException>(() => U(Bundle).Run());
            Publish("2.0.0", null, "../../evil.dll", "net48/DimLayout.dll");
            Assert.Throws<InvalidDataException>(() => U(Bundle).Run());
            Assert.Equal(before, Xml);
            Publish("2.0.0");       // 修好後可以重試
            Assert.Equal(UpdateStatus.Installed, U(Bundle).Run());
        }

        [Fact]
        public void NotBundleOnlyNotifies() { Publish("2.0.0"); Assert.Equal(UpdateStatus.AvailableNotBundle, U(null).Run()); }

        [Theory] [InlineData("../p.zip")] [InlineData("https://x/p.zip")] [InlineData("..")] [InlineData("a\\\\b.zip")]
        public void RejectsPackageElsewhere(string p) => Assert.Throws<InvalidDataException>(() =>
            UpdateManifest.Parse($"<update version=\"9.0.0\" package=\"{p}\" sha256=\"{new string('a', 64)}\"/>"));

        [Fact]
        public void RejectsPlainHttp() =>
            Assert.Throws<InvalidOperationException>(() => new Updater("http://example.com/update.xml", new Version(1, 0), Bundle).Run());

        [Fact]
        public void FindsBundleAndCleansOld()
        {
            string dll = Path.Combine(Bundle, "Contents", "1.0.0", "net48", "DimLayout.dll");
            Assert.Equal(Bundle, Updater.FindBundle(dll));
            Assert.Null(Updater.FindBundle(Path.Combine(_root, "bin", "Release", "net48", "DimLayout.dll")));
            foreach (string v in new[] { "0.8.0", "0.9.0", "1.1.0" }) Directory.CreateDirectory(Path.Combine(Bundle, "Contents", v));
            Updater.CleanOld(Bundle, new Version(1, 0, 0, 0));
            Assert.Equal(new[] { "0.9.0", "1.0.0", "1.1.0" },
                Directory.GetDirectories(Path.Combine(Bundle, "Contents")).Select(Path.GetFileName).OrderBy(x => x));
        }
    }
}
