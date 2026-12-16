using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ReportPhoto
{
    [DataContract]
    internal sealed class UpdateInfo
    {
        [DataMember(Name = "version")] public string Number { get; set; }
        [DataMember(Name = "size")] public int Size { get; set; }
        [DataMember(Name = "sha256")] public string Hash { get; set; }
        [DataMember(Name = "signature")] public string Signature { get; set; }
        public Version Version { get { return new Version(Number); } }

        public byte[] Payload()
        {
            return Encoding.ASCII.GetBytes(Updates.Repository + "|" + Updates.Asset + "|" +
                Number + "|" + Size.ToString(CultureInfo.InvariantCulture) + "|" + Hash);
        }
    }

    internal sealed class Updates
    {
        internal const string Repository = "Yunchaeshin/report-photo-resizer";
        internal const string Asset = "ReportPhoto.exe";
        const string Channel = "https://github.com/" + Repository + "/releases/";
        const int ManifestLimit = 8192;
        const int FileLimit = 16 * 1024 * 1024;
        public static readonly Version Current = new Version(typeof(Updates).Assembly.GetName().Version.ToString(3));
        readonly string root, publicKey;
        readonly Version running;
        readonly Func<string, int, byte[]> fetch;

        public Updates() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Yunchaeshin", "ReportPhoto", "updates"), Current, PinnedKey(), Download) { }

        internal Updates(string directory, Version version, string key, Func<string, int, byte[]> getter)
        {
            root = directory;
            running = version;
            publicKey = key;
            fetch = getter;
        }

        internal static string PinnedKey()
        {
            using (var key = typeof(Updates).Assembly.GetManifestResourceStream("UpdateKey.xml"))
            using (var sr = new StreamReader(key)) return sr.ReadToEnd();
        }

        internal static bool Trusted(Uri uri)
        {
            return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                ((uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/" + Repository + "/releases/", StringComparison.Ordinal)) ||
                 uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");
        }

        internal static byte[] Download(string address, int limit)
        {
            var uri = new Uri(address);
            for (int hops = 0; hops < 5 && Trusted(uri); hops++)
            {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.Timeout = request.ReadWriteTimeout = 12000;
                request.UserAgent = "ReportPhoto/" + Current;
                request.AllowAutoRedirect = false;
                request.UseDefaultCredentials = false;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                    {
                        uri = new Uri(uri, response.Headers["Location"]);
                        continue;
                    }
                    if (status != 200 || response.ContentLength > limit) throw new InvalidDataException();
                    using (var input = response.GetResponseStream())
                    using (var output = new MemoryStream())
                    {
                        var buffer = new byte[16384];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length + read > limit) throw new InvalidDataException();
                            output.Write(buffer, 0, read);
                        }
                        return output.ToArray();
                    }
                }
            }
            throw new InvalidDataException("Unexpected update location.");
        }

        internal UpdateInfo VerifyManifest(byte[] data)
        {
            if (data.Length > ManifestLimit) throw new InvalidDataException();
            UpdateInfo info;
            using (var buffer = new MemoryStream(data))
                info = (UpdateInfo)new DataContractJsonSerializer(typeof(UpdateInfo)).ReadObject(buffer);
            if (info == null || !Regex.IsMatch(info.Number ?? "", @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
                info.Version.ToString() != info.Number || info.Size <= 0 || info.Size > FileLimit ||
                !Regex.IsMatch(info.Hash ?? "", @"\A[0-9A-F]{64}\z") || string.IsNullOrEmpty(info.Signature))
                throw new InvalidDataException();
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(publicKey);
                if (!rsa.VerifyData(info.Payload(), "SHA256", Convert.FromBase64String(info.Signature)))
                    throw new InvalidDataException("Invalid update signature.");
            }
            return info;
        }

        static bool ValidBytes(UpdateInfo m, Stream input)
        {
            if (input.Length != m.Size) return false;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "") == m.Hash;
        }

        static bool ValidFile(UpdateInfo m, string path)
        {
            using (var stream = File.OpenRead(path))
                return ValidBytes(m, stream) && FileVersionInfo.GetVersionInfo(path).ProductVersion == m.Number;
        }

        // Never replace an in-use EXE. Publish a complete, verified directory
        // in one rename. A failed check leaves the current app untouched.
        public Version Check()
        {
            byte[] manifest = fetch(Channel + "latest/download/update.json", ManifestLimit);
            UpdateInfo m = VerifyManifest(manifest);
            if (m.Version <= running) return running;
            UpdateInfo ready;
            if (FindNewer(out ready) != null && ready.Version >= m.Version) return ready.Version;
            var content = fetch(Channel + "download/v" + m.Number + "/" + Asset, m.Size);
            using (var data = new MemoryStream(content))
                if (!ValidBytes(m, data)) throw new InvalidDataException("Invalid download.");
            Directory.CreateDirectory(root);
            string id = Guid.NewGuid().ToString("N");
            string staging = Path.Combine(root, ".pending-" + id);
            string dest = Path.Combine(root, "v" + m.Number + "-" + id);
            Directory.CreateDirectory(staging);
            string file = Path.Combine(staging, Asset);
            string meta = Path.Combine(staging, "update.json");
            try
            {
                File.WriteAllBytes(file, content);
                File.WriteAllBytes(meta, manifest);
                if (!ValidFile(m, file)) throw new InvalidDataException("Incorrect app version.");
                Directory.Move(staging, dest);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    File.Delete(file);
                    File.Delete(meta);
                    Directory.Delete(staging);
                }
            }
            return m.Version;
        }

        internal string FindNewer(out UpdateInfo latest)
        {
            latest = null;
            if (!Directory.Exists(root)) return null;
            string result = null;
            foreach (var dir in Directory.EnumerateDirectories(root, "v*"))
            {
                try
                {
                    var meta = new FileInfo(Path.Combine(dir, "update.json"));
                    if (!meta.Exists || meta.Length > ManifestLimit) continue;
                    var m = VerifyManifest(File.ReadAllBytes(meta.FullName));
                    if (m.Version <= running || (latest != null && m.Version <= latest.Version)) continue;
                    var path = Path.Combine(dir, Asset);
                    if (!ValidFile(m, path)) continue;
                    latest = m;
                    result = path;
                }
                catch (Exception) { /* Ignore incomplete or modified local copies. */ }
            }
            return result;
        }

        static string QuotePath(string s)
        {
            if (s.Contains("\"")) throw new ArgumentException();
            return "\"" + s + new string('\\', s.Length - s.TrimEnd('\\').Length) + "\"";
        }

        public bool StartNewer(string[] paths)
        {
            try
            {
                UpdateInfo info;
                var path = FindNewer(out info);
                if (path == null) return false;
                // Keep a read lock on the verified file until process creation.
                using (var file = File.OpenRead(path))
                {
                    if (!ValidBytes(info, file)) return false;
                    using (var child = Process.Start(new ProcessStartInfo(path, string.Join(" ", paths.Select(p => QuotePath(Path.GetFullPath(p)))))
                        { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) }))
                        return child != null;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
