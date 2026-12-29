// No WebMessages, host objects, page file handles or general downloads.
// A top-frame isolated world waits for trusted UI actions. Each native
// profile remembers its own opt-ins. The page never receives a folder path.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Json = System.Collections.Generic.Dictionary<string,object>;

namespace Slimeville {
  internal sealed class Photos {
    const int Limit=32*1024*1024;
    readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=Limit*4/3+4096, RecursionLimit=12 };
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly Queue<Tuple<long,int>> budget=new Queue<Tuple<long,int>>();
    readonly Control owner;
    readonly CoreWebView2 web;
    readonly string url,preferences;
    readonly Func<bool?,Task<bool>> altTabs;
    readonly Action restart;
    readonly Action<Bitmap> drawChrome;
    int world,version;
    bool stopped,death,collection,custom,unavailable;
    string folder;
    DateTime created;

    Photos(Control owner, CoreWebView2 web, string profile,Func<bool?,Task<bool>> altTabs,Action restart,Action<Bitmap> drawChrome) {
      this.altTabs=altTabs;
      this.restart=restart;
      this.drawChrome=drawChrome;
      this.owner=owner;
      this.web=web;
      url=web.Source;
      preferences=Path.Combine(profile,"screenshots.json");
      Restore();
    }

    internal static void Install(Control owner, CoreWebView2 web,string profile,Func<bool?,Task<bool>> altTabs=null,Action restart=null,Action<Bitmap> drawChrome=null) {
      // Only an exact hosted entry, checked again on each navigation.
      ulong navigation=0;
      Photos current=null;
      Action stop=()=>{ current?.Stop();current=null; };
      web.NavigationStarting+=(s,e)=>{ if(!e.Cancel){ navigation=e.NavigationId;stop(); } };
      web.SourceChanged+=(s,e)=>{ if(current!=null && web.Source!=current.url)stop(); };
      web.ProcessFailed+=(s,e)=>{ if(e.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessExited)stop(); };
      owner.Disposed+=(s,e)=>stop();
      web.NavigationCompleted+=async (s,e)=>{
        if(e.NavigationId!=navigation || !e.IsSuccess || e.HttpStatusCode!=200 || !HostedPolicy.IsGamePage(web.Source))return;
        stop();
        var document=current=new Photos(owner,web,profile,altTabs,restart,drawChrome);
        try { await document.Run(); }
        catch (Exception) { /* The isolated context disappears during reload or teardown. Never enable downloads. */ }
        finally { document.Stop(); }
      };
    }
    void Stop() {
      if(stopped)return;
      stopped=true;
#if NATIVE_UPDATES
      Update.NativeUpdate.AvailabilityChanged-=Announce;
#endif
    }
#if NATIVE_UPDATES
    async void Announce(int build) {
      try { await Eval("q529Folder.update("+build.ToString(System.Globalization.CultureInfo.InvariantCulture)+")"); }
      catch(Exception) { /* Only the live document receives a notification. */ }
    }
#endif
    bool Active { get { return !stopped && !owner.IsDisposed && web.Source==url; } }
    bool Visible { get { return Active && owner.Visible && owner.FindForm() is Form window && window.WindowState!=FormWindowState.Minimized; } }
    async Task<Json> Call(string method, object parameters) {
      if(!Active)throw new OperationCanceledException();
      string result=await web.CallDevToolsProtocolMethodAsync(method,json.Serialize(parameters));
      if(!Active)throw new OperationCanceledException();
      return json.Deserialize<Json>(result);
    }
    async Task<object> Eval(string expression) {
      var reply=await Call("Runtime.evaluate",new { expression,contextId=world,awaitPromise=true,returnByValue=true });
      if(reply.ContainsKey("exceptionDetails"))throw new InvalidOperationException();
      object value;
      return ((Json)reply["result"]).TryGetValue("value",out value)?value:null;
    }
    object State { get { return new { custom,unavailable,death,collection,version }; } }
    void Restore() {
      try {
        string saved=ProfileFile.Read(preferences,16384);
        if(saved==null)return;
        var values=json.Deserialize<Json>(saved);
        var path=(string)values["path"];
        var stamp=path==null?default(DateTime):new DateTime((long)values["created"],DateTimeKind.Utc);
        bool onDeath=(bool)values["death"], onCollection=(bool)values["collection"];
        if(path!=null && (path.Length==0 || stamp.Ticks==0))return;
        folder=path;
        custom=path!=null;
        created=stamp;
        death=onDeath;
        collection=onCollection;
      } catch(Exception) { return; } // Missing or malformed choices never enable capture.
      if(custom) {
        try { ApprovedFolder(); }
        catch(Exception) { unavailable=true; }
      }
    }
    string Remember(string message) {
      version++;
      try {
        ProfileFile.Write(preferences,json.Serialize(new {
          path=custom?folder:null,created=custom?created.Ticks:0L,death,collection
        }));
        return message;
      } catch(Exception) { return "Could not save screenshot settings. Changes last until reload."; }
    }
    void Configure(DirectoryInfo directory) {
      folder=directory?.FullName;
      custom=directory!=null;
      created=directory==null?default(DateTime):directory.CreationTimeUtc;
      unavailable=false;
    }
    async Task Run() {
      var tree=(Json)(await Call("Page.getFrameTree",new {}))["frameTree"];
      var frame=(Json)tree["frame"];
      if((string)frame["url"]!=url || frame.ContainsKey("parentId"))return;
      world=(int)(await Call("Page.createIsolatedWorld",new { frameId=frame["id"],worldName="SlimevillePhotos" }))["executionContextId"];
      string tabChoice=altTabs==null?"null":json.Serialize(await altTabs(null));
      if(!Object.Equals(true,await Eval("("+Bridge+")("+json.Serialize(url)+","+json.Serialize(State)+","+Limit+","+tabChoice+")")))return;
#if NATIVE_UPDATES
      if(restart!=null) {
        Update.NativeUpdate.AvailabilityChanged+=Announce;
        if(Update.NativeUpdate.Available>0)Announce(Update.NativeUpdate.Available);
      }
#endif
      while(Active) {
        var item=(Json)await Eval("q529Folder.next()");
        if(!Active)return;
        string action=(string)item["action"];
        if(action=="restart"){
          await Task.Yield(); // Show the dialog outside the WebView2 callback.
          if(Visible)restart?.Invoke();
          continue;
        }
        string message="";
        // The optional preference has one possible input, a trusted checkbox
        // boolean in Main. Its receipt is separate from all photo settings.
        if(action=="alt-tabs" && altTabs!=null && item["checked"] is bool){
          bool requested=(bool)item["checked"];
          bool accepted=await altTabs(requested);
          if(!Active)return;
          await Eval("q529Folder.tabReceipt("+json.Serialize(accepted)+","+json.Serialize(requested)+")");
          continue;
        }
        int before=version;
        bool wasUnavailable=unavailable;
        try {
          if(action=="manual" || action=="auto" || action=="open") {
            if((int)item["version"]!=version || !Visible)continue;
          }
          if(action=="choose") {
            await Task.Yield(); // Native dialogs run outside WebView2 callbacks.
            if(!Visible)continue;
            string path=ChooseFolder();
            if(!Visible)continue;
            if(!String.IsNullOrEmpty(path)){
              Configure(CheckLocal(path));
              message=Remember("Screenshot folder saved.");
            }
          } else if(action=="open") {
            // Never accept a shell target, path or arguments from the page.
            await Task.Yield();
            if(!Visible)continue;
            Process.Start(new ProcessStartInfo {
              FileName=ApprovedFolder().FullName,UseShellExecute=true,Verb="open"
            })?.Dispose();
          } else if(action=="forget") {
            Configure(null);
            message=Remember("Using Pictures / Slimeville.");
          } else if(action=="toggle") {
            string kind=(string)item["kind"];
            bool enabled=(bool)item["checked"];
            if(enabled)ApprovedFolder();
            if(kind=="death")death=enabled;
            else if(kind=="collection")collection=enabled;
            message=Remember("");
          } else if(action=="manual" || action=="auto") {
            string kind=action=="manual"?"manual":(string)item["kind"];
            if(action=="auto" && !(kind=="death"?death:kind=="collection" && collection))continue;
            message=await SaveWindow(kind);
          } else if(action=="preview" && (int)item["version"]==version) {
            string png=(string)item["png"];
            if(png.Length>(Limit+2)/3*4)continue;
            byte[] bytes=Convert.FromBase64String(png);
            if(Valid(bytes))message=await Write("preview",bytes);
          }
        } catch(Exception) {
          if(action!="choose"){unavailable=true;version++;}
          message=action=="choose"?"Choose a local folder without links.":
            action=="open" || action=="toggle"?"Screenshot folder unavailable. Please choose it again.":
            "Could not save screenshot. Please choose a writable local folder.";
        }
        if(!Active)return;
        if(version!=before || wasUnavailable!=unavailable)await Eval("q529Folder.sync("+json.Serialize(State)+","+json.Serialize(message)+")");
        else if(message.Length>0)await Eval("q529Folder.status("+json.Serialize(message)+")");
      }
    }

    string ChooseFolder() {
      using(var picker=new FolderBrowserDialog {
        Description="Choose a local folder for Slimeville screenshots. This profile will remember it."
      })return picker.ShowDialog(owner.FindForm())==DialogResult.OK?picker.SelectedPath:null;
    }
    string ChooseFile() {
      using(var picker=new SaveFileDialog {
        Title="Save Slimeville screenshot as a new PNG", FileName="Slimeville.png",
        Filter="PNG image (*.png)|*.png", DefaultExt="png",RestoreDirectory=true,
        CheckPathExists=true,AddExtension=true,OverwritePrompt=false
      })return picker.ShowDialog(owner.FindForm())==DialogResult.OK?picker.FileName:null;
    }
    static DirectoryInfo CheckLocal(string path) {
      if(!Regex.IsMatch(path,@"^[A-Za-z]:\\[^:\x00]*\z"))throw new IOException();
      var dir=new DirectoryInfo(path);
      var type=new DriveInfo(dir.Root.FullName).DriveType;
      if(type!=DriveType.Fixed && type!=DriveType.Removable && type!=DriveType.Ram)throw new IOException();
      for(var p=dir;p!=null;p=p.Parent)
        if(!p.Exists || (p.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException();
      return dir;
    }
    DirectoryInfo ApprovedFolder() {
      // Resolve the default on first use. Check the parent before creating
      // the fixed child. Never redirect a missing custom folder to Pictures.
      if(folder==null){
        var pictures=CheckLocal(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,
          Environment.SpecialFolderOption.DoNotVerify));
        string path=Path.Combine(pictures.FullName,"Slimeville");
        Directory.CreateDirectory(path);
        var target=CheckLocal(path);
        folder=target.FullName;
        created=target.CreationTimeUtc;
        unavailable=false;
        return target;
      }
      var dir=CheckLocal(folder);
      if(created!=dir.CreationTimeUtc)throw new IOException();
      unavailable=false;
      return dir;
    }
    // Manual and automatic shots capture only this session's game surface. The
    // WinForms title and caption cover parts of the WebView's first row.
    // Never sample the desktop, the parent window or another browser.
    async Task<byte[]> CaptureWindow() {
      try {
        var size=owner.ClientSize;
        bool Current()=>Visible && owner.ClientSize==size;
        if(!ValidSize(size.Width,size.Height) || !Object.Equals(true,await Eval("q529Folder.canCapture()")) || !Current())return null;
        using(var png=new MemoryStream()){
          await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
          if(!Current() || png.Length>Limit || !Object.Equals(true,await Eval("q529Folder.canCapture()")) || !Current())return null;
          if(drawChrome==null)return png.ToArray();
          // Keep the PNG codecs off the UI thread. Use opaque pixels because
          // GDI paints the caption controls without preserving alpha.
          using(var bitmap=await Task.Run(()=>{
            png.Position=0;
            using(var game=new Bitmap(png)){
              // At fractional DPI WebView2 rounds up to whole CSS pixels.
              // Clip the extra edge without resampling chat or pixel art.
              if(Math.Abs(game.Width-size.Width)>4 || Math.Abs(game.Height-size.Height)>4)return null;
              var bounds=Rectangle.Intersect(new Rectangle(Point.Empty,game.Size),new Rectangle(Point.Empty,size));
              return game.Clone(bounds,PixelFormat.Format24bppRgb);
            }
          })){
            if(bitmap==null || !Current())return null;
            drawChrome(bitmap);
            var bytes=await Task.Run(()=>{
              png.SetLength(0);
              bitmap.Save(png,ImageFormat.Png);
              return png.Length<=Limit?png.ToArray():null;
            });
            return Current()?bytes:null;
          }
        }
      } catch(Exception) { return null; } // A failed preview does not revoke folder consent.
    }
    async Task<string> SaveWindow(string kind) {
      bool auto=kind!="manual";
      const string paused="Automatic screenshots paused for a minute.";
      if(auto) {
        long now=clock.ElapsedMilliseconds;
        while(budget.Count>0 && now-budget.Peek().Item1>=60000)budget.Dequeue();
        if(budget.Count>=12)return paused;
      }
      byte[] bytes=await CaptureWindow();
      if(bytes==null)return "Screenshot unavailable.";
      if(auto) {
        if(budget.Sum(p=>p.Item2)+bytes.Length>96*1024*1024)return paused;
        budget.Enqueue(Tuple.Create(clock.ElapsedMilliseconds,bytes.Length));
      }
      return await Write(kind,bytes);
    }
    async Task<string> Write(string kind,byte[] bytes) {
      string file;
      try {
        var dir=ApprovedFolder();
        string label=kind=="preview"?"manual":kind;
        file=Path.Combine(dir.FullName,"Slimeville-"+label+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".png");
      } catch(Exception) when(folder==null && (kind=="manual" || kind=="preview")) {
        // Pictures may be unavailable or redirected. Keep Save As usable.
        await Task.Yield();
        if(!Visible)return "";
        file=ChooseFile();
        if(!Visible || String.IsNullOrEmpty(file))return "";
        if(!Regex.IsMatch(file,@"^[A-Za-z]:\\[^:\x00]+\.png\z",RegexOptions.IgnoreCase))return "Choose a new PNG filename.";
        CheckLocal(Path.GetDirectoryName(file));
        if(File.Exists(file))return "File already exists. Choose a new filename.";
      }
      if(!Active)return "";
      using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
        await stream.WriteAsync(bytes,0,bytes.Length);
      return kind=="death"?"Death screenshot saved.":kind=="collection"?"Collection screenshot saved.":"Screenshot saved.";
    }
    static uint Big(byte[] b,int i) {
      return ((uint)b[i]<<24)|((uint)b[i+1]<<16)|((uint)b[i+2]<<8)|b[i+3];
    }
    static bool Valid(byte[] b) {
      int n=b.Length;
      if(n<57 || n>Limit || Big(b,0)!=0x89504e47 || Big(b,4)!=0x0d0a1a0a ||
         Big(b,8)!=13 || Big(b,12)!=0x49484452 || Big(b,n-12)!=0 ||
         Big(b,n-8)!=0x49454e44 || Big(b,n-4)!=0xae426082)return false;
      return ValidSize(Big(b,16),Big(b,20));
    }
    static bool ValidSize(long width,long height) {
      return width>0 && height>0 && width<=8192 && height<=8192 && width*height<=24000000;
    }

    const string Bridge=@"function bindControls(entry,settings,limit,tabs){
  if(location.href!==entry||window!==top)return false;
  const $=id=>document.getElementById('q529-'+id);
  const data=document.documentElement.dataset;
  let clearStatus,consumer,ready=false;
  let encoding=Promise.resolve(),queued=0;
  const inbox=[];
  function status(message){
    const el=$('shot-status');
    if(!el||!message)return;
    clearTimeout(clearStatus);
    el.textContent=message;
    clearStatus=setTimeout(()=>{if(el.textContent===message)el.textContent=''},3500);
  }
  function sync(next,message){
    settings=next;
    data.q529OpenFolder='true';
    data.q529Captures='ready';
    data.q529Death=settings.death?'on':'off';
    data.q529Collection=settings.collection?'on':'off';
    const label=$('folder-label');
    if(label)label.textContent=settings.unavailable?'Folder unavailable':settings.custom?'Custom folder':'Pictures / Slimeville';
    const clear=$('clear-folder');
    if(clear){clear.disabled=!settings.custom;clear.hidden=!settings.custom}
    for(const k of ['death','collection']){
      const field=$('auto-'+k);
      if(field){field.disabled=false;field.checked=settings[k]}
    }
    status(message);
    ready=!!(label&&clear&&$('folder')&&$('auto-death')&&$('auto-collection'));
  }
  function push(item){
    if(consumer){const send=consumer;consumer=null;send(item)}
    else if(inbox.length<4)inbox.push(item);
    else status('Screenshots busy. Try again.');
  }
  const actions=new Map([
    ['q529-folder','choose'],['q529-clear-folder','forget'],['q529-shot-now','manual'],
    ['q529-open-folder','open'],
    ['q529-auto-death','death'],['q529-auto-collection','collection']
  ]);
  function canCapture(){
    const visible=el=>el?.checkVisibility({opacityProperty:true,visibilityProperty:true});
    const camera=$('shot-now');
    return location.href===entry && !document.hidden && document.body?.classList.contains('game-started') &&
      camera instanceof HTMLButtonElement && !camera.disabled && visible(camera) &&
      visible(document.getElementById('game-canvas')) && !visible(document.getElementById('start-menu')) &&
      !Array.from(document.querySelectorAll('input[type=password]')).some(visible);
  }
  function tabReceipt(enabled,requested){
    if(typeof tabs!=='boolean')return;
    tabs=enabled;
    data.q529AltTabs=enabled?'on':'off';
    const control=$('alt-tabs');
    if(control instanceof HTMLInputElement&&control.type==='checkbox')control.checked=enabled;
    if(requested!==enabled)status('Could not save your Alt tab setting.');
  }
  if(typeof tabs==='boolean'){
    actions.set('q529-alt-tabs','alt-tabs');
    tabReceipt(tabs,tabs);
  }
  window.addEventListener('click',event=>{
    const control=event.target?.closest?.('button,input');
    const key=actions.get(control?.id);
    if(key==='death'||key==='collection'||key==='alt-tabs')event.preventDefault();
    if(!key||control.disabled||!event.isTrusted||event.button!==0||event.shiftKey||event.ctrlKey||
      event.altKey||event.metaKey||!navigator.userActivation.isActive||location.href!==entry||
      control!==document.getElementById(control.id)||!control.checkVisibility({opacityProperty:true,visibilityProperty:true}))return;
    if(key==='restart'&&!(control instanceof HTMLButtonElement))return;
    event.preventDefault();
    if(key==='manual'||key==='open'){
      if(control instanceof HTMLButtonElement && canCapture())push({action:key,version:settings.version});
      return;
    }
    if(key==='alt-tabs'){
      if(control instanceof HTMLInputElement&&control.type==='checkbox')push({action:key,checked:!tabs});
      return;
    }
    if(key==='forget')inbox.length=0;
    if(key==='death'||key==='collection'){
      if(control.type!=='checkbox')return;
      push({action:'toggle',kind:key,checked:!settings[key]});
    }else push({action:key});
  },true);
  // The existing photo preview stays available without a chosen folder.
  window.addEventListener('click',async event=>{
    if(!event.target?.closest?.('a#photo-save'))return;
    const link=document.querySelector('#photo-result:not([hidden]) > a#photo-save');
    if(!link||!event.composedPath().includes(link))return;
    event.preventDefault();
    if(!event.isTrusted||event.button!==0||event.metaKey||event.ctrlKey||
      event.shiftKey||event.altKey||!navigator.userActivation.isActive)return;
    const image=link.firstElementChild,url=link.href,granted=settings;
    const valid=()=>location.href===entry&&link.isConnected&&link.download==='Slimeville.png'&&
      !link.target&&link.href===url&&url.startsWith('blob:'+location.origin+'/')&&
      image instanceof HTMLImageElement&&image===link.firstElementChild&&
      image.currentSrc===url&&image.src===url&&image.complete&&image.naturalWidth&&
      image.naturalHeight&&image.checkVisibility({opacityProperty:true,visibilityProperty:true});
    if(!valid())return;
    try{
      const blob=await (await fetch(url)).blob();
      if(valid()&&settings===granted)encode('preview',blob);
    }catch{status('Screenshot unavailable.')}
  },true);
  window.addEventListener('q529-capture',event=>{
    if(location.href!==entry)return;
    try{
      const {kind,blob}=event.detail||{};
      if(!['death','collection'].includes(kind)||!settings[kind]||!canCapture())return;
      encode(kind,blob);
    }catch{/* Ignore malformed events. */}
  });
  function encode(kind,blob){
    try{
      // Use browser Blob getters/methods in the isolated world, not methods
      // supplied by the sender. No URL fetch, desktop capture or file input.
      if(Reflect.get(Blob.prototype,'type',blob)!=='image/png'||Reflect.get(Blob.prototype,'size',blob)>limit)return;
      if(queued>=4){status('Screenshots busy. Try again.');return}
      // Several new items can be discovered together. Encode one at a time
      // and discard outstanding events if the destination or opt-ins change.
      const granted=settings;
      queued++;
      encoding=encoding.then(async()=>{
        if(granted!==settings||location.href!==entry)return;
        const raw=new Uint8Array(await Blob.prototype.arrayBuffer.call(blob));
        if(raw.length<57||raw.length>limit)return;
        const view=new DataView(raw.buffer);
        const width=view.getUint32(16),height=view.getUint32(20);
        if(view.getUint32(0)!==0x89504e47||view.getUint32(4)!==0x0d0a1a0a||
           view.getUint32(8)!==13||view.getUint32(12)!==0x49484452||!width||!height||
           width>8192||height>8192||width*height>24000000)return;
        // Hosted clients send a scene PNG for automatic events. Validate it in
        // Chromium, then ask the host for its own active game window. Only an
        // intentional Photo Mode preview sends re-encoded pixels to the host.
        const bitmap=await createImageBitmap(blob);
        let clean;
        try{
          if(bitmap.width!==width||bitmap.height!==height)return;
          if(kind!=='preview'){
            if(settings===granted&&canCapture())push({action:'auto',kind,version:granted.version});
            return;
          }
          const surface=new OffscreenCanvas(width,height);
          surface.getContext('2d').drawImage(bitmap,0,0);
          clean=await surface.convertToBlob({type:'image/png'});
        }finally{bitmap.close()}
        if(clean.size>limit)return;
        const png=new Uint8Array(await clean.arrayBuffer()).toBase64();
        if(settings===granted&&location.href===entry)push({action:'preview',png,version:granted.version});
      }).catch(()=>{}).finally(()=>{queued--});
    }catch{/* Ignore malformed events. */}
  }
  globalThis.q529Folder={
    sync,status,tabReceipt,
    update(build){
      if(build>0){
        actions.set('slimeville-update-restart','restart');
        data.slimevilleUpdateReady=String(build);
      }else{
        actions.delete('slimeville-update-restart');
        delete data.slimevilleUpdateReady;
      }
      window.dispatchEvent(new Event('slimeville-update-ready'));
    },
    canCapture,
    next(){return inbox.length?inbox.shift():new Promise(resolve=>{consumer=resolve})}
  };
  sync(settings);
  if(!ready){
    const observer=new MutationObserver(()=>{
      if(!$('folder-label'))return;
      sync(settings);
      if(ready)observer.disconnect();
    });
    observer.observe(document.documentElement,{childList:true,subtree:true});
  }
  return true;
}";
  }
}
