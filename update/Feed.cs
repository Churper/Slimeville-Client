// The caller owns the empty staging directory,
// cleanup on failure, durable version floor and activation. This code never runs a payload.
using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Cache;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Slimeville.Update {
  internal static class Feed {
#if LOOPBACK_TLS
    const string LocalBase = TlsTest.Base;
#else
    const string LocalBase = "https://updates.slimeville.online/windows/x64/";
#endif
    const string ManifestName = "latest.txt", SignatureName = "latest.sig";
    const int ManifestMax = 4096, SignatureMax = 2048;
    const int MiB = 1024 * 1024, ZipMax = 8 * MiB, FileMax = 4 * MiB, TotalMax = 12 * MiB;
    const FileAttributes Forbidden = FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device;
    static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
    static readonly string[] Names = {
      "LICENSE.txt", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
      "NOTICE.txt", "Slimeville.exe", "WebView2Loader.dll"
    };

    sealed class Manifest {
      internal int Build;
      internal string Archive;
      internal readonly string[] Hashes = new string[Names.Length];
    }

    static void Require(bool valid, string reason) {
      if (!valid) throw new InvalidDataException(reason);
    }

    static byte[] Read(Stream stream, long length, int limit) {
      Require(length == -1 || (length > 0 && length <= limit), "Invalid update length.");
      using (var bytes = new MemoryStream(length > 0 ? (int)length : 0)) {
        var block = new byte[Math.Min(16384, limit)];
        int count;
        while ((count = stream.Read(block, 0, Math.Min(block.Length, limit + 1 - (int)bytes.Length))) > 0) {
          Require(bytes.Length + count <= limit, "Update exceeds size limit.");
          bytes.Write(block, 0, count);
        }
        Require(bytes.Length > 0 && (length == -1 || bytes.Length == length), "Incomplete update.");
        return bytes.ToArray();
      }
    }

    // All names originate below from literals or a verified positive decimal build.
    static byte[] Download(string name, int limit) {
      Require(String.Equals(Channel.Base, LocalBase, StringComparison.Ordinal), "Unknown update channel.");
      var request = WebRequest.CreateHttp(LocalBase + name);
      request.Proxy = null;
      request.AllowAutoRedirect = false;
      request.UseDefaultCredentials = false;
      request.KeepAlive = false;
      request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
      request.MaximumResponseHeadersLength = 16;
      request.Timeout = request.ReadWriteTimeout = 5000;
#if LOOPBACK_TLS
      TlsTest.Bind(request);
#endif
      // A per-read timeout alone cannot bound a slow response.
      using (var deadline = new Timer(_ => request.Abort(), null, 30000, Timeout.Infinite))
      using (var response = (HttpWebResponse)request.GetResponse()) {
        Require(response.StatusCode == HttpStatusCode.OK && response.ResponseUri == request.RequestUri
          && String.IsNullOrEmpty(response.ContentEncoding), "Unexpected update response.");
        using (var stream = response.GetResponseStream()) return Read(stream, response.ContentLength, limit);
      }
    }

    static string Hash(byte[] data) {
      using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    static bool IsHash(string value) {
      if (value.Length != 64) return false;
      foreach (char c in value) if (!(c >= 'A' && c <= 'F' || c >= '0' && c <= '9')) return false;
      return true;
    }

    static Manifest Authenticate(byte[] data, byte[] signature) {
      string encoded = StrictUtf8.GetString(signature);
      byte[] raw = Convert.FromBase64String(encoded);
      Require(Convert.ToBase64String(raw) == encoded, "Noncanonical signature.");
      using (var rsa = new RSACng()) {
        rsa.FromXmlString(Channel.PublicKey);
        Require(rsa.KeySize >= 3072 && raw.Length == rsa.KeySize / 8 &&
          rsa.VerifyData(data, raw, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
          "Update signature rejected.");
      }

      string[] lines = StrictUtf8.GetString(data).Split('\n');
      Require(lines.Length == Names.Length + 4 && lines[0] == "Slimeville-Windows-x64-v1"
        && lines[lines.Length-1] == "", "Invalid update format.");
      var manifest = new Manifest();
      Require(Int32.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out manifest.Build)
        && manifest.Build > 0 && lines[1] == manifest.Build.ToString(CultureInfo.InvariantCulture),
        "Invalid build number.");
      Require(IsHash(lines[2]), "Invalid archive hash.");
      manifest.Archive = lines[2];
      for (int i = 0; i < Names.Length; i++) {
        string line = lines[i+3];
        Require(line.Length == 66 + Names[i].Length && line.Substring(64) == "  " + Names[i]
          && IsHash(line.Substring(0,64)), "Invalid signed file entry.");
        manifest.Hashes[i] = line.Substring(0,64);
      }
      return manifest;
    }

    static byte[][] Unpack(byte[] data, Manifest manifest) {
      Require(Hash(data) == manifest.Archive, "Archive hash mismatch.");
      var payload = new byte[Names.Length][];
      using (var zip = new ZipArchive(new MemoryStream(data,false), ZipArchiveMode.Read)) {
        Require(zip.Entries.Count == Names.Length, "Wrong payload count.");
        int remaining = TotalMax;
        foreach (var entry in zip.Entries) {
          int i = Array.IndexOf(Names, entry.FullName);
          Require(i >= 0 && payload[i] == null, "Unexpected or duplicate archive entry.");
          int type = (entry.ExternalAttributes >> 16) & 0xF000;
          Require((type == 0 || type == 0x8000) && ((FileAttributes)entry.ExternalAttributes & Forbidden) == 0,
            "Only regular files are allowed.");
          using (var stream = entry.Open())
            payload[i] = Read(stream, entry.Length, Math.Min(FileMax, remaining));
          Require(Hash(payload[i]) == manifest.Hashes[i], "Payload hash mismatch.");
          remaining -= payload[i].Length;
        }
      }
      return payload;
    }

    static string Folder(string path, bool empty) {
      Require(!String.IsNullOrWhiteSpace(path), "Missing update directory.");
      var folder = new DirectoryInfo(Path.GetFullPath(path));
      for (var parent = folder; parent != null; parent = parent.Parent)
        Require(parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) == 0,
          "Invalid update directory.");
      int count = 0;
      foreach (var item in folder.EnumerateFileSystemInfos()) {
        Require(!empty, "Staging directory must be empty.");
        Require((item.Attributes & Forbidden) == 0 && (item.Name == ManifestName ||
          item.Name == SignatureName || Array.IndexOf(Names, item.Name) >= 0), "Unexpected installed entry.");
        count++;
      }
      Require(empty || count == Names.Length + 2, "Incomplete installed update.");
      return folder.FullName;
    }

    // The Framework has no managed hard-link count. Check the handle that we hash.
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoByHandle {
      internal FileAttributes Attributes;
      internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
      internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoByHandle info);

    internal static string PortableHash(string directory) {
      return Hash(Installed(directory,Channel.PortableFile,FileMax));
    }

    static byte[] Installed(string directory, string name, int limit) {
      using (var stream = new FileStream(Path.Combine(directory,name), FileMode.Open, FileAccess.Read, FileShare.Read)) {
        FileInfoByHandle info;
        Require(GetFileInformationByHandle(stream.SafeFileHandle, out info) && info.Links == 1 &&
          (info.Attributes & Forbidden) == 0, "Invalid installed file.");
        return Read(stream, stream.Length, limit);
      }
    }

    static void WriteNew(string directory, string name, byte[] data) {
      using (var stream = new FileStream(Path.Combine(directory,name), FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
        stream.Write(data, 0, data.Length);
        stream.Flush(true);
      }
    }

    internal static int Fetch(int currentBuild, string target) {
      Require(currentBuild >= 0, "Invalid current build.");
      string directory = Folder(target, true);
      byte[] text = Download(ManifestName, ManifestMax);
      byte[] signature = Download(SignatureName, SignatureMax);
      var manifest = Authenticate(text, signature);
      if (manifest.Build <= currentBuild) return 0;
      string archive = manifest.Build.ToString(CultureInfo.InvariantCulture) + ".zip";
      byte[][] payload = Unpack(Download(archive, ZipMax), manifest);
      // Nothing reaches disk before every signed file is validated.
      for (int i = 0; i < Names.Length; i++) WriteNew(directory, Names[i], payload[i]);
      WriteNew(directory, ManifestName, text);
      WriteNew(directory, SignatureName, signature);
      Verify(directory, manifest.Build);
      return manifest.Build;
    }

    internal static void Verify(string directory, int build) {
      Require(VerifiedBuild(directory)==build,"Unexpected installed build.");
    }
    internal static void Retire(string directory,int build) {
      // Only retire an intact, signed version in its entirety. Leave foreign
      // files, quarantine and the separate WebView data folder alone.
      Verify(directory,build);
      foreach(var name in Names)File.Delete(Path.Combine(directory,name));
      File.Delete(Path.Combine(directory,SignatureName));
      File.Delete(Path.Combine(directory,ManifestName));
      Directory.Delete(directory,false);
    }
    internal static int VerifiedBuild(string directory) {
      directory = Folder(directory, false);
      var manifest = Authenticate(Installed(directory, ManifestName, ManifestMax),
        Installed(directory, SignatureName, SignatureMax));
      int remaining = TotalMax;
      for (int i = 0; i < Names.Length; i++) {
        byte[] bytes = Installed(directory, Names[i], Math.Min(FileMax, remaining));
        Require(Hash(bytes) == manifest.Hashes[i], "Installed file hash mismatch.");
        remaining -= bytes.Length;
      }
      return manifest.Build;
    }
  }
}
