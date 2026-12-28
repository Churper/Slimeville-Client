using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Slimeville.Update {
  // Compiled into each updatable native client. No renderer-provided build,
  // executable, arguments or path are accepted.
  internal static class NativeUpdate {
    internal static readonly string Root=Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')).FullName;
    internal static bool Portable => Path.GetFileName(Root)==Channel.PortableData;
    static string ready;
    static bool healthy;
    static EventWaitHandle again;
    static bool restart;
    static readonly TaskCompletionSource<int> staged=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static int Available {get;private set;}
    internal static event Action<int> AvailabilityChanged;
    static Timer timer;
    static int seen,checking;
    internal static Task<string> FirstCheck {get;private set;}
    internal static bool Begin() {
      if(Maintenance.RunIfRequested())return false;
      Guid id;
      if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("SLIMEVILLE_READY"),"N",out id)||
         !int.TryParse(Environment.GetEnvironmentVariable("SLIMEVILLE_SEEN"),out seen)||seen<1)
        return false;
      // Keep the per-launch handshake out of WebView child environments.
      Environment.SetEnvironmentVariable("SLIMEVILLE_READY",null);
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
      // Older launchers still install on the next normal start. Only offer
      // an in-session restart if this launcher can receive that request.
      if(EventWaitHandle.TryOpenExisting(name+"-restart",out again))OfferUpdate();
    }
    static async void OfferUpdate() {
      Available=await staged.Task;
      AvailabilityChanged?.Invoke(Available);
    }

    internal static bool ConfirmRestart() {
      if(!healthy || again==null || Available<=seen)return false;
      try {
        Feed.Verify(Path.Combine(Root,"pending"),Available);
        restart=true;
        return true;
      } catch(Exception) {
        Available=0;
        AvailabilityChanged?.Invoke(0);
        return false;
      }
    }

    internal static void AfterClose() {
      timer.Dispose();
      // The launcher still owns the lock. Defer replacement of that launcher
      // until the final close, when the new healthy client can maintain it.
      if(restart)again.Set();
      else if(healthy)Maintenance.AfterClose();
      again?.Dispose();
    }

    static string Check() {
      if(Interlocked.Exchange(ref checking,1)!=0)return "busy";
      string tmp=Path.Combine(Root,"staging-"+Guid.NewGuid().ToString("N"));
      try {
        string pending=Path.Combine(Root,"pending");
        if(Directory.Exists(pending)){
          if(!staged.Task.IsCompleted){
            int existing=Feed.VerifiedBuild(pending);
            if(existing>seen)staged.TrySetResult(existing);
          }
          return "pending";
        }
        Directory.CreateDirectory(tmp);
        int offered=Feed.Fetch(seen,tmp);
        if(offered<=seen)return "unchanged";
        Directory.Move(tmp,pending);
        staged.TrySetResult(offered);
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
