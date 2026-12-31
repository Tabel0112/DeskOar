using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("DeskOar 桌面助手 | Dot 设置")]
[assembly: AssemblyProduct("DeskOar Dot Setup")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace DotKit
{
    internal sealed class Setup : Form
    {
        readonly Color green = Color.FromArgb(20, 105, 94);
        readonly Label status;
        readonly TableLayoutPanel rows = new TableLayoutPanel {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Dock = DockStyle.Top, Padding = new Padding(22, 10, 22, 16)
        };

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Setup());
        }

        Setup()
        {
            Text = "DeskOar 桌面助手  ·  Dot 设置";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Color.White;
            ForeColor = Color.FromArgb(30, 46, 61);
            Font = new Font("Microsoft YaHei UI", 11);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScroll = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(660, 640);
            Controls.Add(rows);
            rows.SuspendLayout();
            Heading("1    在这台电脑安装桌面助手");
            Note("先保存工作，完全退出 ChatGPT、Codex 和旧控制台。");
            ActionButton("安装助手并打开控制台", Install, true);
            Note("如果是英文，先点控制台右上角的「简体中文」。勾选「仅开启 2 小时」，点「安装并启用」「升级并启用」或「启用」，再点「自检」。已启用可直接点「自检」。自检期间先别碰键鼠。");
            Heading("2    让 Dot 连接这台电脑");
            Note("重新打开 ChatGPT，进入 Dot 资料 → Computers，找到这台电脑，点 Allow，确认后点 Allow access。只授权自己信任的电脑和任务。");
            Heading("3    发一条消息试试");
            Note("点下面的按钮，回到 Dot 新对话，粘贴并发送。看回复能否读到版本和启用状态。");
            var actions = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            rows.Controls.Add(actions);
            ActionButton("复制测试消息", CopyPrompt, false, actions);
            ActionButton("移除助手", Remove, false, actions);
            status = Note("助手只安装在当前账户。连接结果以 Dot 实际回复为准。");
            status.ForeColor = green;
            Note("启用后可读取屏幕、操作键鼠。用完请点控制台的「立即暂停」，只关窗口不会暂停。");
            rows.ResumeLayout();
            Load += (s, e) => {
                var screen = Screen.FromControl(this).WorkingArea;
                Width = Math.Min(Width, screen.Width);
                Height = Math.Min(rows.PreferredSize.Height + Height - ClientSize.Height + 12, screen.Height);
                CenterToScreen();
            };
        }

        Label Note(string text)
        {
            var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(590, 0),
                Margin = new Padding(3, 4, 3, 4), UseMnemonic = false };
            rows.Controls.Add(label);
            return label;
        }

        void Heading(string text)
        {
            var label = Note(text);
            label.Font = new Font(Font.FontFamily, 14, FontStyle.Bold);
            label.Margin = new Padding(2, 11, 2, 3);
        }

        void ActionButton(string text, Action action, bool primary, Control container = null)
        {
            var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
                ForeColor = primary ? Color.White : green, BackColor = primary ? green : Color.White,
                Padding = new Padding(12, 4, 12, 4), Margin = new Padding(3, 6, 10, 6) };
            button.FlatAppearance.BorderColor = green;
            button.Click += (s, e) => {
                try { action(); }
                catch (Exception error) {
                    status.Text = "操作未完成。请检查提示后重试。";
                    MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            (container ?? rows).Controls.Add(button);
        }

        static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        void Install()
        {
            var skill = new Skill(Profile);
            bool opened = skill.InstallAndOpen(() => {
                string home = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (string.IsNullOrWhiteSpace(home)) home = Path.Combine(Profile, ".codex");
                return Panel.Open(Path.Combine(home, "config.toml"),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Path.GetTempPath(), path => Process.Start(new ProcessStartInfo(path) {
                        UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
                    }) ?? throw new IOException("控制台未启动。"));
            });
            status.Text = opened ? "助手已就位。请在控制台完成启用和自检。" :
                "助手已就位。已检测到新版，请从桌面打开现有的 DeskOar 控制台。";
            if (!opened) MessageBox.Show(this, status.Text, Text);
        }

        void CopyPrompt()
        {
            string text = new UTF8Encoding(false, true).GetString(Files.Resource("prompt.txt")).Trim();
            Clipboard.SetText(text);
            status.Text = "已复制。请在 Dot 新对话里按 Ctrl + V 粘贴，检查后发送。";
        }

        void Remove()
        {
            if (MessageBox.Show(this, "只移除当前账户的助手？控制台和权限会保留。要停用桌面控制，请在控制台点「立即暂停」。",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes) return;
            status.Text = new Skill(Profile).Remove() ? "已移除助手。请重启 ChatGPT。" : "当前账户没有安装这个助手。";
        }
    }
}
