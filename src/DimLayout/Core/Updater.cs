using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace DimLayout.Core
{
    /// <summary>更新清單 update.xml: &lt;update version="1.0.1" package="DimLayout-1.0.1.zip" sha256="..." /&gt;</summary>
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
            // 安裝包必須和清單在同一位置, 只允許寫檔名
            if (m.Package.Length == 0 || m.Package.Any(c => !(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_')) || m.Package.StartsWith("."))
                throw new InvalidDataException(Lang.T("更新清單中的安裝包檔名無效", "更新清单中的安装包文件名无效", "Invalid package file name in the update manifest"));
            if (m.Sha256.Length != 64) throw new InvalidDataException(Lang.T("更新清單缺少 SHA-256 驗證值", "更新清单缺少 SHA-256 校验值", "The update manifest has no SHA-256 checksum"));
            return m;
        }
    }

    public enum UpdateStatus { UpToDate, Installed, AlreadyInstalled, AvailableNotBundle }

    /// <summary>
    /// 外掛自動更新。不覆蓋正被 AutoCAD 佔用的 DLL, 而是:
    /// 下載 -> 驗證 SHA-256 -> 解壓到 bundle 內新的版本目錄 -> 最後改寫 PackageContents.xml 指向新目錄。
    /// 下次啟動 AutoCAD 時載入新版本; 中途失敗時舊版本不受影響。
    /// </summary>
    public sealed class Updater
    {
        private const long MaxBytes = 50L * 1024 * 1024;
        public static readonly string[] Frameworks = { "net48", "net8.0-windows", "net10.0-windows" };
        private readonly string _source;
        private readonly Version _current;
        private readonly string _bundle;    // null 表示不是從 bundle 載入(例如手動 NETLOAD)
        public Version Latest { get; private set; }

        public Updater(string source, Version current, string bundleRoot)
        { _source = (source ?? "").Trim(); _current = Normalize(current); _bundle = bundleRoot; }

        public static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        /// <summary>由 DLL 路徑 bundle\Contents\版本\框架\DimLayout.dll 反推 bundle 根目錄; 結構不符時返回 null。</summary>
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
            if (_source.Length == 0) throw new InvalidOperationException(Lang.T("沒有設定更新來源", "没有设置更新来源", "No update source is set"));
            UpdateManifest m = UpdateManifest.Parse(System.Text.Encoding.UTF8.GetString(Fetch(_source)).TrimStart('\uFEFF'));
            Latest = m.Version;
            if (m.Version <= _current) return UpdateStatus.UpToDate;
            if (_bundle == null) return UpdateStatus.AvailableNotBundle;

            // 多個 AutoCAD 同時啟動時只允許一個安裝, 其餘的拋 IOException, 由呼叫者處理
            using (new FileStream(Path.Combine(_bundle, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                if (InstalledVersion(_bundle) >= m.Version) return UpdateStatus.AlreadyInstalled;
                byte[] zip = Fetch(Sibling(_source, m.Package));
                using (SHA256 sha = SHA256.Create())
                {
                    string got = BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", "");
                    if (!string.Equals(got, m.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(Lang.T("安裝包驗證失敗, 已放棄更新", "安装包校验失败, 已放弃更新", "Package checksum mismatch; update abandoned"));
                }
                Install(zip, m.Version);
            }
            return UpdateStatus.Installed;
        }

        private void Install(byte[] zip, Version v)
        {
            string dir = Path.Combine(_bundle, "Contents", v.ToString());
            if (Directory.Exists(dir)) Directory.Delete(dir, true); // 上次中斷留下的, 尚未被引用
            using (var za = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                foreach (string fw in Frameworks)
                {
                    // 只取固定名稱的檔案, 不按壓縮包內的路徑寫入磁碟
                    ZipArchiveEntry e = za.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/') == fw + "/DimLayout.dll")
                        ?? throw new InvalidDataException(Lang.T("安裝包中缺少 ", "安装包中缺少 ", "Missing from the package: ") + fw + "/DimLayout.dll");
                    if (e.Length > MaxBytes) throw new InvalidDataException(Lang.T("安裝包內檔案過大", "安装包内文件过大", "A file in the package is too large"));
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
                if (p.Length != 5) throw new InvalidDataException(Lang.T("PackageContents.xml 結構不符, 請重新安裝", "PackageContents.xml 结构不符, 请重新安装", "Unexpected PackageContents.xml structure; please reinstall"));
                p[2] = v.ToString();
                c.SetAttributeValue("ModuleName", string.Join("/", p));
                if (c.Attribute("Version") != null) c.SetAttributeValue("Version", v.ToString());
            }
            doc.Save(tmp);
            File.Replace(tmp, file, file + ".bak");     // 原子切換; .bak 可用於手動退回上一版本
        }

        public static Version InstalledVersion(string bundle) =>
            Normalize(Version.Parse((string)XDocument.Load(Path.Combine(bundle, "PackageContents.xml")).Root.Attribute("AppVersion")));

        /// <summary>清理比上一版本更舊的目錄。保留目前版本和前一個版本, 刪不掉(被佔用)就留到下次。</summary>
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
                if (new FileInfo(src).Length > MaxBytes) throw new InvalidDataException(Lang.T("更新檔案過大", "更新文件过大", "The update file is too large"));
                return File.ReadAllBytes(src);
            }
            if (!src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Lang.T("更新來源只允許 https 地址或檔案路徑", "更新来源只允许 https 地址或文件路径", "The update source must be an https address or a file path"));
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaxBytes })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("DimLayout-Updater");
                using (HttpResponseMessage r = http.GetAsync(src).GetAwaiter().GetResult())
                {
                    if (r.StatusCode == System.Net.HttpStatusCode.NotFound)
                        throw new InvalidOperationException(Lang.T("更新來源還沒有發布任何版本", "更新来源还没有发布任何版本", "no release has been published at the update source yet"));
                    r.EnsureSuccessStatusCode();
                    if (r.RequestMessage.RequestUri.Scheme != "https") throw new InvalidOperationException(Lang.T("更新來源被重新導向到非 https 地址", "更新来源被重定向到非 https 地址", "The update source redirected to a non-https address"));
                    return r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                }
            }
        }
    }
}
