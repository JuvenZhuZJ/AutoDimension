using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace DimLayout.Core
{
    /// <summary>更新清单 update.xml: &lt;update version="1.0.1" package="DimLayout-1.0.1.zip" sha256="..." /&gt;</summary>
    public sealed class UpdateManifest
    {
        public Version Version; public string Package, Sha256;

        public static UpdateManifest Parse(string xml)
        {
            XElement e = XDocument.Parse(xml).Root;
            var m = new UpdateManifest
            {
                Version = Updater.Normalize(Version.Parse((string)e.Attribute("version") ?? "")),
                Package = (string)e.Attribute("package") ?? "",
                Sha256 = ((string)e.Attribute("sha256") ?? "").Trim()
            };
            // 安装包必须和清单在同一位置, 只允许写文件名
            if (m.Package.Length == 0 || m.Package.Any(c => !(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_')) || m.Package.StartsWith("."))
                throw new InvalidDataException("更新清单中的安装包文件名无效");
            if (m.Sha256.Length != 64) throw new InvalidDataException("更新清单缺少 SHA-256 校验值");
            return m;
        }
    }

    public enum UpdateStatus { UpToDate, Installed, AlreadyInstalled, AvailableNotBundle }

    /// <summary>
    /// 插件自动更新。不覆盖正被 AutoCAD 占用的 DLL, 而是:
    /// 下载 -> 校验 SHA-256 -> 解压到 bundle 内新的版本目录 -> 最后改写 PackageContents.xml 指向新目录。
    /// 下次启动 AutoCAD 时加载新版本; 中途失败时旧版本不受影响。
    /// </summary>
    public sealed class Updater
    {
        private const long MaxBytes = 50L * 1024 * 1024;
        public static readonly string[] Frameworks = { "net48", "net8.0-windows" };
        private readonly string _source;
        private readonly Version _current;
        private readonly string _bundle;    // null 表示不是从 bundle 加载(例如手动 NETLOAD)
        public Version Latest { get; private set; }

        public Updater(string source, Version current, string bundleRoot)
        { _source = (source ?? "").Trim(); _current = Normalize(current); _bundle = bundleRoot; }

        public static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        /// <summary>由 DLL 路径 bundle\Contents\版本\框架\DimLayout.dll 反推 bundle 根目录; 结构不符时返回 null。</summary>
        public static string FindBundle(string dll)
        {
            if (string.IsNullOrEmpty(dll)) return null;
            DirectoryInfo contents = new FileInfo(dll).Directory?.Parent?.Parent;
            string root = contents?.Parent?.FullName;
            return root != null && string.Equals(contents.Name, "Contents", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(root, "PackageContents.xml")) ? root : null;
        }

        public UpdateStatus Run()
        {
            if (_source.Length == 0) throw new InvalidOperationException("没有设置更新源");
            UpdateManifest m = UpdateManifest.Parse(System.Text.Encoding.UTF8.GetString(Fetch(_source)).TrimStart('\uFEFF'));
            Latest = m.Version;
            if (m.Version <= _current) return UpdateStatus.UpToDate;
            if (_bundle == null) return UpdateStatus.AvailableNotBundle;

            // 多个 AutoCAD 同时启动时只允许一个安装, 其余的抛 IOException, 由调用者处理
            using (new FileStream(Path.Combine(_bundle, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                if (InstalledVersion(_bundle) >= m.Version) return UpdateStatus.AlreadyInstalled;
                byte[] zip = Fetch(Sibling(_source, m.Package));
                using (SHA256 sha = SHA256.Create())
                {
                    string got = BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", "");
                    if (!string.Equals(got, m.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("安装包校验失败, 已放弃更新");
                }
                Install(zip, m.Version);
            }
            return UpdateStatus.Installed;
        }

        private void Install(byte[] zip, Version v)
        {
            string dir = Path.Combine(_bundle, "Contents", v.ToString());
            if (Directory.Exists(dir)) Directory.Delete(dir, true); // 上次中断留下的, 尚未被引用
            using (var za = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                foreach (string fw in Frameworks)
                {
                    // 只取固定名称的文件, 不按压缩包内的路径写盘
                    ZipArchiveEntry e = za.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/') == fw + "/DimLayout.dll")
                        ?? throw new InvalidDataException("安装包中缺少 " + fw + "/DimLayout.dll");
                    if (e.Length > MaxBytes) throw new InvalidDataException("安装包内文件过大");
                    Directory.CreateDirectory(Path.Combine(dir, fw));
                    using (Stream s = e.Open())
                    using (FileStream f = File.Create(Path.Combine(dir, fw, "DimLayout.dll"))) s.CopyTo(f);
                }

            string file = Path.Combine(_bundle, "PackageContents.xml"), tmp = file + ".new";
            XDocument doc = XDocument.Load(file);
            doc.Root.SetAttributeValue("AppVersion", v.ToString());
            foreach (XElement c in doc.Descendants("ComponentEntry"))
            {
                string[] p = ((string)c.Attribute("ModuleName") ?? "").Split('/');  // ./Contents/版本/框架/DimLayout.dll
                if (p.Length != 5) throw new InvalidDataException("PackageContents.xml 结构不符, 请重新安装");
                p[2] = v.ToString();
                c.SetAttributeValue("ModuleName", string.Join("/", p));
                if (c.Attribute("Version") != null) c.SetAttributeValue("Version", v.ToString());
            }
            doc.Save(tmp);
            File.Replace(tmp, file, file + ".bak");     // 原子切换; .bak 可用于手动退回上一版本
        }

        public static Version InstalledVersion(string bundle) =>
            Normalize(Version.Parse((string)XDocument.Load(Path.Combine(bundle, "PackageContents.xml")).Root.Attribute("AppVersion")));

        /// <summary>清理比上一版本更旧的目录。保留当前版本和前一个版本, 删不掉(被占用)就留到下次。</summary>
        public static void CleanOld(string bundle, Version running)
        {
            running = Normalize(running);
            var old = new DirectoryInfo(Path.Combine(bundle, "Contents")).GetDirectories()
                .Select(d => (dir: d, ver: Version.TryParse(d.Name, out Version v) ? v : null))
                .Where(x => x.ver != null && x.ver < running).OrderByDescending(x => x.ver).Skip(1);
            foreach (var x in old)
                try { x.dir.Delete(true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }

        private static bool IsWeb(string s) => s.IndexOf("://", StringComparison.Ordinal) > 0;

        private static string Sibling(string source, string name) =>
            IsWeb(source) ? new Uri(new Uri(source), name).ToString() : Path.Combine(Path.GetDirectoryName(source), name);

        private static byte[] Fetch(string src)
        {
            if (!IsWeb(src))
            {
                if (new FileInfo(src).Length > MaxBytes) throw new InvalidDataException("更新文件过大");
                return File.ReadAllBytes(src);
            }
            if (!src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("更新源只允许 https 地址或文件路径");
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaxBytes })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("DimLayout-Updater");
                using (HttpResponseMessage r = http.GetAsync(src).GetAwaiter().GetResult())
                {
                    r.EnsureSuccessStatusCode();
                    if (r.RequestMessage.RequestUri.Scheme != "https") throw new InvalidOperationException("更新源被重定向到非 https 地址");
                    return r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                }
            }
        }
    }
}
