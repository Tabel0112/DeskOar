using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    // Owned by one serial MCP connection. Never connect to an existing
    // browser. In particular, never treat an arbitrary targetId as a tab.
    internal sealed class DomSession
    {
        DomPipe pipe;
        string browser;
        readonly Dictionary<string,string> attached=new Dictionary<string,string>();
        readonly Stopwatch clock=new Stopwatch();
        CancellationToken cancel;
        Action check;
        bool dispatched;
        static readonly Lazy<string> Script=new Lazy<string>(() => {
            using (var reader=new StreamReader(typeof(DomSession).Assembly.GetManifestResourceStream("DeskOar.dom.js"),Encoding.UTF8))
                return reader.ReadToEnd();
        });

        internal void Close()
        {
            var old=pipe;
            pipe=null;
            browser=null;
            attached.Clear();
            try { old?.Dispose(); } catch {}
        }

        static string Text(Map row,string key) => row.TryGetValue(key,out object value) ? value as string : null;
        static DeskError Unknown() => new DeskError("UNKNOWN_OUTCOME",
            "The page may have changed. Check tabs and read again before taking another action.","unknown");
        static DeskError Unavailable() => new DeskError("BROWSER_UNAVAILABLE",
            "Could not start an isolated browser. Check the browser installation and policy.");

        internal Map Call(Map args,CancellationToken cancel,Action checkPermission)
        {
            this.cancel=cancel;
            check=checkPermission;
            clock.Restart();
            dispatched=false;
            try {
                cancel.ThrowIfCancellationRequested();
                check();
                var result=Execute(args);
                // Keep the final gate inside the same dispatch accounting as
                // follow-up commands. Revocation cannot undo a sent action.
                check();
                return result;
            } catch (OperationCanceledException) { Close(); throw; }
              catch (DeskError e) {
                if (e.Code=="PAUSED") {
                    Close();
                    if (dispatched) throw new DeskError("PAUSED","Permission changed after dispatch. Check the result before retrying.","unknown");
                }
                throw;
            } catch {
                Close();
                if (dispatched) throw Unknown();
                throw new DeskError("CDP_ERROR","Lost the isolated browser connection. Open a new session.");
            } finally {
                check=null;
                this.cancel=default(CancellationToken);
            }
        }

        Map Execute(Map args)
        {
            string op=(string)args["op"];
            if (op=="close") {
                dispatched=true;
                Close();
                return new Map { ["closed"]=true };
            }
            if (pipe!=null && !pipe.Running) Close();
            if (op=="open") return Open(args);
            if (pipe==null) throw new DeskError("NO_SESSION","Open an isolated browser tab first.");
            var pages=Pages();
            if (op=="tabs") return new Map { ["tabs"]=pages.Select(Tab).ToArray(),["outcome"]="verified" };
            string tab=(string)args["tab"];
            if (!pages.Any(p=>Text(p,"targetId")==tab))
                throw new DeskError("STALE_TAB","List tabs again.");
            if (op=="switch") {
                Command("Target.activateTarget",new Map { ["targetId"]=tab },write:true);
                return new Map { ["tab"]=tab };
            }
            return Page(args,op,tab);
        }

        Map Command(string method,Map parameters=null,string session=null,bool write=false)
        {
            int remaining=20000-(int)clock.ElapsedMilliseconds;
            if (remaining<=0) throw new TimeoutException();
            var permission=check;
            bool attempted=false;
            Map response;
            try {
                response=pipe.Command(method,parameters,session,cancel,()=>{
                    permission();
                    attempted=true;
                },remaining);
            } finally {
                // Do not mark a write when the pipe's final gate refused it.
                if (write && attempted) dispatched=true;
            }
            if (response.ContainsKey("error")) {
                if (dispatched) throw Unknown();
                throw new DeskError("CDP_ERROR","The browser could not complete the request. List tabs and read again.");
            }
            return (Map)response["result"];
        }

        Map[] Pages()
        {
            var pages=((object[])Command("Target.getTargets")["targetInfos"]).Cast<Map>()
                .Where(p=>Text(p,"type")=="page" && String.IsNullOrEmpty(Text(p,"subtype"))).ToArray();
            var valid=new HashSet<string>(pages.Select(p=>Text(p,"targetId")));
            foreach (var stale in attached.Keys.Where(k=>!valid.Contains(k)).ToArray()) attached.Remove(stale);
            return pages;
        }

        static Map Tab(Map p)
        {
            string url=Text(p,"url"),title=Text(p,"title") ?? "";
            if (title==url) title=Protocol.SearchOrigin(url) ?? "";
            else title=Regex.Replace(title,@"\S+",m=>{
                string token=m.Value;
                int suffix=token.IndexOfAny(new[]{'?','#'});
                if (token.Contains("://")) return "[url]";
                if (suffix<=0) return token;
                string host=token.Substring(0,suffix);
                return host.Contains(".") || host.Contains(":") || host.IndexOf("localhost",StringComparison.OrdinalIgnoreCase)>=0
                    ? "[url]" : token;
            });
            if (title.Length>200) title=title.Substring(0,char.IsHighSurrogate(title[199]) ? 199 : 200);
            return new Map { ["tab"]=p["targetId"],["title"]=title,["origin"]=Protocol.SearchOrigin(url) };
        }

        Map Open(Map args)
        {
            string requested=Text(args,"browser") ?? browser ?? "chrome";
            if (requested!="chrome" && requested!="edge") throw Unavailable();
            if (browser!=null && browser!=requested)
                throw new DeskError("BROWSER_MISMATCH","Close this isolated session before changing browsers.");
            string blank=null;
            if (pipe==null) {
                try {
                    pipe=new DomPipe();
                    pipe.Launch(WindowsDesktop.Executable(requested),check);
                    var argv=(object[])Command("Browser.getBrowserCommandLine")["arguments"];
                    if (!argv.Contains("--user-data-dir="+pipe.Profile)) throw Unavailable();
                    var pages=Pages();
                    // Some browser builds initially answer before creating the
                    // first page. Only consider the unique startup blank.
                    for (int i=0;i<20 && pages.Length==0;i++) {
                        if (cancel.WaitHandle.WaitOne(50)) cancel.ThrowIfCancellationRequested();
                        pages=Pages();
                    }
                    // Fail closed if an enterprise policy redirected the
                    // effective profile despite the requested command line.
                    if (!Directory.Exists(Path.Combine(pipe.Profile,"Default"))) throw Unavailable();
                    if (pages.Length==1 && Text(pages[0],"url")=="about:blank") blank=Text(pages[0],"targetId");
                    browser=requested;
                } catch (OperationCanceledException) { Close(); throw; }
                  catch (DeskError e) when (e.Code=="PAUSED") { Close(); throw; }
                  catch { Close(); throw Unavailable(); }
            }
            var created=Command("Target.createTarget",new Map { ["url"]=args["url"] },write:true);
            string tab=(string)created["targetId"];
            if (blank!=null && blank!=tab) {
                try {
                    if (Pages().Any(p=>Text(p,"targetId")==blank && Text(p,"url")=="about:blank"))
                        Command("Target.closeTarget",new Map { ["targetId"]=blank });
                } catch (DeskError e) when (e.Code=="UNKNOWN_OUTCOME") {} // User already closed it.
            }
            // The target can exist before the first navigation commits.
            // Observe only, never re-issue the navigation.
            var session=Attach(tab);
            long until=clock.ElapsedMilliseconds+6000;
            do {
                var frame=Frame(session);
                if (!String.IsNullOrEmpty(Text(frame,"unreachableUrl"))) break;
                if (Protocol.SearchOrigin(Text(frame,"url"))!=null)
                    return new Map { ["tab"]=tab,["opened"]=true };
                if (cancel.WaitHandle.WaitOne(50)) cancel.ThrowIfCancellationRequested();
            } while (clock.ElapsedMilliseconds<until);
            throw Unknown();
        }

        string Attach(string tab)
        {
            if (!attached.TryGetValue(tab,out string session)) {
                var target=Command("Target.attachToTarget",new Map { ["targetId"]=tab,["flatten"]=true });
                attached[tab]=session=(string)target["sessionId"];
            }
            return session;
        }

        Map Frame(string session)
        {
            var tree=(Map)Command("Page.getFrameTree",null,session)["frameTree"];
            return (Map)tree["frame"];
        }

        Map Page(Map args,string op,string tab)
        {
            string session=Attach(tab);
            bool history=op=="back" || op=="forward";
            var input=new Map(args) { ["expectedOrigin"]=Protocol.SearchOrigin((string)args["expectedOrigin"],true) };
            if (history) input["op"]="check";
            Map reply;
            try {
                var frame=Frame(session);
                var world=Command("Page.createIsolatedWorld",new Map {
                    ["frameId"]=frame["id"],["worldName"]="DeskOar"
                },session);
                // No caller-supplied source or page-world execution. The script
                // validates the live document and consumes the snapshot in JS.
                var evaluated=Command("Runtime.evaluate",new Map {
                    ["contextId"]=world["executionContextId"],["returnByValue"]=true,["awaitPromise"]=true,
                    ["userGesture"]=op=="click",
                    ["expression"]="("+Script.Value+"\n)("+Json.Encode(input)+")"
                },session,op!="read" && !history);
                if (evaluated.ContainsKey("exceptionDetails") ||
                    !((Map)evaluated["result"]).TryGetValue("value",out var value) || !(value is Map result)) {
                    if (dispatched) throw Unknown();
                    throw new DeskError("CDP_ERROR","The document changed or is unavailable. Read again.");
                }
                reply=result;
            } catch (DeskError e) {
                if (e.Code=="CDP_ERROR" || e.Code=="UNKNOWN_OUTCOME") attached.Remove(tab);
                throw;
            }
            if (!Equals(reply["ok"],true))
                throw new DeskError(Text(reply,"code") ?? "CDP_ERROR",Text(reply,"message") ?? "Read again.",
                    Text(reply,"outcome") ?? "failed");
            if (!history) {
                reply["tab"]=tab;
                if (op=="read") reply["outcome"]="verified";
                return reply;
            }
            var navigation=Command("Page.getNavigationHistory",null,session);
            var entries=(object[])navigation["entries"];
            int current=(int)navigation["currentIndex"],next=current+(op=="back" ? -1 : 1);
            if (current<0 || current>=entries.Length || next<0 || next>=entries.Length ||
                Protocol.SearchOrigin(Text((Map)entries[current],"url"))!=(string)input["expectedOrigin"] ||
                Protocol.SearchOrigin(Text((Map)entries[next],"url"))==null)
                throw new DeskError("NO_HISTORY","No available web page in that direction. Read the current tab.");
            var entry=((Map)entries[next])["id"];
            Command("Page.navigateToHistoryEntry",new Map { ["entryId"]=entry },session,true);
            long until=clock.ElapsedMilliseconds+6000;
            do {
                navigation=Command("Page.getNavigationHistory",null,session);
                entries=(object[])navigation["entries"];
                current=(int)navigation["currentIndex"];
                if (current>=0 && current<entries.Length && Equals(((Map)entries[current])["id"],entry))
                    return new Map { ["tab"]=tab,["navigated"]=true };
                if (cancel.WaitHandle.WaitOne(50)) cancel.ThrowIfCancellationRequested();
            } while (clock.ElapsedMilliseconds<until);
            throw Unknown();
        }
    }
}
