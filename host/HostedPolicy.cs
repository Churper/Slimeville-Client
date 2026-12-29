using System;
using System.Text.RegularExpressions;
using Context=Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext;

namespace Slimeville {
  // The Windows client starts at https://slimeville.online/. Only the game’s
  // update timestamp may vary. Login and account APIs stay in the game.
  internal static class HostedPolicy {
    internal const string Site = "https://slimeville.online";
    internal const string Entry = Site + "/";
    internal const string Backend = "https://qzanopebxsibszwtbbnc.supabase.co";
    internal const string Relay = "wss://skilling.onrender.com/";
    const string RelayHttp = "https://skilling.onrender.com";
    static readonly Regex Update = new Regex(@"\A"+Regex.Escape(Entry)+@"\?_v=[0-9]{13}\z");
    internal static bool IsGamePage(string url){
      return url!=null && (url==Entry || Update.IsMatch(url));
    }
    const string AccountId = @"[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}";
    static readonly Regex VoteWidget = new Regex(
      @"\Ahttps://scapelikes\.com/widget/vote/data/\?slug=slimeville-online(?:&identifier="+AccountId+@")?\z");
    const string Campaign = @"utm_[a-z_]+=[a-zA-Z0-9._~-]+";
    static readonly Regex VoteLink = new Regex(
      @"\Ahttps://scapelikes\.com/vote/slimeville-online(?:/"+AccountId+@")?/?(?:\?"+Campaign+"(?:&"+Campaign+@")*)?\z");
    // Only the profile name and share text vary. Keep the share destinations
    // and the embedded invite URL fixed to the ones in the game.
    const string EncodedText = @"[a-zA-Z0-9%._~'()!*+-]+";
    const string Invite = "https%3A%2F%2Fslimeville.online%2F";
    static readonly Regex ShareLink = new Regex(@"\Ahttps://(?:"+
      @"slimeville\.online/slimetrics/#player\?name="+EncodedText+
      @"|twitter\.com/intent/tweet\?text="+EncodedText+"&url="+Invite+
      @"|www\.reddit\.com/submit\?url="+Invite+"&title="+EncodedText+
      @"|wa\.me/\?text="+EncodedText+Invite+@")\z");
    // These open in the default browser only. They do not grant navigation
    // or network access to the hosted game.
    internal static bool IsBrowserLink(string url){
      switch(url){
        case Site+"/terms.html":
        case Site+"/privacy.html":
        case Site+"/download/":
        case Site+"/slimetrics/":
        case "https://scapelikes.com/game/slimeville-online":
        case "https://discord.gg/4up2AueW3f":
        case "https://discord.com/channels/@me":
        case "https://www.reddit.com/r/SlimeVille/":
        case "https://www.reddit.com/submit":
        case "https://x.com/SlimeVilleGame":
        case "https://x.com/home":
        case "https://bsky.app/profile/slimeville.bsky.social":
        case "https://ko-fi.com/burga":
        case "https://www.twitch.tv/Commonvirus":
        case "https://gityx.com/":
        case "https://www.facebook.com/sharer/sharer.php?u="+Invite:
          return true;
        default:return url!=null && (VoteLink.IsMatch(url) || ShareLink.IsMatch(url));
      }
    }
    // The in-game Guide uses same-site documents, including nested map
    // previews. They are never game entries or native control surfaces.
    static readonly Regex Guide = new Regex(@"\A"+Regex.Escape(Entry)+
      @"(?:guide(?:\.(?:es|id|ja|zh))?\.html|wiki/(?:(?:[a-zA-Z0-9_-]+/)?[a-zA-Z0-9_-]+\.html)?)"+
      @"(?:\?embed=?)?(?:#[a-zA-Z0-9_-]+)?\z");
    static readonly Regex GuideTool = new Regex(@"\A"+Regex.Escape(Entry)+
      @"wiki/(?:map\.html\?(?:embed=1&)?marker=[a-zA-Z0-9._-]+(?:&scope=[a-zA-Z0-9%._-]+)?(?:&resource=[a-zA-Z0-9%._~'()+!-]+)?"+
      @"|topics/skill-xp\.html\?skill=[a-zA-Z0-9_-]+)(?:&embed=?)?(?:#[a-zA-Z0-9_-]+)?\z");
    internal static bool IsGuideFrame(string page,string url){
      return IsGamePage(page) && url!=null && (Guide.IsMatch(url) || GuideTool.IsMatch(url));
    }
    static readonly Regex Files = new Regex(@"\.(?:css|m?js|json|woff2|webp|png|ico|jpg|jpeg|svg|gif|avif|glb|gltf|bin|wav|mp3|ogg|webm|wasm|mp4|m4a|zip)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex ESM = new Regex(@"^/(?:@supabase/supabase-js@2\.116\.0|@supabase/(?:auth|functions|storage|realtime|postgrest|supabase)-js@2\.116\.0/es20[0-9]{2}/(?:dist/tracingRegistry|[a-z]+-js)\.mjs|@supabase/phoenix@0\.4\.5/es20[0-9]{2}/phoenix\.mjs|node/[a-z0-9_-]+\.mjs|tslib@2\.8\.1/es20[0-9]{2}/tslib\.mjs|iceberg-js@(?:\^|%5E)?0\.8\.1(?:/es20[0-9]{2}/iceberg-js\.mjs)?|chess\.js@1\.0\.0-beta\.6(?:/es20[0-9]{2}/chess\.mjs)?)\z");
    static readonly Regex Portrait = new Regex(@"^/storage/v1/object/portraits/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\z");
    static readonly Regex CameraPhoto = new Regex(@"\A/storage/v1/object/sign/camera-photos/[a-f0-9]{64}(?:\.thumb)?\.webp\?token=[a-zA-Z0-9_.-]+\z");
    static readonly Regex Rest = new Regex(@"^/rest/v1/(?:rpc/)?[a-zA-Z_][a-zA-Z_0-9]*\z");
    internal static bool StaticGet(string url,Context kind) {
      if(IsGamePage(url))return kind==Context.Document;
      if(kind==Context.Document || kind==Context.Websocket || String.IsNullOrEmpty(url))return false;
      if(url.StartsWith("blob:"+Entry,StringComparison.Ordinal)||url.StartsWith("data:",StringComparison.Ordinal))return true;
      Uri u;
      if(!CleanHttps(url,out u))return false;
      string p=u.AbsolutePath;
      switch(u.GetLeftPart(UriPartial.Authority)){
        case Site:
          if(Files.IsMatch(p)||p=="/slimeville.webmanifest")return true;
          return kind==Context.Fetch && u.Query=="" &&
            (p=="/terms.html" || p=="/privacy.html" ||
            Regex.IsMatch(p,@"^/wiki/(?:[a-zA-Z0-9_-]+/)*[a-zA-Z0-9_-]+\.html\z"));
        case "https://cdn.jsdelivr.net":
          return (p=="/npm/three@0.164.1/build/three.module.js" ||
            p.StartsWith("/npm/three@0.164.1/examples/jsm/",StringComparison.Ordinal) && p.EndsWith(".js",StringComparison.Ordinal))&&u.Query=="";
        case "https://esm.sh": return ESM.IsMatch(p)&&(u.Query==""||Regex.IsMatch(u.Query,@"^\?target=es20[0-9]{2}\z"));
        case "https://fonts.googleapis.com":return p=="/css2";
        case "https://fonts.gstatic.com":return p.StartsWith("/s/",StringComparison.Ordinal)&&p.EndsWith(".woff2",StringComparison.Ordinal);
        default:return false;
      }
    }
    static bool CleanHttps(string url,out Uri u){
      u=null;
      if(String.IsNullOrEmpty(url)||url.IndexOf('\\')>=0||url.IndexOf('#')>=0||!Uri.TryCreate(url,UriKind.Absolute,out u))return false;
      return u.Scheme=="https"&&u.IsDefaultPort&&u.UserInfo.Length==0&&url.StartsWith(u.GetLeftPart(UriPartial.Authority)+"/",StringComparison.Ordinal);
    }
    internal static bool Allows(string page,string url,string method,Context kind) {
      if(kind==Context.Document && method=="GET" && IsGuideFrame(page,url))return true;
      if(method=="GET" && StaticGet(url,kind))return true;
      if(!IsGamePage(page)||kind==Context.Document)return false;
      if(kind==Context.Websocket)return method=="GET"&&url==Relay;
      if(method=="GET" && (kind==Context.Fetch || kind==Context.XmlHttpRequest) && url!=null && VoteWidget.IsMatch(url))return true;
      Uri u;
      if(!CleanHttps(url,out u))return false;
      var origin=u.GetLeftPart(UriPartial.Authority);
      string path=u.AbsolutePath;
      bool post=method=="POST"||method=="OPTIONS";
      if(origin==RelayHttp)return post && (path=="/scapelikes/vote-status"||path=="/scapelikes/vote-claim");
      if(origin!=Backend)return false;
      if(method=="GET" && kind==Context.Image && CameraPhoto.IsMatch(u.PathAndQuery))return true;
      if(path=="/auth/v1/token"||path=="/auth/v1/signup"||path=="/auth/v1/logout")return post;
      if(path=="/auth/v1/user")return method=="GET"||method=="PUT"||method=="OPTIONS";
      if(Rest.IsMatch(path))return post||method=="GET"||method=="HEAD"||method=="PATCH"||method=="DELETE";
      return Portrait.IsMatch(path)&&(post||method=="DELETE");
    }
  }
}
