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
            if (op=="tabs") return new Map { ["tabs"]=pages.Select(Tab).ToArray(),["outcome"]="verified",["profile"]=pipe.Mode,["browser"]=browser };
            string tab=(string)args["tab"];
            if (!pages.Any(p=>Text(p,"targetId")==tab))
                throw new DeskError("STALE_TAB","List tabs again.");
            if (op=="switch") {
                Command("Target.activateTarget",new Map { ["targetId"]=tab },write:true);
                return new Map { ["tab"]=tab };
            }
            if (op=="gather") return Gather(args,tab);
            if (!new[]{"read","click","search","fill","select","scroll","back","forward","batch","extract","collect"}.Contains(op))
                throw new DeskError("INVALID_ARGUMENT","Unsupported DOM operation.");
            return Page(args,op,tab,pages);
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
            string mode=Text(args,"profile") ?? "temporary";
            if (pipe!=null && pipe.Mode!=mode)
                throw new DeskError("PROFILE_MISMATCH","Omitted profile means temporary. Close the current session before changing profiles.");
            if (browser!=null && browser!=requested)
                throw new DeskError("BROWSER_MISMATCH","Close this isolated session before changing browsers.");
            string blank=null;
            if (pipe==null) {
                try {
                    pipe=new DomPipe();
                    pipe.Launch(WindowsDesktop.Executable(requested),requested,mode,check);
                    var argv=(object[])Command("Browser.getBrowserCommandLine")["arguments"];
                    if (!argv.Contains("--user-data-dir="+pipe.Profile) || !argv.Contains("--remote-debugging-pipe")) throw Unavailable();
                    var pages=Pages();
                    // Some browser builds initially answer before creating the
                    // first page. Only consider the unique startup blank.
                    for (int i=0;i<20 && pages.Length==0;i++) {
                        if (cancel.WaitHandle.WaitOne(50)) cancel.ThrowIfCancellationRequested();
                        pages=Pages();
                    }
                    // Fail closed if an enterprise policy redirected the
                    // effective profile despite the requested command line.
                    pipe.VerifyProfile();
                    if (mode=="persistent") VerifyEffectiveProfile(requested);
                    if (pages.Length==1 && Text(pages[0],"url")=="about:blank") blank=Text(pages[0],"targetId");
                    browser=requested;
                } catch (OperationCanceledException) { Close(); throw; }
                  catch (DeskError e) when (e.Code=="PAUSED" || e.Code.StartsWith("PROFILE_",StringComparison.Ordinal)) { Close(); throw; }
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
                if (Protocol.SearchOrigin(Text(frame,"url"))!=null &&
                    Equals(Inspect(session,frame,"document.readyState !== 'loading'"),true))
                    return new Map { ["tab"]=tab,["opened"]=true,["profile"]=mode,["browser"]=requested };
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

        // A managed browser may override --user-data-dir. An existing Default
        // directory alone cannot establish that it is in use by this child.
        void VerifyEffectiveProfile(string requested)
        {
            string url=requested=="edge" ? "edge://version/" : "chrome://version/";
            string tab=(string)Command("Target.createTarget",new Map { ["url"]=url })["targetId"];
            string session=Attach(tab);
            long until=clock.ElapsedMilliseconds+3000;
            do {
                var frame=Frame(session);
                if (Text(frame,"url")==url &&
                    Inspect(session,frame,"document.getElementById('profile_path')?.textContent") is string path &&
                    String.Equals(path.Trim(),Path.Combine(pipe.Profile,"Default"),StringComparison.OrdinalIgnoreCase)) {
                    Command("Target.closeTarget",new Map { ["targetId"]=tab });
                    return;
                }
                Pause();
            } while (clock.ElapsedMilliseconds<until);
            throw new DeskError("PROFILE_UNAVAILABLE","Browser did not confirm the dedicated profile. Check browser policy or use a temporary profile.");
        }

        void Pause()
        {
            if (cancel.WaitHandle.WaitOne(50)) cancel.ThrowIfCancellationRequested();
        }

        object Inspect(string session,Map frame,string expression,bool gesture=false,bool write=false)
        {
            var world=Command("Page.createIsolatedWorld",new Map {
                ["frameId"]=frame["id"],["worldName"]="DeskOar"
            },session);
            var evaluated=Command("Runtime.evaluate",new Map {
                ["contextId"]=world["executionContextId"],["returnByValue"]=true,["awaitPromise"]=true,
                ["userGesture"]=gesture,["expression"]=expression
            },session,write);
            if (evaluated.ContainsKey("exceptionDetails")) return null;
            ((Map)evaluated["result"]).TryGetValue("value",out var value);
            return value;
        }

        static bool Changed(Map frame,Map prior) =>
            Text(frame,"loaderId")!=Text(prior,"loaderId") || Text(frame,"url")!=Text(prior,"url") ||
            Text(frame,"urlFragment")!=Text(prior,"urlFragment");

        Map Follow(Map args,string source,string session,Map prior,Map[] before)
        {
            Map Uncertain(string code) => new Map {
                ["ok"]=true,["tab"]=source,["linkDispatched"]=true,["followed"]=false,["outcome"]="dispatched",
                ["code"]=code,["next"]="List tabs and read the intended page. Do not repeat the click."
            };
            string expected=Protocol.SearchOrigin(Text(args,"destinationOrigin") ?? Text(args,"expectedOrigin"),true);
            if (expected==null) return Uncertain("ORIGIN_MISMATCH");
            var original=new HashSet<string>(before.Select(p=>Text(p,"targetId")));
            long until=clock.ElapsedMilliseconds+6000;
            string candidate=null;
            try {
                do {
                    var added=Pages().Where(p=>!original.Contains(Text(p,"targetId"))).ToArray();
                    bool moved=Changed(Frame(session),prior);
                    if (added.Length>1 || (added.Length==1 && (moved || Text(added[0],"openerId")!=source)))
                        return Uncertain("AMBIGUOUS_NAVIGATION");
                    if (!moved && added.Length==0) { Pause(); continue; }
                    string tab=moved ? source : Text(added[0],"targetId");
                    if (candidate!=null && candidate!=tab) return Uncertain("AMBIGUOUS_NAVIGATION");
                    candidate=tab;
                    string dest=Attach(tab);
                    var frame=Frame(dest);
                    string url=Text(frame,"url");
                    if (String.IsNullOrEmpty(url) || url=="about:blank") { Pause(); continue; }
                    if (frame.ContainsKey("unreachableUrl") || Protocol.SearchOrigin(url)!=expected)
                        return Uncertain("ORIGIN_MISMATCH");
                    if (!Equals(Inspect(dest,frame,"document.readyState !== 'loading'"),true)) { Pause(); continue; }
                    Command("Target.activateTarget",new Map { ["targetId"]=tab },write:true);
                    var input=new Map { ["op"]="read",["expectedOrigin"]=expected };
                    foreach (var key in new[]{"waitFor","waitMs","limit"}) if (args.ContainsKey(key)) input[key]=args[key];
                    var view=Page(input,"read",tab);
                    var fresh=Pages().Select(p=>Text(p,"targetId")).Except(original);
                    if (!fresh.SequenceEqual(moved ? new string[0] : new[]{tab}) || Changed(Frame(dest),frame) ||
                        (!moved && Changed(Frame(session),prior))) return Uncertain("AMBIGUOUS_NAVIGATION");
                    view["linkDispatched"]=true;
                    view["followed"]=true;
                    view["sourceTab"]=source;
                    view["newTab"]=!moved;
                    return view;
                } while (clock.ElapsedMilliseconds<until);
                return Uncertain("NAVIGATION_UNCONFIRMED");
            } catch (DeskError e) when (e.Code!="PAUSED") { return Uncertain(e.Code); }
        }

        Map Gather(Map args,string source)
        {
            var input=new Map(args) { ["op"]="resolveLinks" };
            var resolved=Page(input,"resolveLinks",source);
            string expected=Protocol.SearchOrigin(Text(args,"expectedOrigin"),true);
            var ids=((System.Collections.IList)args["ids"]).Cast<string>().ToArray();
            if (expected==null || !(resolved["urls"] is object[] urls) || urls.Length!=ids.Length ||
                ids.Length<1 || ids.Length>8 ||
                urls.Any(v=>!(v is string url) || Encoding.UTF8.GetByteCount(url)>8192 || Protocol.SearchOrigin(url)!=expected))
                throw new DeskError("ORIGIN_MISMATCH","Use visible links on the expected origin.");
            var pages=new List<Map>();
            int completed=0;
            string failure=null;
            var detail=new Map {
                ["op"]="extract",["expectedOrigin"]=expected,
                ["limit"]=Math.Min(25,args.ContainsKey("limit") ? (int)args["limit"] : 25),
                ["waitMs"]=Math.Min(1400,args.ContainsKey("waitMs") ? (int)args["waitMs"] : args.ContainsKey("waitFor") ? 1400 : 0)
            };
            foreach (var key in new[]{"columns","waitFor"}) if (args.ContainsKey(key)) detail[key]=args[key];
            for (int i=0;i<ids.Length;i++) {
                if (clock.ElapsedMilliseconds>=15000) { failure="TIME_LIMIT"; break; }
                var page=new Map { ["id"]=ids[i] };
                string child=null;
                try {
                    string tab=(string)Command("Target.createTarget",new Map { ["url"]=urls[i] },write:true)["targetId"];
                    if (tab==source || String.IsNullOrEmpty(tab)) throw new InvalidDataException();
                    child=tab;
                    string dest=Attach(tab);
                    long until=clock.ElapsedMilliseconds+3000;
                    do {
                        var frame=Frame(dest);
                        string actual=Text(frame,"url");
                        if (!String.IsNullOrEmpty(actual) && actual!="about:blank") {
                            if (frame.ContainsKey("unreachableUrl") || Protocol.SearchOrigin(actual)!=expected)
                                throw new DeskError("ORIGIN_MISMATCH","Unexpected origin.");
                            if (Equals(Inspect(dest,frame,"document.readyState !== 'loading'"),true)) {
                                var result=Page(detail,"extract",tab);
                                // Node IDs and snapshots belong to the disposable tab.
                                if (result.TryGetValue("records",out var records) && records is object[] rows)
                                    page["records"]=rows.Cast<Map>().Select(row=>new Map {
                                        ["text"]=row["text"],["fields"]=row["fields"]
                                    }).ToArray();
                                foreach (var key in new[]{"matched","truncated"})
                                    if (result.ContainsKey(key)) page[key]=result[key];
                                if (result.TryGetValue("matched",out var matched) && Equals(matched,false)) page["code"]="WAIT_TIMEOUT";
                                break;
                            }
                        }
                        Pause();
                    } while (clock.ElapsedMilliseconds<until);
                    if (!page.ContainsKey("records")) page["code"]="NAVIGATION_UNCONFIRMED";
                } catch (DeskError e) when (e.Code!="PAUSED") { page["code"]=e.Code; }
                if (child!=null) {
                    try {
                        var closed=Command("Target.closeTarget",new Map { ["targetId"]=child });
                        if (!closed.TryGetValue("success",out var success) || !Equals(success,true)) failure="CLEANUP_UNCONFIRMED";
                    } catch (DeskError e) when (e.Code!="PAUSED") { failure="CLEANUP_UNCONFIRMED"; }
                    attached.Remove(child);
                } else failure="OPEN_UNCONFIRMED";
                pages.Add(page);
                if (!page.ContainsKey("code")) completed++;
                if (failure!=null) break;
            }
            try { Command("Target.activateTarget",new Map { ["targetId"]=source },write:true); }
            catch (DeskError e) when (e.Code!="PAUSED") { failure="SOURCE_UNAVAILABLE"; }
            bool partial=failure!=null || completed!=ids.Length;
            var output=new Map { ["ok"]=true,["tab"]=source,["pages"]=pages,["completed"]=completed,
                ["partial"]=partial,["outcome"]=partial ? "dispatched" : "verified" };
            output["stopReason"]=failure ?? (partial ? "PARTIAL" : "COMPLETED");
            if (partial) output["code"]=output["stopReason"];
            return output;
        }

        Map Page(Map args,string op,string tab,Map[] pages=null)
        {
            string session=Attach(tab);
            bool history=op=="back" || op=="forward";
            var input=new Map(args) { ["expectedOrigin"]=Protocol.SearchOrigin((string)args["expectedOrigin"],true) };
            if (history) input["op"]="check";
            Map reply,frame;
            try {
                frame=Frame(session);
                if (frame.ContainsKey("unreachableUrl") || Protocol.SearchOrigin(Text(frame,"url"))!=(string)input["expectedOrigin"])
                    throw new DeskError("ORIGIN_MISMATCH","Check the tab and expected origin.");
                bool write=op!="read" && op!="extract" && op!="resolveLinks" && !history;
                string expression="("+Script.Value+"\n)("+Json.Encode(input)+")";
                if (!(Inspect(session,frame,expression,op=="click",write) is Map result)) {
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
            if (op=="click" && args.TryGetValue("follow",out var follow) && Equals(follow,true) &&
                reply.TryGetValue("linkDispatched",out var link) && Equals(link,true))
                return Follow(args,tab,session,frame,pages);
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
