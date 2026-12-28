using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Slimeville.Update {
  // Compiled into each updatable native client. No renderer interface or elevated service.
  internal static class NativeUpdate {
    internal static readonly string Root=Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')).FullName;
    internal static bool Portable => Path.GetFileName(Root)==Channel.PortableData;
    static string ready;
    static bool healthy;
    static Timer timer;
    static int seen,checking;
    internal static Task<string> FirstCheck {get;private set;}
    internal static bool Begin() {
      if(Maintenance.RunIfRequested())return false;
      Guid id;
      if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("SLIMEVILLE_READY"),"N",out id)||
         !int.TryParse(Environment.GetEnvironmentVariable("SLIMEVILLE_SEEN"),out seen)||seen<1)
        return false;
      ready=@"Local\Slimeville-"+id.ToString("N");
      FirstCheck=Task.Run(()=>Check());
      timer=new Timer(_=>Check(),null,TimeSpan.FromHours(2),TimeSpan.FromHours(2));
      return true;
    }
    internal static void Ready() {
      var name=Interlocked.Exchange(ref ready,null);
      if(name==null)return;
      using(var signal=EventWaitHandle.OpenExisting(name))signal.Set();
      healthy=true;
    }

    internal static void AfterClose() {
      timer.Dispose();
      if(healthy)Maintenance.AfterClose();
    }

    static string Check() {
      if(Interlocked.Exchange(ref checking,1)!=0)return "busy";
      string tmp=Path.Combine(Root,"staging-"+Guid.NewGuid().ToString("N"));
      try {
        string pending=Path.Combine(Root,"pending");
        if(Directory.Exists(pending))return "pending";
        Directory.CreateDirectory(tmp);
        int offered=Feed.Fetch(seen,tmp);
        if(offered<=seen)return "unchanged";
        Directory.Move(tmp,pending);
        return "staged "+offered;
      } catch(Exception e) { return "skipped "+e.GetType().Name; }
      finally {
        try { if(Directory.Exists(tmp))Directory.Delete(tmp,false); }
        catch(IOException){} catch(UnauthorizedAccessException){}
        Interlocked.Exchange(ref checking,0);
      }
    }
  }
}
