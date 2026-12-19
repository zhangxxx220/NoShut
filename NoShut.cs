// NoShut · 锁机（单文件 WinForms，.NET Framework 4.8 / C# 5 语法）
// 锁定后：整屏遮罩 + 键盘鼠标全部吞掉（只放过解锁快捷键）+ 可关屏 + 阻止休眠
//         以管理员身份运行时额外禁用电源键、隐藏开始菜单里的关机项
// 解锁：按配置的快捷键（默认 Ctrl+Alt+Shift+L），或运行 NoShut.exe --unlock
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace NoShut
{
    // ---------------- 配置 ----------------
    internal static class Cfg
    {
        public static string Hotkey = "Ctrl+Alt+Shift+L";
        public static bool BlockPowerButton = true;
        public static bool HideShutdownMenu = true;
        public static bool TurnOffDisplay = true;
        public static int TurnOffDisplayAfter = 20;   // 秒，0 = 不关
        public static int AutoUnlockMinutes = 0;      // 分钟，0 = 不自动解锁

        public static string AppDir
        {
            get { return Path.GetDirectoryName(Application.ExecutablePath); }
        }
        public static string CfgFile { get { return Path.Combine(AppDir, "config.ini"); } }

        public static void Load()
        {
            try
            {
                if (!File.Exists(CfgFile)) return;
                foreach (string line in File.ReadAllLines(CfgFile, Encoding.UTF8))
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#") || s.StartsWith(";")) continue;
                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = s.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = s.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "hotkey": Hotkey = v; break;
                        case "blockpowerbutton": BlockPowerButton = B(v); break;
                        case "hideshutdownmenu": HideShutdownMenu = B(v); break;
                        case "turnoffdisplay": TurnOffDisplay = B(v); break;
                        case "turnoffdisplayafter": TurnOffDisplayAfter = I(v, 20); break;
                        case "autounlockminutes": AutoUnlockMinutes = I(v, 0); break;
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# NoShut 配置文件，改完重开程序生效");
                sb.AppendLine("# 快捷键写法：Ctrl+Alt+Shift+L / Ctrl+Alt+F12 / Win+Alt+K");
                sb.AppendLine("hotkey=" + Hotkey);
                sb.AppendLine("blockPowerButton=" + (BlockPowerButton ? "1" : "0"));
                sb.AppendLine("hideShutdownMenu=" + (HideShutdownMenu ? "1" : "0"));
                sb.AppendLine("turnOffDisplay=" + (TurnOffDisplay ? "1" : "0"));
                sb.AppendLine("turnOffDisplayAfter=" + TurnOffDisplayAfter);
                sb.AppendLine("autoUnlockMinutes=" + AutoUnlockMinutes);
                File.WriteAllText(CfgFile, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        static bool B(string v)
        {
            v = v.ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }
        static int I(string v, int def)
        {
            int r;
            return int.TryParse(v, out r) ? r : def;
        }
    }

    // ---------------- 快捷键 ----------------
    internal sealed class HotkeyDef
    {
        public bool Ctrl, Alt, Shift, Win;
        public Keys Key = Keys.L;

        public static HotkeyDef Parse(string s)
        {
            HotkeyDef h = new HotkeyDef();
            if (string.IsNullOrWhiteSpace(s)) return h;
            string[] parts = s.Split('+');
            foreach (string raw in parts)
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                string u = p.ToUpperInvariant();
                if (u == "CTRL" || u == "CONTROL") h.Ctrl = true;
                else if (u == "ALT") h.Alt = true;
                else if (u == "SHIFT") h.Shift = true;
                else if (u == "WIN" || u == "META") h.Win = true;
                else
                {
                    Keys k;
                    if (Enum.TryParse<Keys>(p, true, out k)) h.Key = k;
                }
            }
            return h;
        }

        public override string ToString()
        {
            List<string> p = new List<string>();
            if (Ctrl) p.Add("Ctrl");
            if (Alt) p.Add("Alt");
            if (Shift) p.Add("Shift");
            if (Win) p.Add("Win");
            p.Add(Key.ToString());
            return string.Join("+", p.ToArray());
        }
    }

    // ---------------- 系统操作 ----------------
    internal static class Sys
    {
        const string SUB_BUTTONS = "4f971e89-eebd-4455-a8de-9e59040e7347";
        const string SUB_SLEEP = "238c9fa8-0aad-41ed-83f4-97be242c8f20";

        public static bool IsAdmin
        {
            get
            {
                try
                {
                    WindowsIdentity id = WindowsIdentity.GetCurrent();
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch { return false; }
            }
        }

        public static string Run(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                    return o;
                }
            }
            catch (Exception ex) { return "ERR " + ex.Message; }
        }

        // 锁定时的电源策略：电源键=不操作、合盖=不操作、不休眠
        // 说明：改的是「当前用户当前电源方案」，多数机器普通权限即可写入，失败也不影响锁定
        public static void ApplyPowerPolicy(bool lockMode)
        {
            if (lockMode)
            {
                if (Cfg.BlockPowerButton)
                {
                    Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " PBUTTONACTION 0");
                    Run("powercfg", "/setdcvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " PBUTTONACTION 0");
                    Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " LIDACTION 0");
                    Run("powercfg", "/setdcvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " LIDACTION 0");
                }
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_SLEEP + " STANDBYIDLE 0");
                Run("powercfg", "/setdcvalueindex SCHEME_CURRENT " + SUB_SLEEP + " STANDBYIDLE 0");
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_SLEEP + " HIBERNATEIDLE 0");
                Run("powercfg", "/setdcvalueindex SCHEME_CURRENT " + SUB_SLEEP + " HIBERNATEIDLE 0");
                Run("powercfg", "/setactive SCHEME_CURRENT");
            }
            else
            {
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " PBUTTONACTION 3");
                Run("powercfg", "/setdcvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " PBUTTONACTION 3");
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " LIDACTION 1");
                Run("powercfg", "/setdcvalueindex SCHEME_CURRENT " + SUB_BUTTONS + " LIDACTION 1");
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_SLEEP + " STANDBYIDLE 1800");
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT " + SUB_SLEEP + " HIBERNATEIDLE 0");
                Run("powercfg", "/setactive SCHEME_CURRENT");
            }
        }

        // 隐藏开始菜单的「关机 / 重启 / 睡眠」
        // Win10/11 把 Policies 键设成普通用户不可写，所以这条基本要管理员权限
        public static void ShutdownMenu(bool hide)
        {
            WriteNoClose(Registry.CurrentUser, hide);
            if (IsAdmin) WriteNoClose(Registry.LocalMachine, hide);
        }

        static void WriteNoClose(RegistryKey root, bool hide)
        {
            try
            {
                using (RegistryKey k = root.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
                {
                    if (k == null) return;
                    if (hide) k.SetValue("NoClose", 1, RegistryValueKind.DWord);
                    else k.DeleteValue("NoClose", false);
                }
            }
            catch { }
        }

        public const uint ES_CONTINUOUS = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED = 0x00000001;

        [DllImport("kernel32.dll")]
        public static extern uint SetThreadExecutionState(uint flags);

        public const int WM_SYSCOMMAND = 0x0112;
        public const int SC_MONITORPOWER = 0xF170;
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        public static void Monitor(bool on)
        {
            try { SendMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, on ? -1 : 2); }
            catch { }
        }
    }

    // ---------------- 键鼠钩子 ----------------
    internal static class Hook
    {
        const int WH_KEYBOARD_LL = 13;
        const int WH_MOUSE_LL = 14;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

        delegate IntPtr LLProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public int vkCode; public int scanCode; public int flags; public int time; public IntPtr dwExtraInfo; }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, LLProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vk);

        static IntPtr kb = IntPtr.Zero, ms = IntPtr.Zero;
        static LLProc kbProc, msProc;

        public static bool Active;
        public static HotkeyDef Combo = new HotkeyDef();
        public static Action OnUnlock;

        public static bool Install()
        {
            if (Active) return true;
            kbProc = KbCallback;
            msProc = MsCallback;
            kb = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, GetModuleHandle(null), 0);
            ms = SetWindowsHookEx(WH_MOUSE_LL, msProc, GetModuleHandle(null), 0);
            Active = kb != IntPtr.Zero;
            return Active;
        }

        public static void Uninstall()
        {
            if (kb != IntPtr.Zero) { UnhookWindowsHookEx(kb); kb = IntPtr.Zero; }
            if (ms != IntPtr.Zero) { UnhookWindowsHookEx(ms); ms = IntPtr.Zero; }
            Active = false;
        }

        static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        static bool ComboHeld(int vkCode)
        {
            HotkeyDef c = Combo;
            bool ctrl = Down(0x11) || Down(0xA2) || Down(0xA3);
            bool alt = Down(0x12) || Down(0xA4) || Down(0xA5);
            bool shift = Down(0x10) || Down(0xA0) || Down(0xA1);
            bool win = Down(0x5B) || Down(0x5C);
            if (c.Ctrl != ctrl || c.Alt != alt || c.Shift != shift || c.Win != win) return false;
            return vkCode == (int)c.Key;
        }

        static IntPtr KbCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Active)
            {
                int msg = wParam.ToInt32();
                KBDLLHOOKSTRUCT d = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    if (ComboHeld(d.vkCode))
                    {
                        Action a = OnUnlock;
                        if (a != null) a();
                        return (IntPtr)1;
                    }
                }
                return (IntPtr)1;   // 其余按键全部吞掉
            }
            return CallNextHookEx(kb, nCode, wParam, lParam);
        }

        static IntPtr MsCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Active) return (IntPtr)1;   // 鼠标点击全吞
            return CallNextHookEx(ms, nCode, wParam, lParam);
        }
    }

    // ---------------- 锁屏遮罩 ----------------
    internal sealed class LockOverlay : Form
    {
        readonly string hint;
        readonly Timer clock = new Timer();

        [DllImport("user32.dll")]
        static extern bool ClipCursor(ref RECT r);
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int L, T, R, B; }

        public LockOverlay(Rectangle bounds, string hint)
        {
            this.hint = hint;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            clock.Interval = 1000;
            clock.Tick += delegate { Invalidate(); };
            clock.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080;  // WS_EX_TOOLWINDOW：不出现在 Alt+Tab
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RECT r = new RECT();
            r.L = Bounds.X; r.T = Bounds.Y; r.R = Bounds.X + 1; r.B = Bounds.Y + 1;
            ClipCursor(ref r);
            Activate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0010) return;              // WM_CLOSE 直接忽略
            if (m.Msg == 0x0011) { m.Result = IntPtr.Zero; return; } // WM_QUERYENDSESSION：拒绝关机/重启
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle full = ClientRectangle;

            using (LinearGradientBrush bg = new LinearGradientBrush(full,
                Color.FromArgb(9, 12, 20), Color.FromArgb(2, 4, 8), 90f))
                g.FillRectangle(bg, full);

            // 顶部一层冷色光晕
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(full.Width / 2 - full.Width / 3, -full.Height / 3, full.Width * 2 / 3, full.Height * 2 / 3);
                using (PathGradientBrush pb = new PathGradientBrush(gp))
                {
                    pb.CenterColor = Color.FromArgb(46, 88, 160);
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, 0, 0, 0) };
                    g.FillPath(pb, gp);
                }
            }

            // 玻璃卡片
            int cw = 520, ch = 260;
            Rectangle card = new Rectangle((full.Width - cw) / 2, (full.Height - ch) / 2, cw, ch);
            using (GraphicsPath gp = Round(card, 28))
            {
                using (LinearGradientBrush lb = new LinearGradientBrush(card,
                    Color.FromArgb(46, 255, 255, 255), Color.FromArgb(16, 255, 255, 255), 90f))
                    g.FillPath(lb, gp);
                using (Pen pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1.4f))
                    g.DrawPath(pen, gp);
            }

            using (Font f1 = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold))
            using (Font f2 = new Font("Consolas", 42f, FontStyle.Bold))
            using (Font f3 = new Font("Microsoft YaHei UI", 10.5f))
            using (SolidBrush w = new SolidBrush(Color.FromArgb(238, 245, 255)))
            using (SolidBrush g1 = new SolidBrush(Color.FromArgb(160, 190, 220)))
            {
                string title = "本机已锁定";
                SizeF ts = g.MeasureString(title, f1);
                g.DrawString(title, f1, w, card.X + (card.Width - ts.Width) / 2, card.Y + 34);

                string t = DateTime.Now.ToString("HH:mm:ss");
                SizeF s2 = g.MeasureString(t, f2);
                g.DrawString(t, f2, w, card.X + (card.Width - s2.Width) / 2, card.Y + 72);

                string l1 = "解锁请按：" + hint;
                SizeF s3 = g.MeasureString(l1, f3);
                g.DrawString(l1, f3, w, card.X + (card.Width - s3.Width) / 2, card.Y + 168);

                string l2 = "NoShut · 后台仍在运行，别慌";
                SizeF s4 = g.MeasureString(l2, f3);
                g.DrawString(l2, f3, g1, card.X + (card.Width - s4.Width) / 2, card.Y + 200);
            }
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ---------------- 托盘 + 状态机 ----------------
    internal sealed class TrayApp : ApplicationContext
    {
        readonly NotifyIcon icon;
        readonly List<LockOverlay> overlays = new List<LockOverlay>();
        readonly Timer displayTimer = new Timer();
        readonly Timer awakeTimer = new Timer();
        readonly Timer autoUnlockTimer = new Timer();
        readonly Timer cmdTimer = new Timer();
        bool locked;

        public static string CmdFile
        {
            get { return Path.Combine(Path.GetTempPath(), "noshut.cmd"); }
        }

        public TrayApp(bool startLocked)
        {
            Cfg.Load();
            HotkeyDef combo = HotkeyDef.Parse(Cfg.Hotkey);
            Hook.Combo = combo;
            Hook.OnUnlock = delegate { Unlock(true); };

            icon = new NotifyIcon();
            icon.Icon = SystemIcons.Shield;
            icon.Text = "NoShut 锁机";
            icon.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("锁定", null, delegate { Lock(); });
            menu.Items.Add("解锁", null, delegate { Unlock(true); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("设置…", null, delegate { OpenSettings(); });
            menu.Items.Add("退出", null, delegate { Unlock(false); icon.Visible = false; ExitThread(); });
            icon.ContextMenuStrip = menu;
            icon.DoubleClick += delegate { OpenSettings(); };

            displayTimer.Tick += delegate { displayTimer.Stop(); Sys.Monitor(false); };
            awakeTimer.Interval = 30000;
            awakeTimer.Tick += delegate { if (locked) Sys.SetThreadExecutionState(Sys.ES_CONTINUOUS | Sys.ES_SYSTEM_REQUIRED); };
            awakeTimer.Start();

            autoUnlockTimer.Tick += delegate { autoUnlockTimer.Stop(); Unlock(true); };

            cmdTimer.Interval = 700;
            cmdTimer.Tick += delegate { PollCommand(); };
            cmdTimer.Start();

            if (startLocked) Lock();
        }

        // 用命令行/外部脚本控制同一实例
        void PollCommand()
        {
            try
            {
                if (!File.Exists(CmdFile)) return;
                string cmd = File.ReadAllText(CmdFile).Trim().ToLowerInvariant();
                File.Delete(CmdFile);
                if (cmd == "lock") Lock();
                else if (cmd == "unlock") Unlock(true);
                else if (cmd == "exit") { Unlock(false); icon.Visible = false; ExitThread(); }
            }
            catch { }
        }

        public void Lock()
        {
            if (locked) return;
            locked = true;
            Sys.ApplyPowerPolicy(true);
            if (Cfg.HideShutdownMenu) Sys.ShutdownMenu(true);
            Hook.Install();
            Sys.SetThreadExecutionState(Sys.ES_CONTINUOUS | Sys.ES_SYSTEM_REQUIRED);

            foreach (Screen s in Screen.AllScreens)
            {
                LockOverlay o = new LockOverlay(s.Bounds, Cfg.Hotkey);
                overlays.Add(o);
                o.Show();
            }
            overlays[0].Activate();

            if (Cfg.TurnOffDisplay && Cfg.TurnOffDisplayAfter > 0)
            {
                displayTimer.Interval = Math.Max(3, Cfg.TurnOffDisplayAfter) * 1000;
                displayTimer.Start();
            }
            if (Cfg.AutoUnlockMinutes > 0)
            {
                autoUnlockTimer.Interval = Cfg.AutoUnlockMinutes * 60000;
                autoUnlockTimer.Start();
            }
            icon.Text = "NoShut 锁机 · 已锁定";
        }

        public void Unlock(bool wake)
        {
            if (!locked) return;
            locked = false;
            displayTimer.Stop();
            autoUnlockTimer.Stop();
            Hook.Uninstall();
            RECTreset();
            foreach (LockOverlay o in overlays) { try { o.Close(); o.Dispose(); } catch { } }
            overlays.Clear();
            Sys.ApplyPowerPolicy(false);
            Sys.ShutdownMenu(false);
            Sys.SetThreadExecutionState(Sys.ES_CONTINUOUS);
            if (wake) Sys.Monitor(true);
            icon.Text = "NoShut 锁机";
        }

        [DllImport("user32.dll")]
        static extern bool ClipCursor(IntPtr r);
        static void RECTreset() { try { ClipCursor(IntPtr.Zero); } catch { } }

        void OpenSettings()
        {
            if (locked) return;
            using (SettingsForm f = new SettingsForm())
            {
                f.ShowDialog();
                Hook.Combo = HotkeyDef.Parse(Cfg.Hotkey);
            }
        }
    }

    // ---------------- 设置窗口 ----------------
    internal sealed class SettingsForm : Form
    {
        readonly TextBox hk = new TextBox();
        readonly CheckBox pwr = new CheckBox();
        readonly CheckBox hide = new CheckBox();
        readonly CheckBox disp = new CheckBox();
        readonly NumericUpDown after = new NumericUpDown();
        readonly NumericUpDown auto = new NumericUpDown();
        Keys captured = Keys.None;

        public SettingsForm()
        {
            Text = "NoShut 设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(430, 300);
            BackColor = Color.FromArgb(18, 22, 30);
            ForeColor = Color.FromArgb(230, 238, 250);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            Label l1 = new Label(); l1.Text = "解锁快捷键（点进输入框后按下组合键）"; l1.SetBounds(20, 18, 380, 22);
            hk.SetBounds(20, 44, 380, 26);
            hk.ReadOnly = true;
            hk.Text = Cfg.Hotkey;
            hk.BackColor = Color.FromArgb(30, 36, 48);
            hk.ForeColor = Color.FromArgb(240, 245, 255);
            hk.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.Menu || e.KeyCode == Keys.ShiftKey) return;
                List<string> p = new List<string>();
                if (e.Control) p.Add("Ctrl");
                if (e.Alt) p.Add("Alt");
                if (e.Shift) p.Add("Shift");
                p.Add(e.KeyCode.ToString());
                captured = e.KeyCode;
                hk.Text = string.Join("+", p.ToArray());
                e.SuppressKeyPress = true;
            };

            pwr.Text = "禁用电源键 / 合盖休眠"; pwr.SetBounds(20, 84, 380, 24);
            pwr.Checked = Cfg.BlockPowerButton;
            hide.Text = "隐藏开始菜单的关机 / 重启（需管理员）"; hide.SetBounds(20, 110, 380, 24);
            hide.Checked = Cfg.HideShutdownMenu;
            disp.Text = "锁定后关闭显示器（后台继续跑）"; disp.SetBounds(20, 136, 380, 24);
            disp.Checked = Cfg.TurnOffDisplay;

            Label l2 = new Label(); l2.Text = "关屏延迟（秒）"; l2.SetBounds(20, 168, 120, 22);
            after.SetBounds(150, 166, 80, 24); after.Minimum = 0; after.Maximum = 3600; after.Value = Cfg.TurnOffDisplayAfter;
            Label l3 = new Label(); l3.Text = "自动解锁（分钟，0=不自动）"; l3.SetBounds(20, 200, 200, 22);
            auto.SetBounds(230, 198, 80, 24); auto.Minimum = 0; auto.Maximum = 10080; auto.Value = Cfg.AutoUnlockMinutes;

            Button ok = new Button(); ok.Text = "保存"; ok.SetBounds(230, 244, 80, 30);
            ok.Click += delegate
            {
                Cfg.Hotkey = hk.Text;
                Cfg.BlockPowerButton = pwr.Checked;
                Cfg.HideShutdownMenu = hide.Checked;
                Cfg.TurnOffDisplay = disp.Checked;
                Cfg.TurnOffDisplayAfter = (int)after.Value;
                Cfg.AutoUnlockMinutes = (int)auto.Value;
                Cfg.Save();
                DialogResult = DialogResult.OK;
                Close();
            };
            Button cancel = new Button(); cancel.Text = "取消"; cancel.SetBounds(320, 244, 80, 30);
            cancel.Click += delegate { Close(); };

            Controls.AddRange(new Control[] { l1, hk, pwr, hide, disp, l2, after, l3, auto, ok, cancel });
        }
    }

    // ---------------- 入口 ----------------
    internal static class Program
    {
        static Mutex mutex;

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { SetProcessDPIAware(); } catch { }

            bool doUnlock = Has(args, "--unlock");
            bool doLock = Has(args, "--lock");
            bool test = Has(args, "--selftest");

            bool created;
            mutex = new Mutex(true, "Global\\NoShutLock", out created);

            if (doUnlock || doLock)
            {
                // 已有实例在跑 → 写命令文件转交
                if (!created)
                {
                    try { File.WriteAllText(TrayApp.CmdFile, doUnlock ? "unlock" : "lock"); } catch { }
                    return;
                }
                if (doUnlock)
                {
                    // 没有实例：直接恢复系统状态（应急解锁）
                    Sys.ApplyPowerPolicy(false);
                    Sys.ShutdownMenu(false);
                    Sys.Monitor(true);
                    Sys.SetThreadExecutionState(Sys.ES_CONTINUOUS);
                    return;
                }
                Application.Run(new TrayApp(true));
                return;
            }

            if (test)
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("admin=" + Sys.IsAdmin);
                sb.AppendLine("cfg=" + Cfg.CfgFile);
                sb.AppendLine("hotkey=" + Cfg.Hotkey + " parsed=" + HotkeyDef.Parse(Cfg.Hotkey));
                sb.AppendLine("hookInstall=" + Hook.Install());
                Hook.Uninstall();
                sb.AppendLine("screens=" + Screen.AllScreens.Length);
                sb.AppendLine("singleton=" + created);
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "noshut-selftest.log"), sb.ToString(), Encoding.UTF8);
                return;
            }

            if (!created)
            {
                // 已有一个实例，打开设置
                return;
            }
            Application.Run(new TrayApp(false));
        }

        static bool Has(string[] a, string flag)
        {
            foreach (string s in a) if (string.Equals(s, flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
