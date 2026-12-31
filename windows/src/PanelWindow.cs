using System;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DeskOar
{
    internal sealed class PanelWindow : Form
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool SetProp(IntPtr hwnd,string name,IntPtr value);
        readonly Label status, registration, guidance;
        readonly TextBox message;
        readonly Button main, pause, remove, test, language, update;
        readonly CheckBox timed;
        readonly Timer timer = new Timer { Interval=1500 };
        static readonly Color ink=Color.FromArgb(16,36,58), accent=Color.FromArgb(8,120,104),
            coral=Color.FromArgb(183,60,49), muted=Color.FromArgb(65,85,103);
        bool installed, active, testing, upgrading, busy, checking, known, any, readable, checkedOnce;
        bool chinese;
        bool CanStart => ClientCheck.CanStart(known,readable,installed,upgrading,active,any);
        int revision;
        readonly PanelAccess access=new PanelAccess();

        string Local(string zh,string en) => chinese ? zh : en;
        string noticeZh="「立即暂停」会停止本机所有版本的桌面控制，已发出的操作无法撤销。";
        string noticeEn="Pause now stops desktop control across all local versions. Actions already sent cannot be undone.";
        void Notice(string zh,string en,bool error=false)
        {
            noticeZh=zh;
            noticeEn=en;
            message.ForeColor=error ? coral : muted;
            message.Text=Local(zh,en);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if(!SetProp(Handle,"MacDesk.Private",new IntPtr(1)))
                throw new InvalidOperationException(Local("控制台保护初始化失败。","Could not protect the control panel."));
        }

        static Label Line(float size,Color color,int gap,bool strong=false)
        {
            return new Label { Dock=DockStyle.Fill,AutoSize=true,ForeColor=color,UseMnemonic=false,
                Margin=new Padding(28,gap,28,0),TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font("Segoe UI",size,strong ? FontStyle.Bold : FontStyle.Regular) };
        }

        static TableLayoutPanel Row(params float[] widths)
        {
            var row=new TableLayoutPanel { Dock=DockStyle.Fill,Margin=Padding.Empty,AutoSize=true,
                ColumnCount=widths.Length,RowCount=1 };
            foreach (float width in widths) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,width));
            return row;
        }

        static Button ActionButton(Color background,Color foreground)
        {
            var b=new Button { AutoSize=true,Dock=DockStyle.Fill,Margin=new Padding(4,0,4,0),
                Padding=new Padding(0,8,0,8),FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false,
                BackColor=background,ForeColor=foreground,Cursor=Cursors.Hand,
                Font=new Font("Segoe UI",10,FontStyle.Bold) };
            b.FlatAppearance.BorderColor=background==Color.White ? Color.FromArgb(183,201,211) : background;
            return b;
        }

        public PanelWindow(bool startInChinese,string previousVersion)
        {
            chinese=startInChinese;
            SuspendLayout();
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            Font=new Font("Segoe UI",10);
            ClientSize=new Size(632,490);
            MinimumSize=new Size(590,405);
            StartPosition=FormStartPosition.CenterScreen;
            BackColor=Color.White;
            Icon=Icon.ExtractAssociatedIcon(Installation.Source);

            var layout=new TableLayoutPanel { Dock=DockStyle.Fill,AutoScroll=true,ColumnCount=1,RowCount=7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,72));
            for(int i=1;i<6;i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            Controls.Add(layout);

            var header=Row(26,32,22,20);
            header.AutoSize=false;
            header.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            header.BackColor=ink;
            header.Padding=new Padding(28,16,24,16);
            var title=Line(19,Color.White,0,true);
            title.Margin=Padding.Empty;
            title.Text="DeskOar";
            header.Controls.Add(title);
            var platform=Line(10,Color.FromArgb(158,232,217),0);
            platform.Margin=Padding.Empty;
            platform.Text="Windows   /   v"+Protocol.Version;
            header.Controls.Add(platform);
            update=ActionButton(ink,Color.White);
            update.AutoSize=false;
            update.Padding=Padding.Empty;
            update.FlatAppearance.BorderColor=Color.FromArgb(100,132,157);
            header.Controls.Add(update);
            language=ActionButton(ink,Color.White);
            language.AutoSize=false;
            language.Padding=Padding.Empty;
            language.FlatAppearance.BorderColor=Color.FromArgb(100,132,157);
            header.Controls.Add(language);
            layout.Controls.Add(header);

            status=Line(16,ink,20,true);
            registration=Line(10,muted,4);
            guidance=Line(10.5f,ink,19);
            layout.Controls.Add(status);
            layout.Controls.Add(registration);
            layout.Controls.Add(guidance);
            timed=new CheckBox {AutoSize=true,Margin=new Padding(30,16,28,0),ForeColor=ink};
            layout.Controls.Add(timed);

            var actions=Row(34,26,20,20);
            actions.Margin=new Padding(24,20,24,20);
            main=ActionButton(accent,Color.White);
            pause=ActionButton(coral,Color.White);
            test=ActionButton(Color.White,ink);
            remove=ActionButton(Color.White,ink);
            actions.Controls.AddRange(new Control[]{main,pause,test,remove});
            layout.Controls.Add(actions);

            var note=new Panel {Dock=DockStyle.Fill,BackColor=Color.FromArgb(240,246,248),
                Margin=Padding.Empty,Padding=new Padding(28,15,14,12),MinimumSize=new Size(0,90)};
            message=new TextBox { Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,WordWrap=true,
                ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=note.BackColor,
                ForeColor=muted,TabStop=false };
            note.Controls.Add(message);
            layout.Controls.Add(note);
            Translate();

            update.Click+=async (s,e)=>await UpdateRelease(null);
            language.Click+=(s,e)=>{ chinese=!chinese; Translate(); };
            pause.Click+=(s,e)=>PauseNow();
            main.Click+=async (s,e)=>await EnableOrRefresh();
            remove.Click+=(s,e)=>Remove();
            test.Click+=async (s,e)=>await SelfTest();
            timer.Tick+=async (s,e)=>await CheckInstallation();
            Shown+=async (s,e)=>{
                timer.Start();
                if (previousVersion==null) await CheckInstallation();
                else await UpdateRelease(previousVersion);
            };
            FormClosing+=(s,e)=>{
                if (busy && e.CloseReason==CloseReason.UserClosing) {
                    e.Cancel=true;
                    Notice("安装处理中，请稍后关闭。仍可点「立即暂停」。",
                        "Setup is in progress. Please wait before closing. You can still pause now.");
                }
            };
            FormClosed+=(s,e)=>timer.Dispose();
            ResumeLayout(true);
        }

        void Translate()
        {
            Text="DeskOar   ·   "+Local("Windows 控制面板","Windows control panel");
            update.Text=Local("一键更新","Update");
            language.Text=Local("English","简体中文");
            guidance.Text=Local("启用后，本机任务可读取窗口、截图并操作键鼠。请只授权可信任务。\n关闭面板不会暂停桌面控制。",
                "Local tasks can read windows, take screenshots and control your mouse and keyboard. Only allow trusted tasks. Closing this panel leaves access unchanged.");
            pause.Text=Local("立即暂停","Pause now");
            remove.Text=Local("卸载","Uninstall");
            message.AccessibleName=Local("操作提示","Activity");
            message.Text=Local(noticeZh,noticeEn);
            RefreshAccess();
        }

        // Never wait on registration, installation or a test before revoking permission.
        void PauseNow()
        {
            try {
                access.Pause();
                Notice("已暂停本机所有版本的桌面控制。已发出的操作无法撤销。",
                    "All local versions are paused. Actions already sent cannot be undone.");
            } catch(Exception e) {
                Notice(e.Message,"Pause unconfirmed. Quit ChatGPT and Codex, then try Pause now again.\r\n"+e.Message,true);
            }
            RefreshAccess();
        }

        void RefreshAccess()
        {
            try {
                any=LocalGate.AnyEnabled(out active,out var until);
                readable=true;
                if (active && installed && !busy) timed.Checked=until!=DateTime.MaxValue;
                status.Text=!any ? Local("桌面控制已暂停","Desktop control is paused") :
                    !active ? Local("旧版桌面控制已启用","An older version is active") :
                    busy ? Local("正在核对本机授权…","Verifying desktop access…") :
                    until==DateTime.MaxValue ? Local("桌面控制已启用","Desktop control is on") :
                    Local("桌面控制已启用，截止至 ","Desktop control is on until ")+until.ToLocalTime().ToString("MM/dd HH:mm",CultureInfo.InvariantCulture);
                status.ForeColor=any ? accent : ink;
            } catch {
                readable=active=any=false;
                status.Text=Local("无法确认授权，请立即暂停","Access unknown. Select Pause now.");
                status.ForeColor=coral;
            }
            bool blocked=busy || testing;
            bool pauseFirst=any && !installed && !upgrading;
            registration.Text=busy ? Local("正在处理 DeskOar 配置…","Setting up DeskOar for Codex…") :
                !checkedOnce ? Local("正在检查 Codex 配置…","Checking Codex settings…") :
                !known ? Local("无法读取配置，仍可立即暂停。","Unable to check settings. Pause now is still available.") :
                upgrading ? Local("升级会安装 Dot 技能并暂停旧连接。",
                    "Upgrading installs the Dot skill and pauses older connections.") :
                installed ? Local("已配置 Codex。启用后可自检本机程序和 Dot 技能。","Configured for Codex. Enable to test DeskOar and the Dot skill.") :
                pauseFirst ? Local("请先暂停旧版，再安装此版本。","Pause the older version before installing.") :
                Local("将为当前用户配置 Codex 并安装 Dot 技能。","Setup configures Codex and installs the Dot skill for this user.");
            main.Text=busy ? Local("处理中…","Working…") : !checkedOnce ? Local("检查中…","Checking…") :
                !known ? Local("重新检查","Check again") : upgrading ? Local("升级并启用","Upgrade and enable") :
                pauseFirst ? Local("请先暂停","Pause first") : !installed ? Local("安装并启用","Install and enable") :
                active ? Local("已启用","Enabled") : Local("启用","Enable");
            main.Enabled=!blocked && (!known ? checkedOnce && !checking : CanStart);
            main.BackColor=main.FlatAppearance.BorderColor=main.Enabled ? accent : Color.FromArgb(224,235,237);
            bool current=installed && active;
            timed.Enabled=!blocked && !current;
            timed.Text=Local("仅开启 2 小时（不勾选则持续到手动暂停）","Limit access to 2 hours. Otherwise it stays on until paused.");
            test.Text=testing ? Local("自检中…","Testing…") : Local("自检","Self-test");
            test.Enabled=!blocked && known && current;
            remove.Enabled=!blocked && known && installed;
            update.Enabled=!blocked && known && installed && readable;
        }

        async Task CheckInstallation()
        {
            RefreshAccess();
            if (checking || busy) return;
            checking=true;
            int check=revision;
            try {
                var state=await Task.Run(()=>{
                    bool upgrade=Installation.CanUpgrade;
                    return new {upgrade,registered=!upgrade && Installation.Installed};
                });
                if (IsDisposed || busy || check!=revision) return;
                upgrading=state.upgrade;
                installed=state.registered;
                known=true;
            } catch {
                if (IsDisposed || busy || check!=revision) return;
                known=installed=upgrading=false;
            } finally {
                checking=false;
                checkedOnce=true;
                if (!IsDisposed) RefreshAccess();
            }
        }

        // Download only on a local button click. The new panel takes over
        // after the old one releases its mutex. Neither path grants access.
        async Task UpdateRelease(string previousVersion)
        {
            if (busy || testing) return;
            busy=true;
            revision++;
            RefreshAccess();
            try {
                if (previousVersion==null) {
                    Notice("正在从 GitHub 检查并验证新版。安装更新会暂停桌面控制。",
                        "Checking GitHub for a verified update. Installing it will pause desktop control.");
                    bool zh=chinese;
                    using (var next=await Task.Run(()=>ReleaseUpdate.Start(Paths.Home,Protocol.Version,zh,()=>Installation.Installed))) {
                        if (IsDisposed) return;
                        if (next!=null) {
                            busy=false;
                            Close();
                            return;
                        }
                    }
                    Notice("未发现更新。","No newer release available.");
                } else {
                    Notice("正在更新，仍可立即暂停。","Updating DeskOar. You can still pause now.");
                    string result=await Task.Run(()=>Installation.FinishUpdate(previousVersion));
                    if (IsDisposed) return;
                    string version="v"+Protocol.Version;
                    bool link=result.Contains("快捷方式");
                    Notice("已更新至 "+version+"。桌面控制已暂停。需要时请启用并重启客户端。"+
                        (link ? "快捷方式未更新，请使用新版安装包。":""),
                        "Updated to "+version+". Desktop control is paused. Enable when ready and restart your client."+
                        (link ? " Shortcut unchanged. Reopen the new installer.":""));
                }
            } catch(Exception error) {
                if (!IsDisposed) {
                    if (previousVersion==null)
                        Notice("无法检查、验证或启动新版。请重试或从 GitHub Releases 手动更新。",
                            "Could not check, verify or start the update. Retry or use the installer from GitHub Releases.",true);
                    else Notice("更新未完成，请核对授权和配置。"+error.Message,
                        "Update incomplete. Check access and settings, then reopen the installer. "+error.Message,true);
                }
            } finally {
                busy=false;
                if (!IsDisposed) await CheckInstallation();
            }
        }

        async Task EnableOrRefresh()
        {
            if (busy || testing) return;
            if (!known) { await CheckInstallation(); return; }
            if (!CanStart) return;
            int generation=access.Generation;
            bool upgrade=upgrading, registered=installed, limit=timed.Checked;
            busy=true;
            revision++;
            RefreshAccess();
            Notice("正在准备本机服务，仍可立即暂停。","Preparing the local service. You can still pause now.");
            try {
                string result=await Task.Run(()=>ClientCheck.Prepare(upgrade,registered));
                if (IsDisposed || generation!=access.Generation) return;
                Notice("正在验证本机服务，仍可立即暂停。","Verifying the local service. You can still pause now.");
                bool verified=await access.EnableVerified(generation,limit,()=>Task.Run(ClientCheck.Verify));
                if (verified && !IsDisposed && generation==access.Generation) {
                    bool link=result.Contains("快捷方式");
                    Notice("本机检查通过。请重启 ChatGPT 或 Codex。使用 Dot 时，在 Devices 或 Computers 中连接此电脑，再发「用 DeskOar 只查状态」。"+
                        (link ? " 快捷方式不可用，请用安装包打开控制台。":""),
                        "Local checks passed. Restart ChatGPT or Codex. For Dot, connect this PC under Devices or Computers, then ask “Use DeskOar to check status only.”"+
                        (link ? " Shortcut unavailable. Reopen this installer.":""));
                }
            } catch(Exception e) {
                if (!IsDisposed && generation==access.Generation)
                    Notice(e.Message,"Setup failed. Check access above. Quit ChatGPT and Codex before retrying.\r\n"+e.Message,true);
            } finally {
                busy=false;
                known=installed=upgrading=false;
                if (!IsDisposed) await CheckInstallation();
            }
        }

        void Remove()
        {
            if(MessageBox.Show(this,Local("请先完全退出 ChatGPT 和 Codex。要暂停桌面控制并移除本机 DeskOar、配置和未改动的 Dot 技能吗？",
                "Quit ChatGPT and Codex first. Pause desktop control and remove DeskOar, its Codex settings and the unmodified Dot skill?"),
                Local("卸载 DeskOar","Uninstall DeskOar"),MessageBoxButtons.OKCancel,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
            try {
                var result=Installation.Remove();
                MessageBox.Show(this,Local(result,"DeskOar removed. Restart ChatGPT."+
                    (result.Contains("快捷方式") ? " Desktop shortcut unchanged.":"")+
                    (result.Contains("Dot") ? " Check the remaining deskoar-dot skill files.":"")),"DeskOar");
                Close();
            } catch(Exception e) {
                Notice(e.Message,"Removal failed. Quit ChatGPT and Codex and try again.\r\n"+e.Message,true);
                RefreshAccess();
            }
        }
        async Task SelfTest()
        {
            if(testing || busy || !active) return;
            int generation=access.Generation;
            try {
                testing=true;
                RefreshAccess();
                Notice("正在检查本机服务和搜索功能，请勿切换窗口。","Checking the local service and test window. Please keep the test in focus.");
                string title="DeskOar "+Guid.NewGuid().ToString("N").Substring(0,8);
                // Keep the fixture separate from the private panel and its owned dialogs.
                using (var fixture=new Form {Text=title,AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,
                    StartPosition=FormStartPosition.CenterScreen, ClientSize=new Size(400,126),ShowInTaskbar=false}) {
                    var group=new GroupBox {Text=Local("本地搜索自检","Local search test"),Left=16,Top=40,Width=368,Height=70};
                    string fieldLabel=Local("搜索框","Search box");
                    var box=new TextBox {AccessibleName=fieldLabel,Left=12,Top=29,Width=252};
                    var search=new Button {AccessibleName=Local("搜索","Search"),Text=Local("搜索","Search"),Left=276,Top=24,Width=80,Height=32};
                    int clicks=0;
                    var submitted=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    search.Click+=(s,e)=>{ clicks++; submitted.TrySetResult(box.Text); };
                    group.Controls.Add(box);
                    group.Controls.Add(search);
                    fixture.Controls.Add(group);
                    fixture.Controls.Add(new Label {Text=Local("仅在此窗口测试，不访问网站。请勿输入或点击。","Local test only. Please do not type or click."),Left=16,Top=14,Width=368});
                    fixture.Show();
                    fixture.Activate();
                    box.Focus();
                    await Task.Delay(450);
                    if (IsDisposed || generation!=access.Generation) return;
                    if (fixture.IsDisposed || box.Text!="" || clicks!=0) throw new IOException("自检窗口已关闭或被修改。");
                    int pid=Process.GetCurrentProcess().Id;
                    await Task.Run(()=>Probe.Check(pid,title,fieldLabel));
                    if (IsDisposed || generation!=access.Generation) return;
                    // InvokePattern may return before WinForms handles the click. Wait
                    // for that event without blocking the UI thread or submitting again.
                    if (await Task.WhenAny(submitted.Task,Task.Delay(2000))==submitted.Task)
                        await Task.Delay(100); // Allow queued duplicate clicks to surface.
                    if (IsDisposed || generation!=access.Generation) return;
                    if (fixture.IsDisposed) throw new IOException("自检窗口已关闭。");
                    if (clicks!=1) throw new IOException("搜索按钮应触发 1 次，实际触发 "+clicks+" 次。");
                    if (await submitted.Task!=Probe.Sample || box.Text!=Probe.Sample)
                        throw new IOException("搜索按钮收到的中文或搜索框内容与测试文字不符。");
                    Notice("自检通过。已核对 Dot 技能文件、MCP 和 CLI 的 "+Probe.ToolCount+" 个工具、中文读回和单次搜索。Dot 连接需在 ChatGPT 中确认。",
                        "Self-test passed. Verified the Dot skill file, "+Probe.ToolCount+" MCP and CLI tools, Chinese text and one search. Check the Dot connection in ChatGPT.");
                }
            } catch(Exception e) {
                if (IsDisposed || generation!=access.Generation) return;
                Notice("自检未通过。"+e.Message,
                    "Self-test failed. Check access, then retry without switching windows.\r\n"+e.Message,true);
            } finally {
                testing=false;
                if(!IsDisposed) RefreshAccess();
            }
        }
    }
}
