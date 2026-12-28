// Only a verified, healthy native build can request its own embedded launcher
// upgrade. No network endpoint, file argument or renderer message is accepted.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

namespace Slimeville.Update {
  static class Maintenance {
    static readonly string Self=Assembly.GetExecutingAssembly().Location;
    static readonly string Root=NativeUpdate.Root;
    static readonly string Install=Directory.GetParent(Root).FullName;
    static readonly string Entry=Path.Combine(Install,NativeUpdate.Portable?Channel.PortableFile:"Start.exe");
    static bool ValidLocation() {
      if(!NativeUpdate.Portable && Install!=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Channel.Folder))return false;
      return Self==Path.Combine(Install,NativeUpdate.Portable?Channel.PortableData:"profile","v"+Channel.Build,"Slimeville.exe");
    }
    static string Hash(string path) {
      using(var input=File.OpenRead(path))
      using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
    }

    static bool NeedsUpgrade() {
      if(string.IsNullOrEmpty(Channel.Package) || !ValidLocation() || !File.Exists(Entry))return false;
      var installed=FileVersionInfo.GetVersionInfo(Entry);
      var build=FileVersionInfo.GetVersionInfo(Self);
      return new Version(installed.FileMajorPart,installed.FileMinorPart,installed.FileBuildPart,installed.FilePrivatePart)
        < new Version(build.FileMajorPart,build.FileMinorPart,build.FileBuildPart,build.FilePrivatePart);
    }
    internal static void AfterClose() {
      try {
        if(!NeedsUpgrade())return;
        using(var child=Process.Start(new ProcessStartInfo(Self,"--maintain-launcher") {
          WorkingDirectory=Path.GetDirectoryName(Self),UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden
        })){}
      } catch(Exception) { /* Retry after the next healthy session. */ }
    }
    static void Check(bool ok){if(!ok)throw new InvalidDataException();}
    static FileStream Claim() {
      for(int i=0;i<100;i++){
        try { return new FileStream(Path.Combine(Root,"lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException){Thread.Sleep(100);}
      }
      throw new IOException();
    }
    static void Extract(string resource,string path,string digest) {
      using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
      using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
        input.CopyTo(output);output.Flush(true);
      }
      Check(Hash(path)==digest);
    }
    static void ReplacePortable() {
      string original=Environment.GetEnvironmentVariable("SLIMEVILLE_PORTABLE_HASH");
      string next=Path.Combine(Root,"launcher-"+Guid.NewGuid().ToString("N")+".tmp");
      string backup=Path.Combine(Root,"previous-launcher.bak");
      try {
        Extract("portable.exe",next,Channel.Replacement);
        Check(Feed.PortableHash(Install)==original);
        if(File.Exists(backup))Check((File.GetAttributes(backup)&FileAttributes.ReparsePoint)==0);
        // Both files are on the same volume. Never delete the running copy
        // first. A sharing violation leaves the old launcher usable for retry.
        File.Replace(next,Entry,backup);
        try { Check(Feed.PortableHash(Install)==Channel.Replacement); }
        catch {
          if(Hash(backup)==original)File.Replace(backup,Entry,null);
          throw;
        }
      } finally {File.Delete(next);}
    }
    static void Upgrade() {
      Check(ValidLocation());
      using(Claim()) {
        Feed.Verify(Path.GetDirectoryName(Self),Channel.Build);
        Check(File.ReadAllText(Path.Combine(Root,"state")).StartsWith(Channel.Build+" ",StringComparison.Ordinal));
        Check(NeedsUpgrade());
        // Wait for Windows to release the entry image after the launcher exits.
        for(int i=0;i<60;i++){
          try { using(File.Open(Entry,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){} break; }
          catch(IOException){if(i==59)throw;Thread.Sleep(100);}
        }
        if(NativeUpdate.Portable){ReplacePortable();return;}
        string msi=Path.Combine(Root,"entry-"+Guid.NewGuid().ToString("N")+".msi");
        try {
          Extract("slimeville.msi",msi,Channel.Package);
          using(var hold=new FileStream(msi,FileMode.Open,FileAccess.Read,FileShare.Read)){
            Check(Hash(msi)==Channel.Package);
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),
              "/i \""+msi+"\" /qn /norestart REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable") {
              UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Root
            };
            using(var p=Process.Start(info)){p.WaitForExit();Check(p.ExitCode==0);}
          }
          Check(Hash(Entry)==Channel.Replacement);
        } finally {File.Delete(msi);}
      }
    }
    internal static bool RunIfRequested() {
      var args=Environment.GetCommandLineArgs();
      if(args.Length!=2||args[1]!="--maintain-launcher")return false;
      string outcome;
      try {Upgrade();outcome="updated";}
      catch(Exception e){outcome="failed "+e.GetType().Name;}
      if(ValidLocation())
        try {File.WriteAllText(Path.Combine(Root,"service-result"),Channel.Build+" "+outcome);} catch(IOException){} catch(UnauthorizedAccessException){}
      return true;
    }
  }
}
