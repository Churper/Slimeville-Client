using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.Text;
using System.Threading;

namespace Slimeville.Update {
  internal static class Bootstrap {
    static readonly string Entry = Assembly.GetExecutingAssembly().Location;
    static readonly bool Portable = !String.Equals(Path.GetFileName(Entry),"Start.exe",StringComparison.OrdinalIgnoreCase);
    static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Portable?Channel.PortableData:"profile");
    static string At(string name) => Path.Combine(Root,name);
    static string Version(int build) => At("v" + build.ToString(CultureInfo.InvariantCulture));
    static void Log(string line) { File.AppendAllText(At("events.log"),line+"\n"); }
    static int current, previous, highest;

    static bool Valid(int build) {
      if(build<=0)return false;
      try { Feed.Verify(Version(build),build); return true; }
      catch(Exception) { Log("rejected installed "+build); return false; }
    }

    // Never edit a running executable. 'current' only changes once the native
    // client acknowledges the real game document. A crash cannot promote a trial.
    static void Save(int good,int backup,int seen) {
      string temp=At("state-"+Guid.NewGuid().ToString("N"));
      using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
        var bytes=Encoding.ASCII.GetBytes(good+" "+backup+" "+seen);
        f.Write(bytes,0,bytes.Length);
        f.Flush(true);
      }
      if(File.Exists(At("state")))File.Replace(temp,At("state"),null);
      else File.Move(temp,At("state"));
      current=good;previous=backup;highest=seen;
    }

    static void InstallSeed() {
      int build=Channel.Build;
      if(Directory.Exists(Version(build))) {
        if(Valid(build))return;
        Directory.Move(Version(build),At("damaged-"+Guid.NewGuid().ToString("N")));
      }
      string seed=At("seed-"+Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(seed);
      var assembly=Assembly.GetExecutingAssembly();
      foreach(string name in assembly.GetManifestResourceNames()) {
        if(!name.StartsWith("seed.",StringComparison.Ordinal))continue;
        using(var input=assembly.GetManifestResourceStream(name))
        using(var output=new FileStream(Path.Combine(seed,name.Substring(5)),FileMode.CreateNew))
          input.CopyTo(output);
      }
      Feed.Verify(seed,build);
      Directory.Move(seed,Version(build));
    }

    static void Recover() {
      if(!File.Exists(At("state"))) {
        InstallSeed();
        Save(Channel.Build,0,Channel.Build);
      }
      var state=File.ReadAllText(At("state")).Split(' ');
      if(state.Length!=3||!int.TryParse(state[0],out current)||!int.TryParse(state[1],out previous)
        ||!int.TryParse(state[2],out highest)||current<1||previous<0||previous>=current||highest<current)
        throw new InvalidDataException("Invalid local installation record.");
      if(!Valid(current)) {
        if(Valid(previous))Save(previous,0,highest);
        else {
          // Local corruption must not require a new download. Keep the high-water mark.
          InstallSeed();
          Save(Channel.Build,0,Math.Max(Channel.Build,highest));
        }
        Log("restored "+current);
      }
    }

    static bool retrying,restart;
    static int Candidate() {
      if(Channel.Build>highest) {
        // Also support upgrading manually with a newer, signed installer.
        InstallSeed();
        Save(current,previous,Channel.Build);
        return Channel.Build;
      }
      var pending=At("pending");
      if(!Directory.Exists(pending)){
        // A clean exit before the game loaded is different from a crash. Permit
        // one retry on the next user launch, never a relaunch on intentional close.
        if(!File.Exists(At("retry")))return 0;
        string retry=File.ReadAllText(At("retry"));
        File.Delete(At("retry"));
        retrying=true;
        return highest>current && highest.ToString()==retry && Valid(highest)?highest:0;
      }
      try {
        int build=Feed.VerifiedBuild(pending);
        if(build<=highest)throw new InvalidDataException();
        if(Directory.Exists(Version(build))) {
          // Interrupted between writing a version and recording its trial.
          if(!Valid(build))throw new InvalidDataException();
          Directory.Move(pending,At("duplicate-"+Guid.NewGuid().ToString("N")));
        } else Directory.Move(pending,Version(build));
        Save(current,previous,build);
        return build;
      } catch(Exception) {
        Log("rejected staged");
        if(Directory.Exists(pending))Directory.Move(pending,At("rejected-"+Guid.NewGuid().ToString("N")));
        return 0;
      }
    }

    static int Launch(int build,bool trial) {
      var id=Guid.NewGuid().ToString("N");
      using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Slimeville-"+id))
      using(var again=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Slimeville-"+id+"-restart")) {
        Process child;
        try {
          Feed.Verify(Version(build),build);
          var info=new ProcessStartInfo(Path.Combine(Version(build),"Slimeville.exe")) {
            WorkingDirectory=Version(build),UseShellExecute=false
#if EXERCISE
            ,WindowStyle=ProcessWindowStyle.Hidden
#endif
          };
          info.EnvironmentVariables["SLIMEVILLE_READY"]=id;
          info.EnvironmentVariables["SLIMEVILLE_SEEN"]=highest.ToString(CultureInfo.InvariantCulture);
          // Bind any later replacement to this exact file, even if the user
          // manually swaps launchers while the game is open.
          if(Portable)info.EnvironmentVariables["SLIMEVILLE_PORTABLE_HASH"]=Feed.PortableHash(Path.GetDirectoryName(Entry));
          Log("start "+build);
          child=Process.Start(info);
        } catch(Exception) {
          Log("start failure "+build);
          return 1;
        }
        using(child) {
          while(!ready.WaitOne(100)&&!child.HasExited) {}
          if(ready.WaitOne(0)) {
            Log("ready "+build);
            if(trial)Save(build,current,highest);
            child.WaitForExit();
            // Only the healthy client can ask for another launch. A normal
            // exit, crash or early close never implies consent to restart.
            restart=child.ExitCode==0 && again.WaitOne(0);
            if(restart)Log("restart "+build);
            return 0;
          }
          child.WaitForExit();
          if(trial && child.ExitCode==0 && !retrying)
            File.WriteAllText(At("retry"),build.ToString());
          return child.ExitCode;
        }
      }
    }

    // Only the lock owner can reach this after the native client has exited.
    static void TrimCache() {
      foreach(var path in Directory.GetDirectories(Root)) {
        try {
          string name=Path.GetFileName(path);
          if(name.StartsWith("staging-",StringComparison.Ordinal) && Guid.TryParseExact(name.Substring(8),"N",out _)
              && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0) {
            Directory.Delete(path,false); // empty aborted transfer only
          }
          if(name.Length<2 || name[0]!='v'||!int.TryParse(name.Substring(1),out int version)
            ||version<=0 ||version>=current ||version==previous ||path!=Version(version))continue;
          Feed.Retire(path,version);
        } catch(IOException){} catch(InvalidDataException){} catch(UnauthorizedAccessException){}
      }
    }
    static int Failure(string message) {
#if !EXERCISE
      MessageBox.Show(message,"Slimeville",MessageBoxButtons.OK,MessageBoxIcon.Information);
#endif
      return 12;
    }

    [STAThread]
    static int Main() {
      try {
        if(Portable && !String.Equals(Path.GetFileName(Entry),Channel.PortableFile,StringComparison.OrdinalIgnoreCase))
          return Failure("Keep the file name "+Channel.PortableFile+" so Slimeville can update it. Move it to a separate folder if another copy exists.");
        Directory.CreateDirectory(Root);
        if((File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        FileStream lease;
        try { lease=new FileStream(At("lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException) {return Failure("Slimeville is running or finishing an update. Try again in a moment.");}
        using(lease) {
          Recover();
          // Keep this same running launcher and its exclusive lease across
          // requested restarts. Candidate verifies staged files again.
          do {
            restart=retrying=false;
            int candidate=Candidate();
            if(candidate>0) {
              if(Launch(candidate,true)==0) { TrimCache();continue; }
              Log("rollback "+candidate+" to "+current);
            }
            if(Launch(current,false)!=0)return Failure("Slimeville could not start. Check that Microsoft Edge WebView2 is installed.");
          } while(restart);
          return 0;
        }
      } catch(Exception) {
        return Failure(Portable
          ? "Slimeville needs a writable folder. Move the EXE and its Slimeville Data folder together, then try again."
          : "Slimeville could not verify your installation. Please repair it using the official installer.");
      }
    }
  }
}
