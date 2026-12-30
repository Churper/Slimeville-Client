// The hosted game owns sign-in and account data. Native code manages the window
// and separate WebView2 profiles, with no access to game credentials.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("Slimeville")]
[assembly: AssemblyProduct("Slimeville")]
#if !EXERCISE
[assembly: AssemblyVersion("1.0.0.0")]
#endif

namespace Slimeville {
  // Paths come only from the native profile. Never follow links or expose a
  // partially written preference file to the next page or client launch.
  internal static class ProfileFile {
    static FileInfo Inspect(string path) {
      var file=new FileInfo(path);
      if((file.Directory.Attributes&FileAttributes.ReparsePoint)!=0 ||
         (file.Exists && (file.Attributes&FileAttributes.ReparsePoint)!=0))throw new IOException();
      return file;
    }
    internal static string Read(string path,int limit) {
      var file=Inspect(path);
      return file.Exists && file.Length<=limit ? File.ReadAllText(path) : null;
    }
    internal static void Write(string path,string value) {
      var file=Inspect(path);
      string temp=path+"."+Guid.NewGuid().ToString("N");
      try{
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
          byte[] bytes=System.Text.Encoding.UTF8.GetBytes(value);
          stream.Write(bytes,0,bytes.Length);
          stream.Flush(true);
        }
        if(file.Exists)File.Replace(temp,path,null);
        else File.Move(temp,path);
      }finally{if(File.Exists(temp))File.Delete(temp);}
    }
  }

  public sealed class Client : Form {
    const string Entry = HostedPolicy.Entry;
    const int BarHeight = 32;
    const int ButtonWidth = 46;
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr handle);
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr handle,int index);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr handle,int index,int value);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    double scale = 1;
    readonly Session main;
    Session alt, active;
    readonly Button openAlt,mainTab,altTab,closeAlt;
    readonly Panel caption = new Panel();
    readonly Control title = new Control();
    readonly Button maximise;
    Rectangle previousBounds;
    FormWindowState previousState;
    bool fullscreen, closingAll, allowClose, altEnabled;
    static readonly Color Slate = Color.FromArgb(30,30,30);

    // Keep the user's sign-in and preferences across native payload versions.
    static readonly string ProfileRoot = GetProfileRoot();
    static string GetProfileRoot() {
#if NATIVE_UPDATES
      if(global::Slimeville.Update.NativeUpdate.Portable)return Path.Combine(global::Slimeville.Update.NativeUpdate.Root,"Profiles");
#endif
#if EXERCISE
      return TestProfiles();
#else
      return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Slimeville","Profiles");
#endif
    }
#if EXERCISE
    static string TestProfiles() {
      string root=Environment.GetEnvironmentVariable("SLIMEVILLE_TEST_PROFILES");
      if(String.IsNullOrEmpty(root))
        return Path.Combine(Path.GetTempPath(),"Slimeville-"+Guid.NewGuid().ToString("N"));
      if(!Path.IsPathRooted(root) || root.StartsWith(@"\\",StringComparison.Ordinal) ||
         Path.GetFullPath(root)!=root)throw new ArgumentException("Expected an absolute test profile directory.");
      return root;
    }
#endif

    [STAThread]
    static void Main() {
#if NATIVE_UPDATES
      if(!global::Slimeville.Update.NativeUpdate.Begin())return;
#endif
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
#if EXERCISE
      global::Slimeville.Update.Exercise.Run();
#else
      Application.Run(new Client());
#endif
#if NATIVE_UPDATES
      global::Slimeville.Update.NativeUpdate.AfterClose();
#endif
    }

    public Client() {
      Text = "Slimeville";
      Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
      StartPosition = FormStartPosition.CenterScreen;
      FormBorderStyle = FormBorderStyle.None;
      BackColor = Slate;
      AutoScaleMode = AutoScaleMode.None;
      scale = GetDpiForWindow(Handle) / 96.0;
      MinimumSize = new Size(Px(800),Px(540));
      var work = Screen.FromPoint(Cursor.Position).WorkingArea;
      ClientSize = new Size(Math.Min(work.Width, Px(1288)), Math.Min(work.Height, Px(840)));
      // The DPI lookup already created and centered the default-sized form.
      // Center its final size so a restore brings the whole window back.
      CenterToScreen();
      caption.BackColor = Slate;
      CaptionButton(0,"\uE921","Minimize",()=>WindowState = FormWindowState.Minimized);
      maximise = CaptionButton(1,"\uE922","Maximize",()=>{
        if (fullscreen) ToggleFullscreen();
        else WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
      });
      CaptionButton(2,"\uE8BB","Close",Close);
      // Leave room beside the native caption for the game's three actions.
      title.AccessibleName = Text;
      title.BackColor = Slate;
      title.Font = new Font("Segoe UI",9.75f);
      title.TabStop = false;
      title.Paint += (s,e)=>{
        int size=Px(18);
        if(Icon!=null)e.Graphics.DrawIcon(Icon,new Rectangle(Px(10),(title.Height-size)/2,size,size));
        TextRenderer.DrawText(e.Graphics,"Slimeville",title.Font,
          new Rectangle(Px(36),0,title.Width-Px(36),title.Height),Color.Gainsboro,
          TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
      };
      title.MouseDown += (s,e)=>{
        if(e.Button!=MouseButtons.Left)return;
        if(e.Clicks>1){maximise.PerformClick();return;}
        if(fullscreen)return;
        title.Capture=false;
        var p=title.PointToScreen(e.Location);
        SendMessage(Handle,0xA1,new IntPtr(2),new IntPtr((p.X&65535)|(p.Y<<16)));
      };
      openAlt=TabButton("OpenAlt","+","Open Alt",()=>SelectTab(true));
      mainTab=TabButton("MainTab","Main","Main",()=>SelectTab(false));
      altTab=TabButton("AltTab","Alt","Alt",()=>SelectTab(true));
      closeAlt=TabButton("CloseAlt","\u00d7","Close Alt",CloseAlt);
      Controls.AddRange(new Control[]{caption,title});
      main=active=new Session(this,false);
      main.Present();
      StyleTabs();
      Resize += (s,e) => Place();
      DpiChanged += (s,e) => BeginInvoke(new Action(()=>{
        scale = GetDpiForWindow(Handle) / 96.0;
        MinimumSize = new Size(Px(800),Px(540));
        Place();
      }));
      Place();
      Shown += (s,e)=>{ SetResizable(true); main.Start(); };
      FormClosing += FinishGame;
    }

    int Px(int n) { return (int)Math.Round(n * scale); }
    Button CaptionButton(int i,string glyph,string label,Action handler) {
      var b = new Button {
        Text = glyph, AccessibleName = label, ForeColor = Color.Gainsboro, BackColor = Slate,
        Font = new Font("Segoe MDL2 Assets",10,GraphicsUnit.Point), FlatStyle = FlatStyle.Flat, TabStop = false
      };
      b.FlatAppearance.BorderSize = 0;
      b.FlatAppearance.MouseOverBackColor = i==2 ? Color.FromArgb(196,43,28) : Color.FromArgb(56,56,56);
      b.Click += (s,e) => handler();
      caption.Controls.Add(b);
      return b;
    }

    void Place() {
      if (WindowState==FormWindowState.Minimized) return;
      int edge = fullscreen || WindowState==FormWindowState.Maximized ? 0 : Px(4);
      var w=ClientSize.Width;
      var h=ClientSize.Height;
      main.Place(edge,w,h);
      alt?.Place(edge,w,h);
      caption.SetBounds(w-edge-Px(ButtonWidth*3),edge,Px(ButtonWidth*3),Px(BarHeight));
      title.SetBounds(edge,edge,Math.Max(0,caption.Left-edge-Px(104)),caption.Height);
      for(int i=0;i<3;i++)
        caption.Controls[i].SetBounds(Px(i*ButtonWidth),0,Px((i+1)*ButtonWidth)-Px(i*ButtonWidth),caption.Height);
      bool restore = fullscreen || WindowState==FormWindowState.Maximized;
      maximise.Text = restore ? "\uE923" : "\uE922";
      maximise.AccessibleName = restore ? "Restore" : "Maximize";
      int x=Px(38)+TextRenderer.MeasureText("Slimeville",title.Font,Size.Empty,TextFormatFlags.NoPadding).Width+Px(10);
      int bar=title.Height;
      openAlt.SetBounds(x,0,Px(30),bar);
      mainTab.SetBounds(x,0,Px(66),bar);
      altTab.SetBounds(mainTab.Right+Px(2),0,Px(44),bar);
      closeAlt.SetBounds(altTab.Right,0,Px(27),bar);
    }

    // Compose only this window's own controls above the active WebView image.
    void DrawChrome(Bitmap frame) {
      foreach(Control part in new Control[]{title,caption})
        if(part.Visible && part.Width>0 && part.Height>0)
          part.DrawToBitmap(frame,new Rectangle(part.Left-title.Left,part.Top-title.Top,part.Width,part.Height));
    }

    // Keep taskbar minimize and restore on the borderless form.
    protected override CreateParams CreateParams {
      get {
        const int WS_SYSMENU=0x00080000, WS_MINIMIZEBOX=0x00020000;
        var cp=base.CreateParams;
        cp.Style |= WS_SYSMENU | WS_MINIMIZEBOX;
        return cp;
      }
    }

    // Windows requires a sizing frame when the system menu is present.
    // Apply it to the visible HWND only. Putting it in CreateParams makes
    // WinForms add the invisible border to the size on every restore.
    void SetResizable(bool enabled) {
      const int Style=-16, ThickFrame=0x00040000;
      int current=GetWindowLong(Handle,Style);
      SetWindowLong(Handle,Style,enabled ? current | ThickFrame : current & ~ThickFrame);
    }

    protected override void WndProc(ref Message m) {
      const int GetMinMaxInfo=0x24, NcCalcSize=0x83, HitTest=0x84, NcPaint=0x85, NcActivate=0x86;
      // Keep the whole window available for our own caption and resize grips.
      // The sizing frame has no space of its own, so Windows would paint its
      // light border over the game whenever focus changes. -1 skips that paint.
      if(m.Msg==NcCalcSize || m.Msg==NcPaint) {
        m.Result=IntPtr.Zero;
        return;
      }
      if(m.Msg==NcActivate) m.LParam=new IntPtr(-1);
      if(m.Msg==GetMinMaxInfo) {
        // Borderless maximize defaults to the entire display. Windows expects
        // the usable rectangle relative to the window's current monitor.
        var screen=Screen.FromHandle(m.HWnd);
        var work=screen.WorkingArea;
        work.Offset(-screen.Bounds.X,-screen.Bounds.Y);
        MaximizedBounds=work;
      }
      base.WndProc(ref m);
      if(m.Msg!=HitTest || fullscreen || WindowState!=FormWindowState.Normal) return;
      var pos = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
      int edge=Px(4);
      bool l=pos.X<edge, r=pos.X>=ClientSize.Width-edge;
      bool t=pos.Y<edge, b=pos.Y>=ClientSize.Height-edge;
      int hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:0;
      if (hit!=0) m.Result=new IntPtr(hit);
    }

    void ToggleFullscreen() {
      if (!fullscreen) {
        previousState = WindowState;
        previousBounds = WindowState==FormWindowState.Normal ? Bounds : RestoreBounds;
        var display = Screen.FromControl(this).Bounds;
        fullscreen=true;
        SetResizable(false);
        WindowState=FormWindowState.Normal;
        Bounds=display;
      } else {
        fullscreen=false;
        SetResizable(true);
        Bounds=previousBounds;
        WindowState=previousState;
      }
      Place();
      active.Focus();
    }

    Button TabButton(string name,string text,string label,Action click) {
      var b=new Button { Name=name,Text=text,AccessibleName=label,BackColor=Slate,
        ForeColor=Color.Gainsboro,Font=new Font("Segoe UI",text.Length==1?13f:9.75f),
        TabStop=false,FlatStyle=FlatStyle.Flat };
      b.FlatAppearance.BorderSize=0;
      b.FlatAppearance.MouseOverBackColor=Color.FromArgb(60,60,60);
      b.Click+=(s,e)=>click();
      b.Paint+=(s,e)=>{
        if(alt==null || (active==main ? b!=mainTab : b!=altTab && b!=closeAlt))return;
        int h=Px(2);
        using(var brush=new SolidBrush(Color.FromArgb(134,209,158)))
          e.Graphics.FillRectangle(brush,0,b.Height-h,b.Width,h);
      };
      title.Controls.Add(b);
      return b;
    }

    void StyleTabs() {
      openAlt.Visible=alt==null && altEnabled;
      mainTab.Visible=altTab.Visible=closeAlt.Visible=alt!=null;
      var selected=Color.FromArgb(47,50,49);
      mainTab.BackColor=active==main?selected:Slate;
      altTab.BackColor=closeAlt.BackColor=active==main?Slate:selected;
      Text=active==main?"Slimeville":"Slimeville \u00b7 Alt";
    }

    void SelectTab(bool other) {
      if(closingAll || (other && alt!=null && alt.Closing))return;
      bool create=other && alt==null;
      if(create && !altEnabled)return;
      if(create) {
        alt=new Session(this,true);
        Place();
      }
      var previous=active;
      active=other?alt:main;
      if(previous!=active)previous.Present();
      active.Present();
      StyleTabs();
      if(create)active.Start();
      active.Focus();
    }

    async void CloseAlt() {
      if(closingAll || alt==null || alt.Closing)return;
      SelectTab(false);
      altTab.Enabled=closeAlt.Enabled=false;
      await alt.Finish();
      if(IsDisposed || closingAll)return;
      alt.Dispose();
      alt=null;
      altTab.Enabled=closeAlt.Enabled=true;
      StyleTabs();
      main.Focus();
    }

#if NATIVE_UPDATES
    bool prompting;
    void RequestRestart(Session source) {
      if(prompting || closingAll || IsDisposed || active!=source || source.Closing ||
        global::Slimeville.Update.NativeUpdate.Available<=0)return;
      prompting=true;
      try {
        using(var dialog=new Form {
          Text="Restart to update?",Icon=Icon,StartPosition=FormStartPosition.CenterParent,
          FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,
          ShowInTaskbar=false,BackColor=Slate,ForeColor=Color.White,Font=title.Font,
          AutoScaleMode=AutoScaleMode.None,ClientSize=new Size(Px(390),Px(140))
        }) {
          var explanation=new Label {
            Text=alt==null?"Slimeville will close and reopen with the new update.":
              "Both Main and Alt will close for the update. Only Main will reopen automatically.",
            Bounds=new Rectangle(Px(20),Px(17),Px(350),Px(62))
          };
          var later=new Button { Text="Later",DialogResult=DialogResult.Cancel,
            Bounds=new Rectangle(Px(146),Px(87),Px(92),Px(34)),FlatStyle=FlatStyle.Flat };
          var now=new Button { Text="Restart now",DialogResult=DialogResult.OK,
            Bounds=new Rectangle(Px(248),Px(87),Px(122),Px(34)),FlatStyle=FlatStyle.Flat,
            BackColor=Color.FromArgb(137,211,161),ForeColor=Slate };
          dialog.Controls.AddRange(new Control[]{explanation,later,now});
          dialog.CancelButton=later;
          dialog.ActiveControl=later;
          if(dialog.ShowDialog(this)!=DialogResult.OK || closingAll || IsDisposed)return;
        }
        if(global::Slimeville.Update.NativeUpdate.ConfirmRestart())Close(); // normal two-tab close handshake
        else MessageBox.Show(this,"The update could not be verified. You can keep playing.",
          "Slimeville",MessageBoxButtons.OK,MessageBoxIcon.Information);
      } finally {prompting=false;}
    }
#endif

    async void FinishGame(object sender,FormClosingEventArgs e) {
      if(allowClose || e.CloseReason!=CloseReason.UserClosing)return;
      e.Cancel=true;
      if(closingAll)return;
      closingAll=true;
      await Task.Yield();
      if(IsDisposed)return;
      await Task.WhenAll(main.Finish(),alt?.Finish()??Task.CompletedTask);
      allowClose=true;
      if(!IsDisposed)Close();
    }

    // A profile owns its browser, failure UI, navigation and close handshake.
    // Only the active browser is visible. Switching never navigates or reloads.
    sealed class Session : IDisposable {
      readonly Client owner;
      readonly WebView2 view=new WebView2();
      readonly Button retry=new Button();
      readonly Label message=new Label();
      readonly bool isMain;
      string markerId,preference;
      Task<bool> pending;
      bool retryAvailable,failed;
      ulong currentNavigation;
      TaskCompletionSource<bool> closing;
      Task finishing;
      bool IsDisposed => view.IsDisposed || owner.IsDisposed;
      internal bool Closing => closing!=null;

      internal Session(Client owner,bool alternate) {
        this.owner=owner;
        isMain=!alternate;
        view.Name=alternate?"AltView":"MainView";
        view.DefaultBackgroundColor = Slate;
        view.AllowExternalDrop = false;
        view.CreationProperties = new CoreWebView2CreationProperties {
          UserDataFolder = Path.Combine(ProfileRoot,alternate?"Alt":"Main","WebView")
        };
        view.KeyDown += (s,e) => {
          if (e.KeyCode != Keys.F11 || e.Modifiers != Keys.None) return;
          e.Handled = e.SuppressKeyPress = true;
          owner.BeginInvoke(new Action(owner.ToggleFullscreen));
        };
        message.ForeColor = Color.White;
        message.TextAlign = ContentAlignment.MiddleCenter;
        message.Font = new Font("Segoe UI",11);
        message.Visible = false;
        retry.Text = "Try again";
        retry.Visible = false;
        retry.ForeColor = Color.White;
        retry.FlatStyle = FlatStyle.Flat;
        retry.Click += (s,e)=> {
          if (!retryAvailable || view.CoreWebView2 == null) { if(this==owner.alt)owner.CloseAlt();else owner.Close(); return; }
          message.Hide();
          retry.Hide();
          view.CoreWebView2.Navigate(Entry);
        };
        view.Visible=false;
        owner.Controls.AddRange(new Control[]{retry,message,view});
      }

      internal void Present() {
        bool show=owner.active==this;
        retry.Visible=message.Visible=show && failed;
        view.Visible=show && !failed;
      }
      internal void Focus() {
        if(failed)retry.Focus();else view.Focus();
      }
      internal void Place(int edge,int w,int h) {
        view.SetBounds(edge,edge,w-2*edge,h-2*edge);
        message.SetBounds(0,h/2-owner.Px(60),w,owner.Px(54));
        retry.SetBounds((w-owner.Px(120))/2,h/2+owner.Px(4),owner.Px(120),owner.Px(35));
      }
      void Problem(string text,bool canRetry) {
        if(IsDisposed || closing!=null)return;
        message.Text=text;
        retry.Text=canRetry?"Try again":"Close";
        retryAvailable=canRetry;
        failed=true;
        Present();
      }
      public void Dispose(){view.Dispose();retry.Dispose();message.Dispose();}

      internal Task Finish()=>finishing??(finishing=FinishOnce());
      async Task FinishOnce(){
        closing=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.Yield();
        try {
          if(IsDisposed)return;
          var web=view.CoreWebView2;
          if(web==null || !HostedPolicy.IsGamePage(web.Source))return;
          web.Navigate("about:blank");
          await Task.WhenAny(closing.Task,Task.Delay(2000));
        } catch(InvalidOperationException) { /* browser stopped */ }
          catch(COMException) { /* browser stopped */ }
      }

      // v2347 predates the desktop handshake. Its server-rendered form starts
      // pending and disabled. Only the game can finish restoring the account
      // and enable Play or offer sign-in. Never infer readiness for a new page.
      const string StartupReady =
        "(document.documentElement.dataset.q529World==='ready'||("+
        "document.readyState==='complete'&&!('q529World' in document.documentElement.dataset)&&"+
        "!document.getElementById('q529-launch-title')&&"+
        "!!document.querySelector('script[type=module][src=\"./main.js?v=2347\"]')&&"+
        "!!document.querySelector('#start-auth-inline:not(.is-pending)')&&"+
        "!!document.querySelector('#start-play-btn[aria-busy]')&&"+
        "!!document.querySelector('#start-play-btn:enabled[aria-busy=false],#start-login-link:not([hidden])')))";

      // The document can return 200 while the game entry fails to load. The
      // launcher offers a user-controlled retry, never a timed reload.
      async Task CheckStartup(CoreWebView2 web, ulong navigation) {
        for(int n=0;n<90;n++) {
          await Task.Delay(500);
          if (IsDisposed || closing!=null || currentNavigation!=navigation || failed) return;
          try {
            string page=web.Source;
            if(!HostedPolicy.IsGamePage(page))return;
            // Page can only be the fixed entry or an exact update timestamp.
            // Check again after the async result so an old document cannot
            // acknowledge a new navigation or a closing session.
            var ready=await web.ExecuteScriptAsync("window===top && location.href==='"+page+"' && "+StartupReady);
            if(IsDisposed || closing!=null || failed || currentNavigation!=navigation || web.Source!=page)return;
            if(ready=="true"){
#if NATIVE_UPDATES
              if(isMain)global::Slimeville.Update.NativeUpdate.Ready();
#endif
#if EXERCISE
              if(isMain)await global::Slimeville.Update.Exercise.Observe(web);
#endif
              return;
            }
          } catch (Exception) { return; }
        }
        if(!IsDisposed && currentNavigation==navigation)
          Problem("The game didn’t finish loading. Check your connection and try again.",true);
      }

      string StartupScript(bool enabled) {
        string option=isMain?"d.q529AltTabs='"+(enabled?"on":"off")+"';":"";
        return
            "if(window===top && location.origin==='"+HostedPolicy.Site+"' && location.pathname==='/' && (!location.search||/^\\?_v=\\d{13}$/.test(location.search)) && !location.hash){"+
            "const mark=()=>{const d=document.documentElement.dataset;d.q529NativeShots='true';d.q529NativeTitle='true';"+option+"};"+
            "if(document.documentElement)mark();else{const observer=new MutationObserver(()=>{if(document.documentElement){observer.disconnect();mark()}});observer.observe(document,{childList:true})}"+
            "document.addEventListener('DOMContentLoaded',()=>{const s=document.createElement('style');s.textContent='#q529-titlebar{width:calc(100vw - 138px)!important}';document.head.append(s)},{once:true});}";
      }

      bool ReadPreference(){
        try{return ProfileFile.Read(preference,2)=="on";}
        catch(Exception){return false;}
      }
      // Bindings in a newly navigated document wait for an in-flight receipt.
      Task<bool> AltChoice(bool? requested){
        if(pending!=null && !pending.IsCompleted)return pending;
        if(!requested.HasValue || owner.altEnabled==requested.Value)return Task.FromResult(owner.altEnabled);
        return pending=SavePreference(requested.Value);
      }
      async Task<bool> SavePreference(bool enabled){
        CoreWebView2 web=view.CoreWebView2;
        string replacement=null;
        try{
          replacement=await web.AddScriptToExecuteOnDocumentCreatedAsync(StartupScript(enabled));
          if(IsDisposed || closing!=null)return owner.altEnabled;
          ProfileFile.Write(preference,enabled?"on":"off");
          string prior=markerId;
          markerId=replacement;
          replacement=prior;
          owner.altEnabled=enabled;
          owner.StyleTabs();
        }catch(Exception){ /* Keep the last accepted value on write failure. */ }
        finally{
          if(!IsDisposed && replacement!=null)
            try{web.RemoveScriptToExecuteOnDocumentCreated(replacement);}catch(Exception){ /* renderer stopped */ }
        }
        return owner.altEnabled;
      }

      internal async void Start() {
        try {
          await view.EnsureCoreWebView2Async();
          if (IsDisposed || closing!=null) return;
          var web=view.CoreWebView2;
          var settings=web.Settings;
          settings.AreHostObjectsAllowed=false;
          settings.IsWebMessageEnabled=false;
          settings.IsNonClientRegionSupportEnabled=true;
          settings.AreBrowserAcceleratorKeysEnabled=false;
          settings.AreDefaultContextMenusEnabled=false;
          settings.AreDefaultScriptDialogsEnabled=false;
          settings.AreDevToolsEnabled=false;
          settings.IsGeneralAutofillEnabled=false;
          settings.IsPasswordAutosaveEnabled=false;
          settings.IsBuiltInErrorPageEnabled=false;
          settings.IsStatusBarEnabled=false;
          settings.IsZoomControlEnabled=false;
          settings.IsSwipeNavigationEnabled=false;
          web.NavigationStarting+=(s,e)=> {
            if(closing!=null){e.Cancel=e.Uri!="about:blank";return;}
            if(!HostedPolicy.IsGamePage(e.Uri)){ e.Cancel=true;return; }
            currentNavigation=e.NavigationId;
          };
          web.FrameNavigationStarting+=(s,e)=>{
            if(closing!=null || !HostedPolicy.IsGuideFrame(web.Source,e.Uri))e.Cancel=true;
          };
          web.NewWindowRequested+=(s,e)=>{
            e.Handled=true;
            if(!e.IsUserInitiated || closing!=null || owner.active!=this ||
               !HostedPolicy.IsGamePage(web.Source) || !HostedPolicy.IsBrowserLink(e.Uri))return;
            string link=e.Uri;
            owner.BeginInvoke(new Action(()=>{
              if(IsDisposed || closing!=null || owner.active!=this)return;
              try {
                Process.Start(new ProcessStartInfo { FileName=link,UseShellExecute=true,Verb="open" })?.Dispose();
              } catch(System.ComponentModel.Win32Exception) {
                MessageBox.Show(owner,"Windows couldn't open the link. Check your default browser in Windows Settings.",
                  "Slimeville",MessageBoxButtons.OK,MessageBoxIcon.Information);
              }
            }));
          };
          web.LaunchingExternalUriScheme+=(s,e)=>e.Cancel=true;
          web.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
          web.BasicAuthenticationRequested+=(s,e)=>e.Cancel=true;
          web.ClientCertificateRequested+=(s,e)=>e.Handled=true;
          web.DownloadStarting+=(s,e)=>e.Cancel=true;
          web.ServerCertificateErrorDetected+=(s,e)=>e.Action=CoreWebView2ServerCertificateErrorAction.Cancel;
          web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
          web.WebResourceRequested+=(s,e)=>{
            bool allowed=false;
            try {
              allowed=HostedPolicy.Allows(web.Source,e.Request.Uri,e.Request.Method,e.ResourceContext);
            } catch { allowed=false; }
            if(!allowed)e.Response=web.Environment.CreateWebResourceResponse(null,403,"Blocked","Content-Length: 0");
          };
          web.NavigationCompleted+=async (s,e)=>{
            if(closing!=null) {
              if(!IsDisposed && web.Source=="about:blank")closing.TrySetResult(true);
              return;
            }
            if(e.NavigationId!=currentNavigation || IsDisposed)return;
            if(!e.IsSuccess || e.HttpStatusCode!=200 || !HostedPolicy.IsGamePage(web.Source)) {
              if(e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                Problem("Slimeville is unavailable. Check your connection and try again.",true);
              return;
            }
            failed=false;
            Present();
            if(this==owner.active)Focus();
            await CheckStartup(web,e.NavigationId);
          };
          web.ProcessFailed+=(s,e)=>{
            if(e.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessExited)
              Problem("Slimeville stopped responding.",true);
          };
          if(isMain){
            // The profile directory comes from this host. No renderer-provided path.
            preference=Path.Combine(view.CreationProperties.UserDataFolder,"alt-tabs.txt");
            owner.altEnabled=ReadPreference();
            owner.StyleTabs();
          }
          markerId=await web.AddScriptToExecuteOnDocumentCreatedAsync(StartupScript(owner.altEnabled));
          if(IsDisposed || closing!=null)return;
          Action restart=null;
#if NATIVE_UPDATES
          restart=()=>owner.RequestRestart(this);
#endif
          Func<bool?,Task<bool>> choice=null;
          if(isMain)choice=AltChoice;
          Photos.Install(view,web,view.CreationProperties.UserDataFolder,choice,restart,drawChrome:frame=>{
            if(IsDisposed || owner.active!=this || closing!=null)throw new InvalidOperationException();
            owner.DrawChrome(frame);
          });
          if(!IsDisposed)web.Navigate(Entry);
        } catch (Exception) {
          Problem("Slimeville needs Microsoft Edge WebView2. Close the preview and check the runtime.",false);
        }
      }
    }
  }
}
