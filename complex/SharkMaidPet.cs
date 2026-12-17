using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// 鲨鱼女仆桌宠：静默式行为提醒（喝水 / 站起来活动 / 自定义）
// 平时完全隐藏（只有托盘图标），到点从屏幕右侧走出来说话；右键她使用功能（打卡/推迟/设置）。
// 每个行为可设每次量、单位、每日目标，菜单里能看到今日总量。分层窗口逐像素透明，低内存。
static class Program
{
    [STAThread]
    static void Main()
    {
        bool created;
        using (Mutex m = new Mutex(true, "SharkMaidPetSingleInstance", out created))
        {
            if (!created) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PetForm());
        }
    }
}

class Behavior
{
    public string Name;
    public int IntervalMin;
    public string RemindText;
    public string DoneText;
    public string ButtonText;
    public string Action;      // drink / circle / none
    public int Amount;         // 每次数值（如 250）
    public string Unit;        // 单位（如 ml / 分钟）
    public int Goal;           // 每日目标（如 2000），0 = 不设目标
    public DateTime NextDue;
    // 今日统计
    public string StatDate = "";
    public int TodayTotal = 0;
    public int TodayCount = 0;
}

class PetForm : Form
{
    List<Behavior> behaviors = new List<Behavior>();
    DateTime pauseUntil = DateTime.MinValue;
    bool sessionLocked = false;
    DateTime pomodoroEnd = DateTime.MinValue;   // 番茄钟结束时间，MinValue=未在专注
    int pomodoroToday = 0;
    string pomodoroDate = "";
    int idleThresholdMin = 10;                  // 键鼠空闲超过这么久视为离开，0=关闭
    string skinName = "";                       // ""=默认皮肤
    bool schedLunch = false, schedOffWork = false, schedSleep = false;
    int schedLunchH = 12, schedLunchM = 0;
    int schedOffH = 18, schedOffM = 0;
    int schedSleepH = 23, schedSleepM = 0;
    string lastSchedFired = "";                 // 已触发的作息点标记，防重复
    int cycleMode = 0;                          // 0=健康周期 1=番茄模式
    DateTime cycleStart = DateTime.MinValue;
    int cyclePhase = 0;
    int cycleEyeMin = 20, cycleSipMin = 40, cycleBigMin = 60;                         // 0=20分眼睛 1=40分小口 2=60分大休息
    bool bigBreak = false;                      // 正在大休息等待一键打卡
    DateTime specialUntil = DateTime.MinValue;  // 安全模式截止
    bool safeNoKegel = true, safeNoWater = false, safeNoEye = false;
    int workMode = 0;              // 0双休 1单休 2大小周 3自定义
    int singleRestDay = 0;         // 单休的星期几 0=周日..6=周六
    int customRestMask = 65;       // 自定义休息日位掩码 bit=星期几
    string bigWeekAnchor = "";     // 大小周锚点：某大周的周一日期
    string todayOverride = "";     // 调休：yyyy-MM-dd,work/rest
    string restGreetedDate = "";   // 休息日问候已显示的日期
    int sipMl = 100, bigWaterMl = 150;
    int kegelCap = 6, pomoCap = 6;
    int xpTotal = 0, xpCreditedToday = 0;
    string xpDate = "";
    int streak = 0;
    string streakDate = "";
    string celebratedDate = "";
    DateTime lockStart = DateTime.MinValue;
    int restThresholdMin = 20;   // 锁屏超过这么久才算休息（午休），短暂离开不重新计时
    bool hasPos = false;
    Point restPos;

    string ConfigDir
    {
        get
        {
            // 配置位置（优先级从高到低）：
            // 1) exe 旁有 config 文件夹 -> 用 config 文件夹（便携包就是这种，整包拷走即可）
            // 2) exe 旁有 portable.txt 且旧版配置文件就在 exe 旁 -> 继续用 exe 所在文件夹，不丢旧数据
            // 3) exe 旁有 portable.txt -> 用 exe 旁的 config 文件夹
            // 4) 以上都没有（单独一个 exe）-> %APPDATA%\SharkMaidPet
            string exeDir = Path.GetDirectoryName(
                System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName);
            string localConfig = Path.Combine(exeDir, "config");
            if (Directory.Exists(localConfig))
                return localConfig;
            if (File.Exists(Path.Combine(exeDir, "portable.txt")))
            {
                if (File.Exists(Path.Combine(exeDir, "behaviors.txt")) ||
                    File.Exists(Path.Combine(exeDir, "state.txt")) ||
                    Directory.Exists(Path.Combine(exeDir, "skins")))
                    return exeDir;
                return localConfig;
            }
            return Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData), "SharkMaidPet");
        }
    }
    // 首次运行把配置目录和皮肤文件夹建好，并放一份皮肤说明，方便用户自己做皮肤
    void EnsureConfigLayout()
    {
        try
        {
            string skinsDir = Path.Combine(ConfigDir, "skins");
            Directory.CreateDirectory(skinsDir);
            string readme = Path.Combine(skinsDir, "皮肤说明.txt");
            if (!File.Exists(readme))
                File.WriteAllText(readme,
                    "把你自己做的皮肤放在这个文件夹里：\r\n" +
                    "skins/<皮肤名>/ 下面放同名帧图（透明底 PNG，脚底对齐图片下沿），\r\n" +
                    "缺哪张就自动用默认形象的那张，不用凑齐。\r\n" +
                    "放好后在设置窗口「外观与判定」里选择皮肤，保存后立即换装。\r\n\r\n" +
                    "可用帧图名：\r\n" +
                    "pet_front.png / pet_side.png / pet_back.png / frame_drink.png / frame_happy.png / frame_stretch.png / frame_walk.png / frame_jump.png / frame_flip1.png / frame_flip2.png / frame_flip3.png / frame_bath.png / frame_feed.png / frame_dizzy.png / frame_para.png / frame_rope.png / frame_rope2.png / frame_rope3.png / frame_prone.png / frame_prone_blink.png / frame_prone_tailup.png / frame_prone_dizzy.png\r\n",
                    System.Text.Encoding.UTF8);
        }
        catch { }
    }

    string BehaviorPath { get { return Path.Combine(ConfigDir, "behaviors.txt"); } }
    string StatePath { get { return Path.Combine(ConfigDir, "state.txt"); } }
    string LogPath { get { return Path.Combine(ConfigDir, "log.txt"); } }

    void LogEvent(string action, string detail)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.AppendAllText(LogPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + action +
                (detail.Length > 0 ? "\t" + detail : "") + "\r\n",
                new UTF8Encoding(true));
        }
        catch { }
    }

    Bitmap sprFront, sprSide, sprBack, sprDrink, sprHappy, sprStretch, sprWalk, sprJump, sprFlip1, sprFlip2, sprFlip3, sprBath, sprFeed, sprDizzy, sprPara, sprRope, sprRope2, sprRope3;
    Bitmap rawFront, rawSide, rawBack, rawDrink, rawHappy, rawStretch, rawWalk, rawJump, rawFlip1, rawFlip2, rawFlip3, rawBath, rawFeed, rawDizzy, rawPara, rawRope, rawRope2, rawRope3;
    int PetH = 56;
    Bitmap canvas;

    const int M_HIDDEN = 0, M_IN = 1, M_WAIT = 2, M_HAPPY = 4, M_OUT = 5, M_MANUAL = 6, M_MICRO = 7, M_PARA = 8;
    int mode = M_HIDDEN;
    int current = -1;
    string happyAction = "none";
    Point circleCenter;
    string bubbleText = "";
    int animTick = 0;

    System.Windows.Forms.Timer checkTimer;
    System.Windows.Forms.Timer animTimer;
    NotifyIcon tray;
    ContextMenuStrip petMenu;
    ContextMenuStrip trayMenu;

    bool dragging = false, moved = false;
    bool hovering = false;
    bool showQuick = false;
    double lastMouseAngle = double.NaN, angleAccum = 0;
    DateTime angleStart = DateTime.MinValue;
    bool showKeys = false;       // 陪打工键盘条（鱼尾巴拍键，只显示不记录）
    KeyCatForm keyCat = null;

    void ApplyKeyCat()
    {
        if (showKeys && keyCat == null)
        {
            keyCat = new KeyCatForm(this);
            keyCat.FormClosed += delegate { keyCat = null; };
            keyCat.Show();
            mode = M_HIDDEN;
            Hide();
        }
        else if (!showKeys && keyCat != null)
        {
            keyCat.Close();
            keyCat = null;
        }
    }
    string lastKeyText = "";   // 悬停>1秒显示快捷动作图标条
    int hoverTick = 0;
    Point dragOffset, downPos;

    public PetForm()
    {
        EnsureConfigLayout();
        LoadBehaviors();
        LoadState();
        // 精灵图不在后台常驻：呼叫到前台时才加载，回去后全部释放

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(230, PetH + 100);
        Text = "鲨鱼女仆";
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        if (!hasPos)
            restPos = new Point(wa.Right - Width - 16, wa.Bottom - Height - 4);
        Location = restPos;
        Visible = false;

        petMenu = new ContextMenuStrip();
        petMenu.Opening += delegate { BuildMenu(petMenu, true); };
        ContextMenuStrip = petMenu;

        trayMenu = new ContextMenuStrip();
        trayMenu.Opening += delegate { BuildMenu(trayMenu, false); };
        BuildTray();

        checkTimer = new System.Windows.Forms.Timer();
        checkTimer.Tick += OnCheck;
        ScheduleCheck();

        animTimer = new System.Windows.Forms.Timer();
        animTimer.Interval = 30;
        animTimer.Tick += OnAnim;

        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        FormClosed += delegate
        {
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        };

        MouseEnter += delegate
        {
            hovering = true;
            hoverTick = 0;
            if (mode == M_WAIT || mode == M_MANUAL) animTimer.Start();
        };
        MouseLeave += delegate
        {
            hovering = false;
            showQuick = false;
            if (mode == M_WAIT || mode == M_MANUAL)
            {
                Render();   // 计时器保持运行以轮询绕圈眩晕
            }
        };
        MouseDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseUp += OnMouseUp;
        MouseDoubleClick += OnDoubleClick;
        FormClosing += delegate { SaveState(); };

        ApplySize();
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass =
            System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch { }
        TrimMemory();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    // ---------- 精灵 ----------
    Bitmap LoadRaw(string name)
    {
        if (skinName.Length > 0)
        {
            string p = Path.Combine(ConfigDir, "skins", skinName, name);
            if (File.Exists(p))
            {
                try { return new Bitmap(p); } catch { }
            }
        }
        Assembly asm = Assembly.GetExecutingAssembly();
        using (Stream s = asm.GetManifestResourceStream(name))
        {
            if (s == null) return new Bitmap(10, 10);
            return new Bitmap(s);
        }
    }

    Bitmap ScaleSprite(Bitmap raw)
    {
        int w = Math.Max(8, (int)Math.Round(raw.Width * (double)PetH / raw.Height));
        Bitmap scaled = new Bitmap(w, PetH, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(raw, 0, 0, w, PetH);
        }
        return scaled;
    }

    void EnsureSprites()
    {
        if (rawFront == null) LoadSprites();
    }

    void ReleaseSprites()
    {
        Bitmap[] all = new Bitmap[] { sprFront, sprSide, sprBack, sprDrink, sprHappy,
            sprStretch, sprWalk, sprJump, sprFlip1, sprFlip2, sprFlip3, sprBath, sprFeed, sprDizzy, sprPara, sprRope, sprRope2, sprRope3,
            rawFront, rawSide, rawBack, rawDrink, rawHappy,
            rawStretch, rawWalk, rawJump, rawFlip1, rawFlip2, rawFlip3, rawBath, rawFeed, rawDizzy, rawPara, rawRope, rawRope2, rawRope3, canvas };
        foreach (Bitmap b in all) if (b != null) b.Dispose();
        sprFront = sprSide = sprBack = sprDrink = sprHappy = sprStretch = sprWalk = null;
        sprJump = sprFlip1 = sprFlip2 = sprFlip3 = sprBath = sprFeed = sprDizzy = sprPara = sprRope = sprRope2 = sprRope3 = null;
        rawFront = rawSide = rawBack = rawDrink = rawHappy = rawStretch = rawWalk = null;
        rawJump = rawFlip1 = rawFlip2 = rawFlip3 = rawBath = rawFeed = rawDizzy = rawPara = rawRope = rawRope2 = rawRope3 = null;
        canvas = null;
    }

    [DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr hProcess);

    void TrimMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        try { EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle); }
        catch { }
    }

    void LoadSprites()
    {
        rawFront = LoadRaw("pet_front.png");
        rawSide = LoadRaw("pet_side.png");
        rawBack = LoadRaw("pet_back.png");
        rawDrink = LoadRaw("frame_drink.png");
        rawHappy = LoadRaw("frame_happy.png");
        rawStretch = LoadRaw("frame_stretch.png");
        rawWalk = LoadRaw("frame_walk.png");
        rawJump = LoadRaw("frame_jump.png");
        rawFlip1 = LoadRaw("frame_flip1.png");
        rawFlip2 = LoadRaw("frame_flip2.png");
        rawFlip3 = LoadRaw("frame_flip3.png");
        rawBath = LoadRaw("frame_bath.png");
        rawFeed = LoadRaw("frame_feed.png");
        rawDizzy = LoadRaw("frame_dizzy.png");
        rawPara = LoadRaw("frame_para.png");
        rawRope = LoadRaw("frame_rope.png");
        rawRope2 = LoadRaw("frame_rope2.png");
        rawRope3 = LoadRaw("frame_rope3.png");
        RescaleSprites();
    }

    void RescaleSprites()
    {
        if (sprFront != null) sprFront.Dispose();
        if (sprSide != null) sprSide.Dispose();
        if (sprBack != null) sprBack.Dispose();
        if (sprDrink != null) sprDrink.Dispose();
        if (sprHappy != null) sprHappy.Dispose();
        if (sprStretch != null) sprStretch.Dispose();
        if (sprWalk != null) sprWalk.Dispose();
        if (sprJump != null) sprJump.Dispose();
        if (sprFlip1 != null) sprFlip1.Dispose();
        if (sprFlip2 != null) sprFlip2.Dispose();
        if (sprFlip3 != null) sprFlip3.Dispose();
        if (sprBath != null) sprBath.Dispose();
        if (sprFeed != null) sprFeed.Dispose();
        if (sprDizzy != null) sprDizzy.Dispose();
        if (sprPara != null) sprPara.Dispose();
        if (sprRope != null) sprRope.Dispose();
        if (sprRope2 != null) sprRope2.Dispose();
        if (sprRope3 != null) sprRope3.Dispose();
        sprFront = ScaleSprite(rawFront);
        sprSide = ScaleSprite(rawSide);
        sprBack = ScaleSprite(rawBack);
        sprDrink = ScaleSprite(rawDrink);
        sprHappy = ScaleSprite(rawHappy);
        sprStretch = ScaleSprite(rawStretch);
        sprWalk = ScaleSprite(rawWalk);
        sprJump = ScaleSprite(rawJump);
        sprFlip1 = ScaleSprite(rawFlip1);
        sprFlip2 = ScaleSprite(rawFlip2);
        sprFlip3 = ScaleSprite(rawFlip3);
        sprBath = ScaleSprite(rawBath);
        sprFeed = ScaleSprite(rawFeed);
        sprDizzy = ScaleSprite(rawDizzy);
        sprPara = ScaleSprite(rawPara);
        sprRope = ScaleSprite(rawRope);
        sprRope2 = ScaleSprite(rawRope2);
        sprRope3 = ScaleSprite(rawRope3);
    }

    void ApplySize()
    {
        int oldBottom = restPos.Y + Height;
        ClientSize = new Size(230, PetH + 100);
        restPos.Y = oldBottom - Height;
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        if (restPos.Y > wa.Bottom - Height) restPos.Y = wa.Bottom - Height - 4;
        if (restPos.X > wa.Right - Width) restPos.X = wa.Right - Width - 16;
        if (mode == M_HIDDEN) Location = restPos;
        if (rawFront != null) RescaleSprites();
        if (Visible) Render();
        SaveState();
    }

    // ---------- 配置 ----------
    // 名称|间隔分钟|提醒语|完成语|按钮文字|动作|每次数值|单位|每日目标
    void LoadBehaviors()
    {
        behaviors.Clear();
        try
        {
            Directory.CreateDirectory(ConfigDir);
            if (!File.Exists(BehaviorPath))
            {
                File.WriteAllText(BehaviorPath,
                    "# 每行一个行为：名称|间隔分钟|提醒语|完成语|按钮文字|动作|每次数值|单位|每日目标\r\n" +
                    "# 动作可选 drink（跟着喝水）/ circle（绕两圈）/ none（无）。后四项可省略。\r\n" +
                    "# 也可以在她的右键菜单里改每次量和每日目标，会自动写回本文件。\r\n" +
                    "喝水|60|我要喝水|已喝水|喝水了|drink|150|ml|1600\r\n" +
                    "提肛小助手|60|提肛时间|运动完了|运动完了|jump|1|次|6\r\n" +
                    "站起来活动|60|站起来活动一下|活动完了|活动完了|circle|1|次|6\r\n",
                    new UTF8Encoding(true));
            }
            foreach (string line in File.ReadAllLines(BehaviorPath, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                string[] p = t.Split('|');
                if (p.Length < 4) continue;
                int min;
                if (!int.TryParse(p[1].Trim(), out min) || min < 1) continue;
                Behavior b = new Behavior();
                b.Name = p[0].Trim();
                b.IntervalMin = min;
                b.RemindText = p[2].Trim();
                b.DoneText = p[3].Trim();
                b.ButtonText = p.Length >= 5 && p[4].Trim().Length > 0 ? p[4].Trim() : b.Name + "了";
                b.Action = p.Length >= 6 ? p[5].Trim().ToLower() : "";
                if (b.Action != "drink" && b.Action != "circle" && b.Action != "none")
                    b.Action = b.Name.Contains("水") ? "drink"
                             : (b.Name.Contains("活动") || b.Name.Contains("站")) ? "circle" : "none";
                int amt, goal;
                // 旧版配置文件没有后三项时，按名称给合理默认（喝水 250ml/2000，活动 5分钟/30）
                bool isWater = b.Name.Contains("水");
                bool isMove = b.Name.Contains("活动") || b.Name.Contains("站");
                b.Amount = p.Length >= 7 && int.TryParse(p[6].Trim(), out amt) && amt > 0 ? amt
                         : isWater ? 250 : isMove ? 5 : 1;
                b.Unit = p.Length >= 8 && p[7].Trim().Length > 0 ? p[7].Trim()
                       : isWater ? "ml" : isMove ? "分钟" : "次";
                b.Goal = p.Length >= 9 && int.TryParse(p[8].Trim(), out goal) && goal > 0 ? goal
                       : isWater ? 1600 : isMove ? 30 : 0;
                b.NextDue = DateTime.Now.AddMinutes(min);
                behaviors.Add(b);
            }
        }
        catch { }
        if (behaviors.Count == 0)
        {
            Behavior b = new Behavior();
            b.Name = "喝水"; b.IntervalMin = 30; b.RemindText = "我要喝水";
            b.DoneText = "已喝水"; b.ButtonText = "喝水了"; b.Action = "drink";
            b.Amount = 250; b.Unit = "ml"; b.Goal = 2000;
            b.NextDue = DateTime.Now.AddMinutes(30);
            behaviors.Add(b);
        }
    }

    void SaveBehaviors()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 每行一个行为：名称|间隔分钟|提醒语|完成语|按钮文字|动作|每次数值|单位|每日目标");
            sb.AppendLine("# 动作可选 drink（跟着喝水）/ circle（绕两圈）/ none（无）。");
            foreach (Behavior b in behaviors)
            {
                sb.AppendLine(string.Join("|", new string[]
                {
                    b.Name, b.IntervalMin.ToString(), b.RemindText, b.DoneText,
                    b.ButtonText, b.Action, b.Amount.ToString(), b.Unit, b.Goal.ToString()
                }));
            }
            File.WriteAllText(BehaviorPath, sb.ToString(), new UTF8Encoding(true));
        }
        catch { }
    }

    void ReloadBehaviorsKeepingState()
    {
        Dictionary<string, Behavior> keep = new Dictionary<string, Behavior>();
        foreach (Behavior b in behaviors) keep[b.Name] = b;
        LoadBehaviors();
        foreach (Behavior b in behaviors)
        {
            Behavior old;
            if (keep.TryGetValue(b.Name, out old))
            {
                b.NextDue = old.NextDue;
                b.StatDate = old.StatDate;
                b.TodayTotal = old.TodayTotal;
                b.TodayCount = old.TodayCount;
            }
        }
    }

    void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            foreach (string line in File.ReadAllLines(StatePath, Encoding.UTF8))
            {
                string[] kv = line.Split(new char[] { '=' }, 2);
                if (kv.Length != 2) continue;
                string k = kv[0].Trim(), v = kv[1].Trim();
                if (k == "cycleMode") int.TryParse(v, out cycleMode);
                else if (k == "sipMl") int.TryParse(v, out sipMl);
                else if (k == "bigWaterMl") int.TryParse(v, out bigWaterMl);
                else if (k == "caps") { string[] cp = v.Split(','); if (cp.Length == 2) { int.TryParse(cp[0], out kegelCap); int.TryParse(cp[1], out pomoCap); } }
                else if (k == "xp") { string[] xp = v.Split(','); if (xp.Length == 3) { xpDate = xp[0]; int.TryParse(xp[1], out xpTotal); int.TryParse(xp[2], out xpCreditedToday); } }
                else if (k == "streak") { string[] st = v.Split(','); if (st.Length == 2) { streakDate = st[0]; int.TryParse(st[1], out streak); } }
                else if (k == "celebrated") celebratedDate = v;
                else if (k == "work") { string[] wk = v.Split(','); if (wk.Length == 4) { int.TryParse(wk[0], out workMode); int.TryParse(wk[1], out singleRestDay); int.TryParse(wk[2], out customRestMask); bigWeekAnchor = wk[3]; } }
                else if (k == "override") todayOverride = v;
                else if (k == "restGreeted") restGreetedDate = v;
                else if (k == "showKeys") showKeys = v == "1";
                else if (k == "cycleMins") { string[] cm = v.Split(','); if (cm.Length == 3) { int.TryParse(cm[0], out cycleEyeMin); int.TryParse(cm[1], out cycleSipMin); int.TryParse(cm[2], out cycleBigMin); } }
                else if (k == "safeOpts") { string[] so = v.Split(','); if (so.Length == 3) { safeNoKegel = so[0] == "1"; safeNoWater = so[1] == "1"; safeNoEye = so[2] == "1"; } }
                else if (k == "idleMin") { int r; if (int.TryParse(v, out r) && r >= 0) idleThresholdMin = r; }
                else if (k == "skin") skinName = v;
                else if (k == "sched") { string[] sp = v.Split(','); if (sp.Length == 3) { schedLunch = sp[0] == "1"; schedOffWork = sp[1] == "1"; schedSleep = sp[2] == "1"; } }
                else if (k == "schedTimes") { string[] st2 = v.Split(','); if (st2.Length == 6) { int.TryParse(st2[0], out schedLunchH); int.TryParse(st2[1], out schedLunchM); int.TryParse(st2[2], out schedOffH); int.TryParse(st2[3], out schedOffM); int.TryParse(st2[4], out schedSleepH); int.TryParse(st2[5], out schedSleepM); } }
                else if (k == "pomodoro") { string[] pp = v.Split(','); if (pp.Length == 2) { pomodoroDate = pp[0]; int.TryParse(pp[1], out pomodoroToday); } }
                else if (k == "restMin") { int r; if (int.TryParse(v, out r) && r >= 1) restThresholdMin = r; }
                else if (k == "petH") { int h; if (int.TryParse(v, out h) && h >= 32 && h <= 260) PetH = h; }
                else if (k == "posX") { int x; if (int.TryParse(v, out x)) { restPos.X = x; hasPos = true; } }
                else if (k == "posY") { int y; if (int.TryParse(v, out y)) { restPos.Y = y; hasPos = true; } }
                else if (k.StartsWith("due:"))
                {
                    DateTime dt;
                    if (DateTime.TryParse(v, out dt))
                        foreach (Behavior b in behaviors)
                            if (b.Name == k.Substring(4)) b.NextDue = dt;
                }
                else if (k.StartsWith("stat:"))
                {
                    string[] parts = v.Split(',');
                    if (parts.Length == 3)
                        foreach (Behavior b in behaviors)
                            if (b.Name == k.Substring(5))
                            {
                                b.StatDate = parts[0];
                                int.TryParse(parts[1], out b.TodayTotal);
                                int.TryParse(parts[2], out b.TodayCount);
                            }
                }
            }
            foreach (Behavior b in behaviors)
                if (b.NextDue < DateTime.Now.AddMinutes(-1))
                    b.NextDue = DateTime.Now.AddMinutes(1);
        }
        catch { }
    }

    void SaveState()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("petH=" + PetH);
            sb.AppendLine("restMin=" + restThresholdMin);
            sb.AppendLine("idleMin=" + idleThresholdMin);
            sb.AppendLine("skin=" + skinName);
            sb.AppendLine("sched=" + (schedLunch ? "1" : "0") + "," + (schedOffWork ? "1" : "0") + "," + (schedSleep ? "1" : "0"));
            sb.AppendLine("schedTimes=" + schedLunchH + "," + schedLunchM + "," + schedOffH + "," + schedOffM + "," + schedSleepH + "," + schedSleepM);
            sb.AppendLine("pomodoro=" + pomodoroDate + "," + pomodoroToday);
            sb.AppendLine("cycleMode=" + cycleMode);
            sb.AppendLine("sipMl=" + sipMl);
            sb.AppendLine("bigWaterMl=" + bigWaterMl);
            sb.AppendLine("caps=" + kegelCap + "," + pomoCap);
            sb.AppendLine("xp=" + xpDate + "," + xpTotal + "," + xpCreditedToday);
            sb.AppendLine("streak=" + streakDate + "," + streak);
            sb.AppendLine("celebrated=" + celebratedDate);
            sb.AppendLine("work=" + workMode + "," + singleRestDay + "," + customRestMask + "," + bigWeekAnchor);
            sb.AppendLine("override=" + todayOverride);
            sb.AppendLine("restGreeted=" + restGreetedDate);
            sb.AppendLine("showKeys=" + (showKeys ? "1" : "0"));
            sb.AppendLine("cycleMins=" + cycleEyeMin + "," + cycleSipMin + "," + cycleBigMin);
            sb.AppendLine("safeOpts=" + (safeNoKegel ? "1" : "0") + "," + (safeNoWater ? "1" : "0") + "," + (safeNoEye ? "1" : "0"));
            sb.AppendLine("posX=" + restPos.X);
            sb.AppendLine("posY=" + restPos.Y);
            foreach (Behavior b in behaviors)
            {
                sb.AppendLine("due:" + b.Name + "=" + b.NextDue.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("stat:" + b.Name + "=" + b.StatDate + "," + b.TodayTotal + "," + b.TodayCount);
            }
            File.WriteAllText(StatePath, sb.ToString(), new UTF8Encoding(true));
        }
        catch { }
    }

    string HistoryPath { get { return Path.Combine(ConfigDir, "history.txt"); } }

    void EnsureToday(Behavior b)
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (b.StatDate != today)
        {
            if (b.StatDate.Length > 0 && b.TodayTotal > 0)
            {
                try
                {
                    Directory.CreateDirectory(ConfigDir);
                    File.AppendAllText(HistoryPath,
                        b.StatDate + "|" + b.Name + "|" + b.TodayTotal + "|" + b.TodayCount + "\r\n",
                        new UTF8Encoding(true));
                }
                catch { }
            }
            b.StatDate = today;
            b.TodayTotal = 0;
            b.TodayCount = 0;
        }
    }


    string ProgressText(Behavior b)
    {
        EnsureToday(b);
        if (b.Name.Contains("提肛"))
            return b.Name + " " + b.TodayCount + "/" + kegelCap + "次";
        if (b.Name.Contains("活动") || b.Name.Contains("站"))
            return b.Name + " " + b.TodayCount + "次";
        if (b.Goal > 0)
            return b.Name + " " + b.TodayTotal + "/" + b.Goal + b.Unit + "（" + b.TodayCount + "次）";
        return b.Name + " " + b.TodayTotal + b.Unit + "（" + b.TodayCount + "次）";
    }

    // ---------- 菜单（右键她 / 托盘） ----------
    // ---------- 设置界面（按类分组；托盘只留常用项） ----------
    string KeyName(int vk)
    {
        if (vk >= 65 && vk <= 90) return ((char)vk).ToString();
        if (vk >= 48 && vk <= 57) return ((char)vk).ToString();
        if (vk >= 96 && vk <= 105) return "Num" + (vk - 96);
        if (vk >= 112 && vk <= 123) return "F" + (vk - 111);
        switch (vk)
        {
            case 8: return "Backspace";
            case 9: return "Tab";
            case 13: return "Enter";
            case 16: case 160: case 161: return "Shift";
            case 17: case 162: case 163: return "Ctrl";
            case 18: case 164: case 165: return "Alt";
            case 27: return "Esc";
            case 32: return "Space";
            case 37: return "←";
            case 38: return "↑";
            case 39: return "→";
            case 40: return "↓";
            case 46: return "Delete";
            default: return "";
        }
    }

    void ShowSettings()
    {
        using (Form f = new Form())
        {
            f.Text = "pet_guard 设置";
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.TopMost = true;
            int y = 10;
            GroupBox cur = null;
            int gy = 0;
            Action<string> group = delegate(string title)
            {
                cur = new GroupBox();
                cur.Text = title;
                cur.Location = new Point(12, y);
                cur.Width = 396;
                f.Controls.Add(cur);
                gy = 24;
            };
            Action endGroup = delegate
            {
                cur.Height = gy + 8;
                y += cur.Height + 10;
            };
            Func<string, Label> lab = delegate(string s)
            {
                Label l = new Label();
                l.Text = s;
                l.Location = new Point(12, gy + 3);
                l.Width = 150;
                cur.Controls.Add(l);
                return l;
            };
            Func<int, int, int, NumericUpDown> num = delegate(int val, int min, int max)
            {
                NumericUpDown n = new NumericUpDown();
                n.Minimum = min; n.Maximum = max;
                n.Value = Math.Max(min, Math.Min(max, val));
                n.Location = new Point(170, gy);
                n.Width = 90;
                cur.Controls.Add(n);
                gy += 30;
                return n;
            };
            Func<string[], int, ComboBox> combo = delegate(string[] items, int sel)
            {
                ComboBox c = new ComboBox();
                c.DropDownStyle = ComboBoxStyle.DropDownList;
                c.Items.AddRange(items);
                c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, sel));
                c.Location = new Point(170, gy);
                c.Width = 200;
                cur.Controls.Add(c);
                gy += 30;
                return c;
            };
            Func<string, bool, CheckBox> chk = delegate(string s, bool on)
            {
                CheckBox c = new CheckBox();
                c.Text = s;
                c.Checked = on;
                c.Location = new Point(170, gy);
                c.Width = 200;
                cur.Controls.Add(c);
                gy += 26;
                return c;
            };
            Func<string, TextBox> timeBox = delegate(string val)
            {
                TextBox t = new TextBox();
                t.Text = val;
                t.Location = new Point(170, gy);
                t.Width = 90;
                cur.Controls.Add(t);
                gy += 30;
                return t;
            };

            group("提醒模式");
            lab("模式");
            ComboBox modeC = combo(new string[] { "健康周期", "番茄模式（25+5）" }, cycleMode);
            lab("眼睛微休息（分钟）");
            NumericUpDown eyeN = num(cycleEyeMin, 5, 240);
            lab("小口喝水（分钟）");
            NumericUpDown sipMinN = num(cycleSipMin, 5, 240);
            lab("大休息（分钟）");
            NumericUpDown bigMinN = num(cycleBigMin, 10, 480);
            endGroup();

            group("工作制（休息日不计健康分与经验）");
            lab("类型");
            ComboBox workC = combo(new string[] { "双休", "单休", "大小周", "自定义休息日" }, workMode);
            lab("单休日");
            ComboBox singleC = combo(new string[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }, singleRestDay);
            lab("自定义休息日");
            CheckBox[] restDays = new CheckBox[7];
            string[] dn = new string[] { "日", "一", "二", "三", "四", "五", "六" };
            for (int i = 0; i < 7; i++)
            {
                CheckBox c = new CheckBox();
                c.Text = dn[i];
                c.Checked = (customRestMask & (1 << i)) != 0;
                c.Location = new Point(170 + i * 32, gy);
                c.Width = 32;
                cur.Controls.Add(c);
                restDays[i] = c;
            }
            gy += 30;
            endGroup();

            group("健康目标");
            lab("微休息小口量（ml）");
            NumericUpDown sipN = num(sipMl, 10, 1000);
            lab("大休息喝水量（ml）");
            NumericUpDown bigN = num(bigWaterMl, 10, 1000);
            lab("提肛每日上限（次）");
            NumericUpDown kegelN = num(kegelCap, 1, 30);
            lab("番茄每日上限（个）");
            NumericUpDown pomoN = num(pomoCap, 1, 30);
            endGroup();

            group("作息提醒");
            CheckBox lunchC = chk("午休提醒", schedLunch);
            lab("午休时间（时:分）");
            TextBox lunchT = timeBox(schedLunchH.ToString("00") + ":" + schedLunchM.ToString("00"));
            CheckBox offC = chk("下班提醒", schedOffWork);
            lab("下班时间（时:分）");
            TextBox offT = timeBox(schedOffH.ToString("00") + ":" + schedOffM.ToString("00"));
            CheckBox sleepC = chk("睡觉提醒", schedSleep);
            lab("睡觉时间（时:分）");
            TextBox sleepT = timeBox(schedSleepH.ToString("00") + ":" + schedSleepM.ToString("00"));
            endGroup();

            group("外观与判定");
            lab("皮肤");
            List<string> skinNames = new List<string>();
            skinNames.Add("默认皮肤");
            try
            {
                string skinsDir = Path.Combine(ConfigDir, "skins");
                if (Directory.Exists(skinsDir))
                    foreach (string d in Directory.GetDirectories(skinsDir))
                        skinNames.Add(Path.GetFileName(d));
            }
            catch { }
            int skinSel = skinName.Length == 0 ? 0 : skinNames.IndexOf(skinName);
            ComboBox skinC = combo(skinNames.ToArray(), skinSel < 0 ? 0 : skinSel);
            lab("她的大小（px）");
            NumericUpDown sizeN = num(PetH, 32, 260);
            lab("锁屏算休息（分钟）");
            NumericUpDown restN = num(restThresholdMin, 1, 240);
            lab("空闲判定（分钟，0关）");
            NumericUpDown idleN = num(idleThresholdMin, 0, 240);
            CheckBox keysC = chk("陪打工按键显示（只显示不记录）", showKeys);
            endGroup();

            group("数据与配置");
            Button logB = new Button();
            logB.Text = "打开打卡记录";
            logB.Location = new Point(12, gy);
            logB.Width = 120;
            logB.Click += delegate
            {
                try
                {
                    if (!File.Exists(LogPath)) File.WriteAllText(LogPath, "", new UTF8Encoding(true));
                    System.Diagnostics.Process.Start(LogPath);
                }
                catch { }
            };
            cur.Controls.Add(logB);
            Button cfgB = new Button();
            cfgB.Text = "打开配置文件夹";
            cfgB.Location = new Point(142, gy);
            cfgB.Width = 120;
            cfgB.Click += delegate
            {
                try { System.Diagnostics.Process.Start(ConfigDir); } catch { }
            };
            cur.Controls.Add(cfgB);
            Button behB = new Button();
            behB.Text = "行为编辑器";
            behB.Location = new Point(272, gy);
            behB.Width = 112;
            behB.Click += delegate { ShowBehaviorEditor(); };
            cur.Controls.Add(behB);
            gy += 34;
            endGroup();

            Button ok = new Button();
            ok.Text = "保存";
            ok.Location = new Point(232, y);
            ok.Width = 84;
            ok.DialogResult = DialogResult.OK;
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(324, y);
            cancel.Width = 84;
            cancel.DialogResult = DialogResult.Cancel;
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            f.ClientSize = new Size(420, y + 44);

            if (f.ShowDialog() != DialogResult.OK) return;

            cycleMode = modeC.SelectedIndex;
            cycleEyeMin = (int)eyeN.Value;
            cycleSipMin = Math.Max(cycleEyeMin + 1, (int)sipMinN.Value);
            cycleBigMin = Math.Max(cycleSipMin + 1, (int)bigMinN.Value);
            string newSkin = skinC.SelectedIndex <= 0 ? "" : skinNames[skinC.SelectedIndex];
            if (newSkin != skinName)
            {
                skinName = newSkin;
                ReleaseSprites();
                if (mode != M_HIDDEN) { EnsureSprites(); Render(); }
            }
            if (workC.SelectedIndex == 2 && workMode != 2)
            {
                DateTime mon = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
                bigWeekAnchor = mon.ToString("yyyy-MM-dd");
            }
            workMode = workC.SelectedIndex;
            singleRestDay = singleC.SelectedIndex;
            customRestMask = 0;
            for (int i = 0; i < 7; i++)
                if (restDays[i].Checked) customRestMask |= (1 << i);
            sipMl = (int)sipN.Value;
            bigWaterMl = (int)bigN.Value;
            kegelCap = (int)kegelN.Value;
            pomoCap = (int)pomoN.Value;
            PetH = (int)sizeN.Value;
            restThresholdMin = (int)restN.Value;
            idleThresholdMin = (int)idleN.Value;
            showKeys = keysC.Checked;
            ApplyKeyCat();
            schedLunch = lunchC.Checked;
            schedOffWork = offC.Checked;
            schedSleep = sleepC.Checked;
            int hh, mm;
            if (ParseTime(lunchT.Text, out hh, out mm)) { schedLunchH = hh; schedLunchM = mm; }
            if (ParseTime(offT.Text, out hh, out mm)) { schedOffH = hh; schedOffM = mm; }
            if (ParseTime(sleepT.Text, out hh, out mm)) { schedSleepH = hh; schedSleepM = mm; }
            ClientSize = new Size(230, PetH + 100);
            SaveState();
            ScheduleCheck();
            if (mode != M_HIDDEN) Render();
        }
    }

    bool ParseTime(string s, out int h, out int m)
    {
        h = 0; m = 0;
        string[] p = s.Trim().Split(':');
        if (p.Length != 2) return false;
        if (!int.TryParse(p[0], out h) || !int.TryParse(p[1], out m)) return false;
        return h >= 0 && h <= 23 && m >= 0 && m <= 59;
    }

    // ---------- 行为编辑器 ----------
    void ShowBehaviorEditor()
    {
        using (Form f = new Form())
        {
            f.Text = "行为编辑";
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.ClientSize = new Size(520, 380);
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.TopMost = true;

            ListBox list = new ListBox();
            list.Location = new Point(12, 12);
            list.Size = new Size(140, 300);
            f.Controls.Add(list);
            Action refreshList = delegate
            {
                list.Items.Clear();
                foreach (Behavior b in behaviors) list.Items.Add(b.Name);
            };
            refreshList();

            string[] labels = new string[] { "名称", "提醒语", "完成语", "按钮文字", "单位" };
            TextBox[] boxes = new TextBox[5];
            for (int i = 0; i < 5; i++)
            {
                Label l = new Label();
                l.Text = labels[i];
                l.Location = new Point(166, 16 + i * 34);
                l.Width = 70;
                f.Controls.Add(l);
                boxes[i] = new TextBox();
                boxes[i].Location = new Point(240, 12 + i * 34);
                boxes[i].Width = 260;
                f.Controls.Add(boxes[i]);
            }
            Label la = new Label();
            la.Text = "动作";
            la.Location = new Point(166, 186);
            la.Width = 70;
            f.Controls.Add(la);
            ComboBox actionC = new ComboBox();
            actionC.DropDownStyle = ComboBoxStyle.DropDownList;
            actionC.Items.AddRange(new string[] { "drink（喝水）", "circle（转圈）", "stretch（伸懒腰）", "jump（跳一下）", "none（开心帧）" });
            actionC.Location = new Point(240, 182);
            actionC.Width = 260;
            f.Controls.Add(actionC);

            string[] numLabels = new string[] { "每次量", "每日目标", "间隔分钟" };
            NumericUpDown[] nums = new NumericUpDown[3];
            for (int i = 0; i < 3; i++)
            {
                Label l = new Label();
                l.Text = numLabels[i];
                l.Location = new Point(166, 220 + i * 34);
                l.Width = 70;
                f.Controls.Add(l);
                nums[i] = new NumericUpDown();
                nums[i].Minimum = 0;
                nums[i].Maximum = 100000;
                nums[i].Location = new Point(240, 216 + i * 34);
                nums[i].Width = 120;
                f.Controls.Add(nums[i]);
            }

            string[] actionVals = new string[] { "drink", "circle", "stretch", "jump", "none" };
            Action loadSel = delegate
            {
                int i = list.SelectedIndex;
                if (i < 0 || i >= behaviors.Count) return;
                Behavior b = behaviors[i];
                boxes[0].Text = b.Name;
                boxes[1].Text = b.RemindText;
                boxes[2].Text = b.DoneText;
                boxes[3].Text = b.ButtonText;
                boxes[4].Text = b.Unit;
                int ai = Array.IndexOf(actionVals, b.Action);
                actionC.SelectedIndex = ai >= 0 ? ai : 4;
                nums[0].Value = Math.Max(0, Math.Min(100000, b.Amount));
                nums[1].Value = Math.Max(0, Math.Min(100000, b.Goal));
                nums[2].Value = Math.Max(0, Math.Min(100000, b.IntervalMin));
            };
            list.SelectedIndexChanged += delegate { loadSel(); };
            if (behaviors.Count > 0) list.SelectedIndex = 0;

            Button applyB = new Button();
            applyB.Text = "应用修改";
            applyB.Location = new Point(166, 326);
            applyB.Width = 100;
            applyB.Click += delegate
            {
                int i = list.SelectedIndex;
                if (i < 0 || i >= behaviors.Count) return;
                Behavior b = behaviors[i];
                if (boxes[0].Text.Trim().Length > 0) b.Name = boxes[0].Text.Trim();
                b.RemindText = boxes[1].Text;
                b.DoneText = boxes[2].Text;
                b.ButtonText = boxes[3].Text;
                b.Unit = boxes[4].Text.Trim();
                b.Action = actionVals[Math.Max(0, actionC.SelectedIndex)];
                b.Amount = (int)nums[0].Value;
                b.Goal = (int)nums[1].Value;
                b.IntervalMin = Math.Max(1, (int)nums[2].Value);
                SaveBehaviors();
                refreshList();
                list.SelectedIndex = i;
            };
            f.Controls.Add(applyB);

            Button addB = new Button();
            addB.Text = "新增行为";
            addB.Location = new Point(276, 326);
            addB.Width = 100;
            addB.Click += delegate
            {
                Behavior b = new Behavior();
                b.Name = "新行为";
                b.IntervalMin = 60;
                b.RemindText = "该做新行为啦";
                b.DoneText = "完成了";
                b.ButtonText = "完成了";
                b.Action = "none";
                b.Amount = 1;
                b.Unit = "次";
                b.Goal = 0;
                b.NextDue = DateTime.Now.AddMinutes(60);
                behaviors.Add(b);
                SaveBehaviors();
                refreshList();
                list.SelectedIndex = behaviors.Count - 1;
            };
            f.Controls.Add(addB);

            Button delB = new Button();
            delB.Text = "删除行为";
            delB.Location = new Point(386, 326);
            delB.Width = 100;
            delB.Click += delegate
            {
                int i = list.SelectedIndex;
                if (i < 0 || i >= behaviors.Count || behaviors.Count <= 1) return;
                behaviors.RemoveAt(i);
                SaveBehaviors();
                refreshList();
                if (behaviors.Count > 0) list.SelectedIndex = 0;
            };
            f.Controls.Add(delB);

            Button closeB = new Button();
            closeB.Text = "关闭";
            closeB.Location = new Point(12, 326);
            closeB.Width = 140;
            closeB.DialogResult = DialogResult.OK;
            f.Controls.Add(closeB);
            f.ShowDialog();
            ScheduleCheck();
        }
    }

    ToolStripMenuItem SafeModeItem()
    {
    ToolStripMenuItem special = new ToolStripMenuItem(
        SpecialMode ? "安全模式（已开启）" : "安全模式");
    if (SpecialMode) special.Checked = true;
    ToolStripMenuItem spToggle = new ToolStripMenuItem(
        SpecialMode ? "关闭安全模式" : "开启安全模式（2小时）");
    spToggle.Click += delegate
    {
        specialUntil = SpecialMode ? DateTime.MinValue : DateTime.Now.AddHours(2);
        if (tray != null) tray.Text = NextInfo();
    };
    special.DropDownItems.Add(spToggle);
    special.DropDownItems.Add(new ToolStripSeparator());
    ToolStripMenuItem spHint = new ToolStripMenuItem("选择不做提醒的项目：");
    spHint.Enabled = false;
    special.DropDownItems.Add(spHint);
    ToolStripMenuItem spK = new ToolStripMenuItem("提肛提醒");
    spK.Checked = safeNoKegel;
    spK.Click += delegate { safeNoKegel = !safeNoKegel; SaveState(); };
    ToolStripMenuItem spW = new ToolStripMenuItem("喝水提醒");
    spW.Checked = safeNoWater;
    spW.Click += delegate { safeNoWater = !safeNoWater; SaveState(); };
    ToolStripMenuItem spE = new ToolStripMenuItem("眼睛微休息");
    spE.Checked = safeNoEye;
    spE.Click += delegate { safeNoEye = !safeNoEye; SaveState(); };
    special.DropDownItems.Add(spK);
    special.DropDownItems.Add(spW);
    special.DropDownItems.Add(spE);
    return special;

    }

    void BuildMenu(ContextMenuStrip menu, bool onPet)
    {
        menu.Items.Clear();

        CreditXp();
        ToolStripMenuItem health = new ToolStripMenuItem(TodayIsRest
            ? "Lv." + Level + " · 今天休息，不计健康分 · 连续 " + streak + " 个工作日"
            : "Lv." + Level + " · 健康分 " + HealthScore() + "/100 · 连续 " + streak + " 个工作日");
        health.Enabled = false;
        menu.Items.Add(health);
        if (!onPet)
        {
        ToolStripMenuItem header = new ToolStripMenuItem("今日进度");
        header.Enabled = false;
        menu.Items.Add(header);
        foreach (Behavior b in behaviors)
        {
            ToolStripMenuItem line = new ToolStripMenuItem("　" + ProgressText(b));
            line.Enabled = false;
            menu.Items.Add(line);
        }
        EnsurePomodoroToday();
        if (pomodoroToday > 0)
        {
            ToolStripMenuItem pl = new ToolStripMenuItem("　今日番茄 " + pomodoroToday + " 个");
            pl.Enabled = false;
            menu.Items.Add(pl);
        }
        }
        menu.Items.Add(new ToolStripSeparator());

        if (pomodoroEnd > DateTime.Now)
        {
            int remain = (int)Math.Ceiling((pomodoroEnd - DateTime.Now).TotalMinutes);
            ToolStripMenuItem stop = new ToolStripMenuItem(
                "番茄钟专注中（剩 " + remain + " 分钟）— 点击取消");
            stop.Click += delegate
            {
                pomodoroEnd = DateTime.MinValue;
                RestartTimers();
            };
            menu.Items.Add(stop);
        }
        else if (pomodoroToday >= pomoCap)
        {
            ToolStripMenuItem pomoFull = new ToolStripMenuItem(
                "今日番茄已达上限（" + pomoCap + " 个）");
            pomoFull.Enabled = false;
            menu.Items.Add(pomoFull);
        }
        else
        {
            ToolStripMenuItem pomo = new ToolStripMenuItem("开始番茄钟（25 分钟专注）");
            pomo.Click += delegate { StartPomodoro(25); };
            foreach (int pm in new int[] { 15, 25, 45, 60 })
            {
                int v = pm;
                ToolStripMenuItem sub = new ToolStripMenuItem(v + " 分钟");
                if (v == 25) sub.Checked = true;
                sub.Click += delegate { StartPomodoro(v); };
                pomo.DropDownItems.Add(sub);
            }
            ToolStripMenuItem pomoCustom = new ToolStripMenuItem("自定义时长…");
            pomoCustom.Click += delegate
            {
                int v = AskNumber("番茄钟时长（分钟）", 25);
                if (v > 0) StartPomodoro(v);
            };
            pomo.DropDownItems.Add(pomoCustom);
            menu.Items.Add(pomo);
        }
        menu.Items.Add(new ToolStripSeparator());

        // 每个行为：点主项按默认量打卡，子菜单选其他量 / 改目标
        for (int i = 0; i < behaviors.Count; i++)
        {
            Behavior b = behaviors[i];
            int idx = i;
            bool countOnly = b.Name.Contains("提肛") || b.Name.Contains("活动") ||
                             b.Name.Contains("站");
            ToolStripMenuItem item = new ToolStripMenuItem(countOnly
                ? b.ButtonText + "（+1次）"
                : b.ButtonText + "（+" + b.Amount + b.Unit + "）");
            item.Click += delegate { CompleteBehavior(idx, countOnly ? 1 : b.Amount); };
            if (countOnly)
            {
                menu.Items.Add(item);
                continue;
            }

            int[] presets = b.Unit == "ml" ? new int[] { 150, 200, 250, 300, 500 }
                          : b.Unit == "分钟" ? new int[] { 3, 5, 10, 15 }
                          : new int[0];
            foreach (int amt in presets)
            {
                int a = amt;
                ToolStripMenuItem sub = new ToolStripMenuItem("这次 +" + a + b.Unit);
                if (a == b.Amount) sub.Checked = true;
                sub.Click += delegate { CompleteBehavior(idx, a); };
                item.DropDownItems.Add(sub);
            }
            if (presets.Length > 0)
            {
                item.DropDownItems.Add(new ToolStripSeparator());
                ToolStripMenuItem amtSet = new ToolStripMenuItem("设为每次默认量");
                foreach (int amt in presets)
                {
                    int a = amt;
                    ToolStripMenuItem sub = new ToolStripMenuItem(a + b.Unit);
                    if (a == b.Amount) sub.Checked = true;
                    sub.Click += delegate { b.Amount = a; SaveBehaviors(); };
                    amtSet.DropDownItems.Add(sub);
                }
                item.DropDownItems.Add(amtSet);

                ToolStripMenuItem goalSet = new ToolStripMenuItem("每日目标");
                int[] goals = b.Unit == "ml" ? new int[] { 1500, 2000, 2500, 3000 }
                            : new int[] { 20, 30, 45, 60 };
                foreach (int gl in goals)
                {
                    int gv = gl;
                    ToolStripMenuItem sub = new ToolStripMenuItem(gv + b.Unit);
                    if (gv == b.Goal) sub.Checked = true;
                    sub.Click += delegate { b.Goal = gv; SaveBehaviors(); };
                    goalSet.DropDownItems.Add(sub);
                }
                item.DropDownItems.Add(goalSet);

                ToolStripMenuItem amtCustom = new ToolStripMenuItem("自定义每次量…");
                amtCustom.Click += delegate
                {
                    int v = AskNumber(b.Name + "每次量（" + b.Unit + "）", b.Amount);
                    if (v > 0) { b.Amount = v; SaveBehaviors(); }
                };
                item.DropDownItems.Add(amtCustom);

                ToolStripMenuItem goalCustom = new ToolStripMenuItem("自定义每日目标…");
                goalCustom.Click += delegate
                {
                    int v = AskNumber(b.Name + "每日目标（" + b.Unit + "）", b.Goal);
                    if (v > 0) { b.Goal = v; SaveBehaviors(); }
                };
                item.DropDownItems.Add(goalCustom);
            }

            ToolStripMenuItem intervalSet = new ToolStripMenuItem("提醒间隔");
            foreach (int iv in new int[] { 15, 30, 45, 60, 90, 120 })
            {
                int v = iv;
                ToolStripMenuItem sub = new ToolStripMenuItem(v + " 分钟");
                if (v == b.IntervalMin) sub.Checked = true;
                sub.Click += delegate
                {
                    b.IntervalMin = v;
                    b.NextDue = DateTime.Now.AddMinutes(v);
                    SaveBehaviors();
                    SaveState();
                };
                intervalSet.DropDownItems.Add(sub);
            }
            ToolStripMenuItem ivCustom = new ToolStripMenuItem("自定义间隔（分钟）…");
            ivCustom.Click += delegate
            {
                int v = AskNumber(b.Name + "提醒间隔（分钟）", b.IntervalMin);
                if (v > 0)
                {
                    b.IntervalMin = v;
                    b.NextDue = DateTime.Now.AddMinutes(v);
                    SaveBehaviors();
                    SaveState();
                }
            };
            intervalSet.DropDownItems.Add(ivCustom);
            item.DropDownItems.Add(new ToolStripSeparator());
            item.DropDownItems.Add(intervalSet);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());

        if (onPet && mode == M_WAIT && current >= 0)
        {
            ToolStripMenuItem snooze = new ToolStripMenuItem("推迟 10 分钟");
            snooze.Click += delegate { Snooze(); };
            menu.Items.Add(snooze);
        }
        if (onPet && mode != M_HIDDEN)
        {
            ToolStripMenuItem hide = new ToolStripMenuItem("让她回去");
            hide.Click += delegate { StartLeave(); };
            menu.Items.Add(hide);
        }
        if (!onPet && mode == M_HIDDEN)
        {
            ToolStripMenuItem call = new ToolStripMenuItem("呼叫她出来");
            call.Click += delegate { ShowManual(); };
            menu.Items.Add(call);
        }

        if (onPet)
        {
            menu.Items.Add(SafeModeItem());
            return;
        }
        menu.Items.Add(SafeModeItem());
        ToolStripMenuItem settings = new ToolStripMenuItem("设置…");
        settings.Click += delegate { ShowSettings(); };
        menu.Items.Add(settings);
        ToolStripMenuItem pause = new ToolStripMenuItem("暂停提醒 1 小时");
        pause.Click += delegate { pauseUntil = DateTime.Now.AddHours(1); ScheduleCheck(); };
        menu.Items.Add(pause);
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem exit = new ToolStripMenuItem("退出");
        exit.Click += delegate { Close(); };
        menu.Items.Add(exit);
    }

    ToolStripMenuItem SchedItem(string name, bool on, int h, int m,
        Action toggle, Action<int, int> setTime)
    {
        ToolStripMenuItem item = new ToolStripMenuItem(
            name + " " + h.ToString("00") + ":" + m.ToString("00"));
        item.Checked = on;
        ToolStripMenuItem tgl = new ToolStripMenuItem(on ? "关闭提醒" : "开启提醒");
        tgl.Click += delegate { toggle(); SaveState(); ScheduleCheck(); };
        ToolStripMenuItem set = new ToolStripMenuItem("设置时间…");
        set.Click += delegate
        {
            int nh, nm;
            if (AskTime(name + "时间（时:分，如 12:30）", h, m, out nh, out nm))
            {
                setTime(nh, nm);
                SaveState();
                ScheduleCheck();
            }
        };
        item.DropDownItems.Add(tgl);
        item.DropDownItems.Add(set);
        return item;
    }

    bool AskTime(string title, int curH, int curM, out int h, out int m)
    {
        h = curH; m = curM;
        using (Form f = new Form())
        {
            f.Text = title;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.ClientSize = new Size(240, 96);
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.TopMost = true;
            TextBox box = new TextBox();
            box.Text = curH.ToString("00") + ":" + curM.ToString("00");
            box.Location = new Point(16, 16);
            box.Width = 208;
            Button ok = new Button();
            ok.Text = "确定";
            ok.Location = new Point(64, 52);
            ok.DialogResult = DialogResult.OK;
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(144, 52);
            cancel.DialogResult = DialogResult.Cancel;
            f.Controls.Add(box);
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            if (f.ShowDialog() != DialogResult.OK) return false;
            string[] p = box.Text.Trim().Split(':');
            if (p.Length != 2) return false;
            int hh, mm;
            if (!int.TryParse(p[0], out hh) || !int.TryParse(p[1], out mm)) return false;
            if (hh < 0 || hh > 23 || mm < 0 || mm > 59) return false;
            h = hh; m = mm;
            return true;
        }
    }

    int AskNumber(string title, int currentValue)
    {
        using (Form f = new Form())
        {
            f.Text = title;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.ClientSize = new Size(260, 110);
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.TopMost = true;
            Label lb = new Label();
            lb.Text = title;
            lb.Location = new Point(12, 12);
            lb.AutoSize = true;
            NumericUpDown num = new NumericUpDown();
            num.Minimum = 1;
            num.Maximum = 100000;
            num.Value = Math.Max(1, Math.Min(100000, currentValue));
            num.Location = new Point(12, 38);
            num.Width = 150;
            Button ok = new Button();
            ok.Text = "确定";
            ok.DialogResult = DialogResult.OK;
            ok.Location = new Point(90, 72);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Location = new Point(170, 72);
            f.Controls.Add(lb);
            f.Controls.Add(num);
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            if (f.ShowDialog() == DialogResult.OK)
                return (int)num.Value;
            return -1;
        }
    }

    void BuildTray()
    {
        tray = new NotifyIcon();
        tray.Icon = MakeIcon();
        tray.Text = "鲨鱼女仆桌宠";
        tray.ContextMenuStrip = trayMenu;
        tray.Visible = true;
        tray.DoubleClick += delegate { if (mode == M_HIDDEN) ShowManual(); };
        FormClosed += delegate { tray.Visible = false; tray.Dispose(); };
    }

    string NextInfo()
    {
        if (pomodoroEnd > DateTime.Now)
            return "鲨鱼女仆：番茄钟专注中，剩 " +
                Math.Ceiling((pomodoroEnd - DateTime.Now).TotalMinutes) + " 分钟";
        if (DateTime.Now < pauseUntil)
            return "鲨鱼女仆：暂停到 " + pauseUntil.ToString("HH:mm");
        Behavior next = null;
        foreach (Behavior b in behaviors)
            if (next == null || b.NextDue < next.NextDue) next = b;
        if (next == null) return "鲨鱼女仆桌宠";
        return "鲨鱼女仆：下次「" + next.Name + "」" + next.NextDue.ToString("HH:mm");
    }

    Icon MakeIcon()
    {
        Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (Bitmap raw = LoadRaw("pet_front.png"))
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(raw, 2, 0, 28, 32);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    // ---------- 核心逻辑 ----------
    void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
        {
            sessionLocked = true;
            lockStart = DateTime.Now;
            if (mode != M_HIDDEN) StartLeave();
        }
        else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
        {
            sessionLocked = false;
            OnBackFromAway();
        }
    }

    void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            lockStart = DateTime.Now;
        }
        else if (e.Mode == Microsoft.Win32.PowerModes.Resume && !sessionLocked)
        {
            OnBackFromAway();
        }
    }

    // 回来时按离开时长区分：午休（长）重新计时+伸懒腰打招呼；短暂离开（上卫生间）一切照旧
    void OnBackFromAway()
    {
        double awayMin = lockStart == DateTime.MinValue ? 0
            : (DateTime.Now - lockStart).TotalMinutes;
        lockStart = DateTime.MinValue;
        if (awayMin >= restThresholdMin)
        {
            RestartTimers();
            ShowGreeting();
        }
        else
        {
            // 短暂离开：计时照常；若恰好在离开期间到点，回来 1 分钟后提醒，不立刻催
            foreach (Behavior b in behaviors)
                if (b.NextDue < DateTime.Now)
                    b.NextDue = DateTime.Now.AddMinutes(1);
            SaveState();
            ScheduleCheck();
        }
    }

    void ShowGreeting()
    {
        if (mode != M_HIDDEN) return;
        current = -1;
        bubbleText = "";
        happyAction = "stretch";
        pendingHappy = true;
        StartEnter();
    }

    // 休息结束：所有提醒间隔从现在重新开始，不补发休息期间错过的
    void RestartTimers()
    {
        cycleStart = DateTime.Now;
        cyclePhase = 0;
        foreach (Behavior b in behaviors)
            b.NextDue = DateTime.Now.AddMinutes(b.IntervalMin);
        SaveState();
        ScheduleCheck();
        if (tray != null) tray.Text = NextInfo();
    }

    void EnsurePomodoroToday()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (pomodoroDate != today) { pomodoroDate = today; pomodoroToday = 0; }
    }

    void StartPomodoro(int minutes)
    {
        pomodoroEnd = DateTime.Now.AddMinutes(minutes);
        if (mode != M_HIDDEN) StartLeave();
        ScheduleCheck();
        if (tray != null) tray.Text = NextInfo();
    }

    void FinishPomodoro()
    {
        pomodoroEnd = DateTime.MinValue;
        EnsurePomodoroToday();
        pomodoroToday++;
        LogEvent("番茄钟完成", "今日第" + pomodoroToday + "个");
        SaveState();
        RestartTimers();
        if (!sessionLocked && mode == M_HIDDEN)
            ShowBigBreak("专注完成 · ");
        else if (!sessionLocked && (mode == M_MANUAL || mode == M_WAIT))
        {
            bigBreak = true;
            bubbleText = "专注完成 · " + BigBreakText();
            mode = M_WAIT;
            Render();
        }
    }

    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    double IdleMinutes()
    {
        try
        {
            LASTINPUTINFO info = new LASTINPUTINFO();
            info.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            if (!GetLastInputInfo(ref info)) return 0;
            uint idleMs = (uint)Environment.TickCount - info.dwTime;
            return idleMs / 60000.0;
        }
        catch { return 0; }
    }

    // 作息点：返回下一个作息时刻与台词，无则 MinValue
    DateTime NextSchedulePoint(out string text)
    {
        text = "";
        DateTime best = DateTime.MaxValue;
        string bestText = "";
        object[,] points = new object[,]
        {
            { schedLunch, schedLunchH, schedLunchM, "午休时间，休息一下" },
            { schedOffWork, schedOffH, schedOffM, "下班啦，活动活动" },
            { schedSleep, schedSleepH, schedSleepM, "该睡觉了" }
        };
        for (int i = 0; i < 3; i++)
        {
            if (!(bool)points[i, 0]) continue;
            DateTime t = DateTime.Today.AddHours((int)points[i, 1]).AddMinutes((int)points[i, 2]);
            if (t <= DateTime.Now) t = t.AddDays(1);
            if (t < best) { best = t; bestText = (string)points[i, 3]; }
        }
        if (best == DateTime.MaxValue) return DateTime.MinValue;
        text = bestText;
        return best;
    }

    Behavior WaterB()
    {
        foreach (Behavior b in behaviors) if (b.Name.Contains("水")) return b;
        return null;
    }
    Behavior KegelB()
    {
        foreach (Behavior b in behaviors) if (b.Name.Contains("提肛")) return b;
        return null;
    }
    bool IsCycleBehavior(Behavior b)
    {
        return b.Name.Contains("水") || b.Name.Contains("提肛") ||
               b.Name.Contains("活动") || b.Name.Contains("站");
    }
    bool SpecialMode { get { return DateTime.Now < specialUntil; } }
    bool SuppressKegel { get { return SpecialMode && safeNoKegel; } }
    bool SuppressWater { get { return SpecialMode && safeNoWater; } }
    bool SuppressEye { get { return SpecialMode && safeNoEye; } }

    int HealthScore()
    {
        double s = 0;
        Behavior w = WaterB();
        if (w != null)
        {
            EnsureToday(w);
            int goal = w.Goal > 0 ? w.Goal : 1600;
            s += 60.0 * Math.Min(1.0, (double)w.TodayTotal / goal);
        }
        Behavior k = KegelB();
        if (k != null)
        {
            EnsureToday(k);
            s += 40.0 * Math.Min(1.0, (double)k.TodayCount / Math.Max(1, kegelCap));
        }
        return (int)Math.Round(s);
    }

    bool IsRestDay(DateTime day)
    {
        string ds = day.ToString("yyyy-MM-dd");
        if (todayOverride.StartsWith(ds + ","))
            return todayOverride.EndsWith("rest");
        int dow = (int)day.DayOfWeek;   // 0周日 6周六
        if (workMode == 0) return dow == 0 || dow == 6;
        if (workMode == 1) return dow == singleRestDay;
        if (workMode == 3) return (customRestMask & (1 << dow)) != 0;
        // 大小周：锚点为某大周周一，按周数奇偶交替
        DateTime anchor;
        if (!DateTime.TryParse(bigWeekAnchor, out anchor)) return dow == 0 || dow == 6;
        DateTime monday = day.AddDays(-((dow + 6) % 7));
        int weeks = (int)((monday - anchor).TotalDays / 7);
        bool bigWeek = ((weeks % 2) + 2) % 2 == 0;
        return bigWeek ? dow == 0 : (dow == 0 || dow == 6);
    }
    bool TodayIsRest { get { return IsRestDay(DateTime.Today); } }

    void CreditXp()
    {
        if (TodayIsRest) return;   // 休息日完全不进入成长系统
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (xpDate != today) { xpDate = today; xpCreditedToday = 0; }
        int score = HealthScore();
        if (score > xpCreditedToday)
        {
            xpTotal += score - xpCreditedToday;
            xpCreditedToday = score;
        }
        if (score >= 80 && streakDate != today)
        {
            // 上一个工作日达成则续签，休息日跳过不断签
            DateTime prev = DateTime.Today.AddDays(-1);
            while (IsRestDay(prev)) prev = prev.AddDays(-1);
            streak = streakDate == prev.ToString("yyyy-MM-dd") ? streak + 1 : 1;
            streakDate = today;
        }
        SaveState();
    }

    int Level { get { return 1 + xpTotal / 500; } }

    string BigBreakText()
    {
        Behavior w = WaterB();
        Behavior k = KegelB();
        bool needWater = !SuppressWater && (w == null || w.Goal <= 0 || w.TodayTotal < w.Goal);
        bool needKegel = !SuppressKegel && k != null && k.TodayCount < kegelCap;
        if (needWater && needKegel) return "起身活动：喝" + bigWaterMl + "ml + 提肛1组，双击我打卡";
        if (needWater) return "起身活动：喝" + bigWaterMl + "ml，双击我打卡";
        if (needKegel) return "起身活动 + 提肛1组，双击我打卡";
        return "起身活动一下，双击我打卡";
    }

    string RestGreeting()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (TodayIsRest && restGreetedDate != today)
        {
            restGreetedDate = today;
            SaveState();
            return "今天休息，请好好休息 · ";
        }
        return "";
    }

    void ShowBigBreak(string prefix)
    {
        bigBreak = true;
        current = -1;
        bubbleText = RestGreeting() + prefix + BigBreakText();
        StartEnter();
    }

    void ShowMicro(bool withSip)
    {
        current = -1;
        if (withSip)
        {
            Behavior w = WaterB();
            if (w != null && (w.Goal <= 0 || w.TodayTotal < w.Goal))
            {
                EnsureToday(w);
                w.TodayTotal += sipMl;
                w.TodayCount++;
                CreditXp();
                LogEvent("微休息小口", "+" + sipMl + "ml");
                bubbleText = "看远处20秒，顺手喝口水（+" + sipMl + "ml）";
            }
            else bubbleText = "看远处20秒，眨眨眼";
        }
        else bubbleText = "看远处20秒，眨眨眼";
        bubbleText = RestGreeting() + bubbleText;
        pendingMicro = true;
        StartEnter();
    }
    bool pendingMicro = false;

    // 左键一键打卡：喝水+提肛+眼睛，奖励跳一下；满分后空翻庆祝
    public void ShowKeyCatMenu(Control c, Point p)
    {
        BuildMenu(petMenu, true);
        petMenu.Show(c, p);
    }

    void AnchorToKeyCat()
    {
        if (keyCat != null)
        {
            keyCat.SavedPos = keyCat.Location;
            keyCat.HasSavedPos = true;
            restPos = keyCat.Location;
            keyCat.Hide();
        }
    }

    public void PerformParachute()
    {
        AnchorToKeyCat();
        EnsureSprites();
        bubbleText = "";
        current = -1;
        Location = new Point(restPos.X, restPos.Y - 220);
        Visible = true;
        TopMost = true;
        mode = M_PARA;
        animTick = 0;
        animTimer.Start();
        Render();
    }

    public void PerformInteraction(string action, string bubble)
    {
        AnchorToKeyCat();
        EnsureSprites();
        happyAction = action;
        bubbleText = bubble;
        current = -1;
        Location = restPos;
        Visible = true;
        TopMost = true;
        mode = M_HAPPY;
        animTick = 0;
        animTimer.Start();
        Render();
    }

    public void KeyCatBehaviorCheckin(string keyword)
    {
        for (int i = 0; i < behaviors.Count; i++)
        {
            if (behaviors[i].Name.Contains(keyword) ||
                (keyword == "活动" && behaviors[i].Name.Contains("站")))
            {
                AnchorToKeyCat();
                bool countOnly = behaviors[i].Name.Contains("提肛") ||
                                 behaviors[i].Name.Contains("活动") ||
                                 behaviors[i].Name.Contains("站");
                CompleteBehavior(i, countOnly ? 1 : behaviors[i].Amount);
                return;
            }
        }
    }

    public void KeyCatCheckin()
    {
        CombinedCheckin();
        if (keyCat != null)
        {
            keyCat.ReminderText = bubbleText;
            keyCat.ReminderUntil = DateTime.Now.AddSeconds(4);
        }
        mode = M_HIDDEN;
        Hide();
    }

    void CombinedCheckin()
    {
        bigBreak = false;
        Behavior w = WaterB();
        if (!SuppressWater && w != null && (w.Goal <= 0 || w.TodayTotal < w.Goal))
        {
            EnsureToday(w);
            w.TodayTotal += bigWaterMl;
            w.TodayCount++;
        }
        Behavior k = KegelB();
        if (!SuppressKegel && k != null && k.TodayCount < kegelCap)
        {
            EnsureToday(k);
            k.TodayTotal += 1;
            k.TodayCount++;
        }
        CreditXp();
        LogEvent("大休息打卡", "健康分" + HealthScore());
        int score = HealthScore();
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        if (score >= 100 && celebratedDate != today)
        {
            celebratedDate = today;
            bubbleText = "今日任务全完成！连续第" + Math.Max(1, streak) + "天";
            happyAction = "flip";
        }
        else
        {
            bubbleText = "打卡成功 · 健康分" + score;
            happyAction = "jump3";
        }
        cycleStart = DateTime.Now;
        cyclePhase = 0;
        mode = M_HAPPY;
        animTick = 0;
        animTimer.Start();
        SaveState();
        Render();
    }

    void ScheduleCheck()
    {
        if (checkTimer == null) return;
        DateTime next = DateTime.MaxValue;
        foreach (Behavior b in behaviors)
            if (b.NextDue < next) next = b.NextDue;
        if (pauseUntil > DateTime.Now && pauseUntil < next) next = pauseUntil;
        if (pomodoroEnd > DateTime.Now && pomodoroEnd < next) next = pomodoroEnd;
        if (cycleMode == 0 && cycleStart != DateTime.MinValue && cyclePhase < 3)
        {
            DateTime phaseAt = cycleStart.AddMinutes(cyclePhase == 0 ? cycleEyeMin : cyclePhase == 1 ? cycleSipMin : cycleBigMin);
            if (phaseAt > DateTime.Now && phaseAt < next) next = phaseAt;
        }
        string schedText;
        DateTime sp = NextSchedulePoint(out schedText);
        if (sp > DateTime.Now && sp < next) next = sp;
        double ms = (next - DateTime.Now).TotalMilliseconds;
        if (ms < 1000) ms = 1000;
        if (ms > 60000) ms = 60000;
        checkTimer.Interval = (int)ms;
        checkTimer.Start();
        ApplyKeyCat();
    }

    DateTime configMtime = DateTime.MinValue;

    void OnCheck(object sender, EventArgs e)
    {
        // 配置文件变了才重读（后台不做无谓 IO）
        try
        {
            DateTime mt = File.GetLastWriteTime(BehaviorPath);
            if (mt != configMtime)
            {
                configMtime = mt;
                ReloadBehaviorsKeepingState();
            }
        }
        catch { }
        tray.Text = NextInfo();
        if (pomodoroEnd != DateTime.MinValue && DateTime.Now >= pomodoroEnd)
            FinishPomodoro();
        string schedText2;
        DateTime sp2 = NextSchedulePoint(out schedText2);
        // 作息点刚过（2 分钟内）且未触发过则提醒
        foreach (object[] pt in new object[][]
        {
            new object[] { schedLunch, schedLunchH, schedLunchM, "午休时间，休息一下" },
            new object[] { schedOffWork, schedOffH, schedOffM, "下班啦，活动活动" },
            new object[] { schedSleep, schedSleepH, schedSleepM, "该睡觉了" }
        })
        {
            if (!(bool)pt[0]) continue;
            DateTime t = DateTime.Today.AddHours((int)pt[1]).AddMinutes((int)pt[2]);
            string mark = t.ToString("yyyy-MM-dd HH:mm");
            if (DateTime.Now >= t && DateTime.Now < t.AddMinutes(2) &&
                lastSchedFired != mark && !sessionLocked &&
                pomodoroEnd == DateTime.MinValue && mode == M_HIDDEN)
            {
                lastSchedFired = mark;
                current = -1;
                bubbleText = (string)pt[3];
                happyAction = "stretch";
                pendingHappy = true;
                StartEnter();
                break;
            }
        }
        bool idleAway = idleThresholdMin > 0 && IdleMinutes() >= idleThresholdMin;
        // 健康周期引擎
        if (cycleMode == 0 && !sessionLocked && pomodoroEnd == DateTime.MinValue &&
            mode == M_HIDDEN && !idleAway && !IsFullscreenAppActive() &&
            DateTime.Now >= pauseUntil)
        {
            if (cycleStart == DateTime.MinValue) { cycleStart = DateTime.Now; cyclePhase = 0; }
            double elapsed = (DateTime.Now - cycleStart).TotalMinutes;
            if (cyclePhase == 0 && elapsed >= cycleEyeMin)
            {
                cyclePhase = 1;
                if (!SuppressEye) ShowMicro(false);
            }
            else if (cyclePhase == 1 && elapsed >= cycleSipMin)
            {
                cyclePhase = 2;
                if (SuppressEye)
                {
                    if (!SuppressWater) { Behavior w2 = WaterB(); if (w2 != null && (w2.Goal <= 0 || w2.TodayTotal < w2.Goal)) { EnsureToday(w2); w2.TodayTotal += sipMl; w2.TodayCount++; CreditXp(); } }
                }
                else ShowMicro(!SuppressWater);
            }
            else if (cyclePhase == 2 && elapsed >= cycleBigMin) { cyclePhase = 3; ShowBigBreak(""); }
        }
        if (!sessionLocked && pomodoroEnd == DateTime.MinValue && !idleAway &&
            mode == M_HIDDEN && DateTime.Now >= pauseUntil && !IsFullscreenAppActive())
        {
            for (int i = 0; i < behaviors.Count; i++)
            {
                if (IsCycleBehavior(behaviors[i])) continue;
                if (DateTime.Now >= behaviors[i].NextDue)
                {
                    ShowReminder(i);
                    break;
                }
            }
        }
        ScheduleCheck();
    }

    void ShowReminder(int idx)
    {
        current = idx;
        bubbleText = behaviors[idx].RemindText;
        StartEnter();
    }

    void ShowManual()
    {
        // 手动唤醒：陪打工模式下也切回原形态出现
        current = -1;
        bubbleText = "";
        if (keyCat != null) keyCat.Hide();
        forceShow = true;
        StartEnter();
        forceShow = false;
    }

    bool forceShow = false;

    void StartEnter()
    {
        if (showKeys && keyCat != null && !forceShow)
        {
            // 陪打工模式：原角色不出现，提醒显示在趴姿角色头顶
            keyCat.ReminderText = bubbleText;
            keyCat.ReminderUntil = DateTime.Now.AddMinutes(3);
            return;
        }
        EnsureSprites();
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass =
            System.Diagnostics.ProcessPriorityClass.Normal; } catch { }
        mode = M_IN;
        animTick = 0;
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Right + 4, restPos.Y);
        Visible = true;
        TopMost = true;
        Render();
        animTimer.Start();
    }

    void StartLeave()
    {
        if (mode == M_HIDDEN || mode == M_OUT) return;
        mode = M_OUT;
        animTick = 0;
        Location = restPos;
        animTimer.Start();
    }

    void FinishLeave()
    {
        animTimer.Stop();
        Visible = false;
        mode = M_HIDDEN;
        current = -1;
        SaveState();
        ReleaseSprites();
        TrimMemory();
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass =
            System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch { }
        ScheduleCheck();
        if (showKeys && keyCat != null)
        {
            if (keyCat.HasSavedPos) keyCat.Location = keyCat.SavedPos;
            keyCat.Show();
        }
    }

    void CompleteBehavior(int idx, int amount)
    {
        Behavior b = behaviors[idx];
        EnsureToday(b);
        bool wasBelowGoal = b.Goal <= 0 || b.TodayTotal < b.Goal;
        b.TodayTotal += amount;
        b.TodayCount++;
        b.NextDue = DateTime.Now.AddMinutes(b.IntervalMin);
        CreditXp();
        LogEvent(b.Name, "+" + amount + b.Unit);
        if (b.Name.Contains("提肛"))
            bubbleText = b.DoneText + " · 今日" + b.TodayCount + "/" + kegelCap + "次";
        else if (b.Name.Contains("活动") || b.Name.Contains("站"))
            bubbleText = b.DoneText + " · 今日" + b.TodayCount + "次";
        else if (b.Goal > 0 && wasBelowGoal && b.TodayTotal >= b.Goal)
            bubbleText = "今日" + b.Name + "目标达成！";
        else if (b.Goal > 0)
            bubbleText = b.DoneText + " · " + b.TodayTotal + "/" + b.Goal + b.Unit;
        else
            bubbleText = b.DoneText + " · 今日" + b.TodayTotal + b.Unit;
        happyAction = b.Name.Contains("提肛") ? "jump" : b.Action;
        string todayStr = DateTime.Today.ToString("yyyy-MM-dd");
        if (HealthScore() >= 100 && celebratedDate != todayStr)
        {
            celebratedDate = todayStr;
            bubbleText = "今日任务全完成！连续第" + Math.Max(1, streak) + "天";
            happyAction = "flip";
        }
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        circleCenter = new Point(
            Math.Min(restPos.X, wa.Right - Width - 140),
            Math.Max(wa.Top + 10, restPos.Y - 46));
        if (mode == M_HIDDEN)
        {
            // 从托盘菜单打卡：她出来表演一下再回去
            EnsureSprites();
            current = idx;
            mode = M_IN;
            animTick = 0;
            Location = new Point(wa.Right + 4, restPos.Y);
            Visible = true;
            TopMost = true;
            animTimer.Start();
            // 入场后直接进开心动作
            pendingHappy = true;
        }
        else
        {
            mode = M_HAPPY;
            animTick = 0;
            animTimer.Start();
        }
        SaveState();
        Render();
    }

    bool pendingHappy = false;

    void Snooze()
    {
        if (current >= 0)
            behaviors[current].NextDue = DateTime.Now.AddMinutes(10);
        bubbleText = "好，10 分钟后再来";
        happyAction = "none";
        mode = M_HAPPY;
        animTick = 0;
        animTimer.Start();
        SaveState();
        Render();
    }

    void OnAnim(object sender, EventArgs e)
    {
        animTick++;
        if (showKeys && mode != M_HIDDEN && mode != M_HAPPY)
        {
            for (int vk = 8; vk < 256; vk++)
            {
                if ((GetAsyncKeyState(vk) & 1) != 0)
                {
                    string kn = KeyName(vk);
                    if (kn.Length > 0 && kn != lastKeyText)
                    {
                        lastKeyText = kn;
                        bubbleText = "⌨ " + kn;
                        Render();
                    }
                    break;
                }
            }
        }
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        if (mode == M_IN)
        {
            double p = Math.Min(1.0, animTick / 20.0);
            double ease = 1 - Math.Pow(1 - p, 3);
            int fromX = wa.Right + 4;
            Location = new Point((int)(fromX + (restPos.X - fromX) * ease), restPos.Y);
            Render();
            if (p >= 1.0)
            {
                if (pendingMicro)
                {
                    pendingMicro = false;
                    mode = M_MICRO;
                    animTick = 0;
                }
                else if (pendingHappy)
                {
                    pendingHappy = false;
                    mode = M_HAPPY;
                    animTick = 0;
                }
                else
                {
                    mode = (current >= 0 || bigBreak) ? M_WAIT : M_MANUAL;
                }
                Render();
            }
        }
        else if (mode == M_OUT)
        {
            double p = Math.Min(1.0, animTick / 18.0);
            double ease = p * p;
            int toX = wa.Right + 4;
            Location = new Point((int)(restPos.X + (toX - restPos.X) * ease), restPos.Y);
            Render();
            if (p >= 1.0) FinishLeave();
        }
        else if (mode == M_HAPPY)
        {
            int total = happyAction == "circle" ? 142 : happyAction == "drink" ? 72 : happyAction == "stretch" ? 54 : happyAction == "jump" ? 38 : happyAction == "jump3" ? 110 : happyAction == "flip" ? 160 : happyAction == "dizzy" ? 100 : happyAction == "landed" ? 40 : (happyAction == "bath" || happyAction == "feed") ? 90 : happyAction == "rope" ? 120 : 42;
            if (happyAction == "circle" && animTick <= 116)
            {
                double ang = animTick / 116.0 * Math.PI * 4;
                Location = new Point(
                    circleCenter.X + (int)(Math.Cos(ang) * 118),
                    circleCenter.Y + (int)(Math.Sin(ang) * 42));
            }
            else if (happyAction == "circle")
            {
                Location = restPos;
            }
            Render();
            if (animTick >= total)
            {
                Location = restPos;
                StartLeave();
            }
        }
        else if (mode == M_PARA)
        {
            int sway = (int)(Math.Sin(animTick / 14.0) * 26);
            int ny = Location.Y + 2;
            if (ny >= restPos.Y)
            {
                Location = restPos;
                bubbleText = "安全落地！";
                if (showKeys && keyCat != null)
                {
                    mode = M_HAPPY;
                    happyAction = "landed";
                    animTick = 0;
                }
                else mode = M_MANUAL;
                Render();
            }
            else
            {
                Location = new Point(restPos.X + sway, ny);
                Render();
            }
        }
        else if (mode == M_MICRO)
        {
            if (animTick >= 850) StartLeave();
        }
        else if (mode == M_WAIT || mode == M_MANUAL)
        {
            PollCircle();
            if (hovering)
            {
                hoverTick++;
                if (hoverTick == 34) showQuick = true;
                Render();
            }
        }
        else
        {
            animTimer.Stop();
        }
    }

    // ---------- 交互：左键拖动，双击让她回去，右键菜单 ----------
    List<int> QuickActions()
    {
        List<int> list = new List<int>();
        for (int i = 0; i < behaviors.Count; i++)
            if (behaviors[i].Name.Contains("水")) list.Add(i);
        for (int i = 0; i < behaviors.Count; i++)
            if (behaviors[i].Name.Contains("提肛")) list.Add(i);
        for (int i = 0; i < behaviors.Count; i++)
            if (behaviors[i].Name.Contains("活动") || behaviors[i].Name.Contains("站")) list.Add(i);
        for (int i = 0; i < behaviors.Count; i++)
            if (!IsCycleBehavior(behaviors[i])) list.Add(i);
        list.Add(-1);   // 洗澡
        list.Add(-2);   // 喂小鱼干
        list.Add(-3);   // 跳绳
        return list;
    }

    void OnMouseDown(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (showQuick && e.Y >= Height - 38)
            {
                List<int> acts = QuickActions();
                int barW = acts.Count * 36;
                int x0 = (Width - barW) / 2;
                int idx = (e.X - x0) / 36;
                if (idx >= 0 && idx < acts.Count && acts[idx] < 0)
                {
                    showQuick = false;
                    happyAction = acts[idx] == -1 ? "bath" : acts[idx] == -2 ? "feed" : "rope";
                    bubbleText = acts[idx] == -1 ? "泡泡浴~" : acts[idx] == -2 ? "小鱼干！" : "跳绳啦！";
                    mode = M_HAPPY;
                    animTick = 0;
                    animTimer.Start();
                    Render();
                    return;
                }
                if (idx >= 0 && idx < acts.Count)
                {
                    Behavior b = behaviors[acts[idx]];
                    bool countOnly = b.Name.Contains("提肛") || b.Name.Contains("活动") ||
                                     b.Name.Contains("站");
                    showQuick = false;
                    CompleteBehavior(acts[idx], countOnly ? 1 : b.Amount);
                    return;
                }
            }
            dragging = true; moved = false;
            downPos = e.Location; dragOffset = e.Location;
        }
    }

    void PollCircle()
    {
        if (!dragging && (mode == M_WAIT || mode == M_MANUAL) && Visible)
        {
            Point cur = Cursor.Position;
            double cx = Location.X + Width / 2.0;
            double cy = Location.Y + Height - 38 - PetH / 2.0;
            double dist = Math.Sqrt((cur.X - cx) * (cur.X - cx) + (cur.Y - cy) * (cur.Y - cy));
            if (dist > 160) { lastMouseAngle = double.NaN; angleAccum = 0; return; }
            double ang = Math.Atan2(cur.Y - cy, cur.X - cx);
            if (!double.IsNaN(lastMouseAngle))
            {
                double d = ang - lastMouseAngle;
                while (d > Math.PI) d -= 2 * Math.PI;
                while (d < -Math.PI) d += 2 * Math.PI;
                if ((DateTime.Now - angleStart).TotalSeconds > 3)
                {
                    angleAccum = 0;
                    angleStart = DateTime.Now;
                }
                angleAccum += Math.Abs(d);
                if (angleAccum > 4 * Math.PI)   // 3秒内绕满2圈
                {
                    angleAccum = 0;
                    happyAction = "dizzy";
                    bubbleText = "";
                    mode = M_HAPPY;
                    animTick = 0;
                    animTimer.Start();
                    Render();
                }
            }
            lastMouseAngle = ang;
        }
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (dragging)
        {
            if (Math.Abs(e.X - downPos.X) + Math.Abs(e.Y - downPos.Y) > 5) moved = true;
            if (moved && (mode == M_WAIT || mode == M_MANUAL))
                Location = new Point(Location.X + e.X - dragOffset.X,
                                     Location.Y + e.Y - dragOffset.Y);
        }
    }

    void OnMouseUp(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        dragging = false;
        if (moved)
        {
            if (Location.Y < restPos.Y - 80 && (mode == M_WAIT || mode == M_MANUAL))
            {
                // 拽得够高：开降落伞慢慢晃着落回原位
                mode = M_PARA;
                animTick = 0;
                bubbleText = "";
                showQuick = false;
                animTimer.Start();
                Render();
            }
            else
            {
                restPos = Location;
                hasPos = true;
                SaveState();
            }
        }
        // 大休息打卡走双击，单击不触发
    }

    void OnDoubleClick(object sender, MouseEventArgs e)
    {
        // 双击 = 喝水+提肛一键打卡，连跳三下（休息日照常记数，经验冻结）
        if (mode == M_WAIT || mode == M_MANUAL) CombinedCheckin();
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x0084;
        const int HTTRANSPARENT = -1;
        if (m.Msg == WM_NCHITTEST && canvas != null)
        {
            int x = (short)(m.LParam.ToInt32() & 0xFFFF);
            int y = (short)((m.LParam.ToInt32() >> 16) & 0xFFFF);
            Point p = PointToClient(new Point(x, y));
            if (p.X >= 0 && p.Y >= 0 && p.X < canvas.Width && p.Y < canvas.Height)
            {
                if (canvas.GetPixel(p.X, p.Y).A < 16)
                {
                    m.Result = (IntPtr)HTTRANSPARENT;
                    return;
                }
            }
        }
        base.WndProc(ref m);
    }

    // ---------- 绘制 ----------
    void Render()
    {
        if (!Visible) return;
        Bitmap bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

    Bitmap spr = sprFront;
            if (mode == M_IN) spr = (animTick / 5) % 2 == 0 ? sprWalk : sprFront;
            else if (mode == M_OUT) spr = sprBack;
            else if (mode == M_HAPPY && happyAction == "none") spr = sprHappy;
            else if (mode == M_HAPPY && happyAction == "circle" && animTick > 116) spr = sprStretch;
            else if (mode == M_HAPPY && happyAction == "stretch") spr = sprStretch;

            int petX = (Width - spr.Width) / 2;
            int petY = Height - PetH - 38;

            if (mode == M_PARA)
            {
                int swayTilt = (int)(Math.Sin(animTick / 14.0) * 8);
                g.DrawImage(sprPara, (Width - sprPara.Width) / 2 + swayTilt, petY, sprPara.Width, PetH);
            }
            else if (mode == M_HAPPY && (happyAction == "bath" || happyAction == "feed" || happyAction == "dizzy" || happyAction == "rope"))
            {
                Bitmap frame = happyAction == "bath" ? sprBath
                    : happyAction == "feed" ? sprFeed
                    : happyAction == "rope"
                        ? new Bitmap[] { sprRope, sprRope2, sprRope3, sprRope2 }[(animTick / 8) % 4]
                        : sprDizzy;
                if (happyAction == "dizzy")
                {
                    float tilt = (float)(Math.Sin(animTick / 7.0) * 14);
                    System.Drawing.Drawing2D.GraphicsState st = g.Save();
                    g.TranslateTransform(Width / 2f, petY + PetH);
                    g.RotateTransform(tilt);
                    g.DrawImage(frame, -frame.Width / 2, -PetH, frame.Width, PetH);
                    g.Restore(st);
                }
                else
                {
                    int wob = (int)(Math.Sin(animTick / 10.0) * 3);
                    g.DrawImage(frame, (Width - frame.Width) / 2 + wob, petY, frame.Width, PetH);
                }
            }
            else if (mode == M_HAPPY && (happyAction == "jump" || happyAction == "jump3" || happyAction == "flip"))
            {
                Bitmap frame;
                double lift;
                if (happyAction == "jump")
                {
                    frame = sprJump;
                    lift = Math.Sin(Math.Min(1.0, animTick / 38.0) * Math.PI);
                }
                else if (happyAction == "jump3")
                {
                    frame = sprJump;
                    lift = Math.Abs(Math.Sin(Math.Min(1.0, animTick / 110.0) * Math.PI * 3));
                }
                else if (animTick < 34) { frame = sprFlip1; lift = animTick / 34.0 * 0.8; }
                else if (animTick < 68) { frame = sprFlip2; lift = 0.8 + Math.Sin((animTick - 34) / 34.0 * Math.PI) * 0.35; }
                else if (animTick < 92) { frame = sprFlip3; lift = Math.Max(0, 0.8 - (animTick - 68) / 24.0 * 0.8); }
                else
                {
                    frame = sprJump;
                    double hp = (animTick - 92) / 68.0;
                    lift = Math.Abs(Math.Sin(hp * Math.PI * 3)) * 0.55;
                }
                int yOff = (int)(lift * PetH * 0.38);
                g.DrawImage(frame, (Width - frame.Width) / 2, petY - yOff, frame.Width, PetH);
            }
            else if (mode == M_HAPPY && happyAction == "drink")
            {
                // 整帧喝水动作：捧杯帧 + 微微后仰律动，结尾开心帧
                double p = Math.Min(1.0, animTick / 72.0);
                Bitmap frame = p > 0.82 ? sprHappy : sprDrink;
                double sway = p <= 0.82 ? Math.Sin(p / 0.82 * Math.PI * 3) : 0;
                float tilt = -(float)(2 + sway * 2.5);
                Matrix oldM = g.Transform;
                g.TranslateTransform(Width / 2f, petY + PetH);
                g.RotateTransform(tilt);
                g.DrawImage(frame, -frame.Width / 2, -PetH, frame.Width, PetH);
                g.Transform = oldM;
            }
            else if (mode == M_HAPPY && happyAction == "circle" && animTick <= 116)
            {
                double ang = animTick / 116.0 * Math.PI * 4;
                double dx = -Math.Sin(ang) * 118;
                double dy = Math.Cos(ang) * 42;
                double depth = Math.Sin(ang);
                double scale = 0.90 + depth * 0.20;
    Bitmap raw;
                bool flip = false;
                if (Math.Abs(dy) > Math.Abs(dx) * 0.85)
                {
                    raw = dy > 0 ? ((animTick / 6) % 2 == 0 ? rawWalk : rawFront) : rawBack;
                }
                else
                {
                    raw = rawSide;
                    flip = dx > 0;
                }
                int h = (int)Math.Round(PetH * scale);
                int w = (int)Math.Round(raw.Width * (double)h / raw.Height);
                int x = (Width - w) / 2;
                int y = Height - 38 - h;
                if (flip)
                {
                    Matrix oldM = g.Transform;
                    g.TranslateTransform(Width, 0);
                    g.ScaleTransform(-1, 1);
                    g.DrawImage(raw, x, y, w, h);
                    g.Transform = oldM;
                }
                else
                {
                    g.DrawImage(raw, x, y, w, h);
                }
            }
            else if ((mode == M_WAIT || mode == M_MANUAL) && hovering)
            {
                double br = Math.Sin(hoverTick / 22.0);
                int bh = (int)Math.Round(PetH * (1 + br * 0.028));
                int bw = (int)Math.Round(spr.Width * (1 - br * 0.014));
                g.DrawImage(spr, (Width - bw) / 2, Height - 38 - bh, bw, bh);
            }
            else
            {
                g.DrawImage(spr, petX, petY, spr.Width, PetH);
            }

            bool circling = mode == M_HAPPY && happyAction == "circle" && animTick <= 116;
            if (mode != M_IN && mode != M_OUT && !circling && bubbleText.Length > 0)
                DrawBubble(g, Width / 2, Math.Max(4, petY - 52), bubbleText);
            if (showQuick && (mode == M_WAIT || mode == M_MANUAL))
            {
                List<int> acts = QuickActions();
                int barW = acts.Count * 36;
                int x0 = (Width - barW) / 2;
                int y0 = Height - 36;
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(210, 255, 255, 255)))
                using (Pen border = new Pen(Color.FromArgb(160, 120, 140, 170)))
                {
                    Rectangle bar = new Rectangle(x0 - 4, y0 - 2, barW + 8, 34);
                    g.FillRectangle(bg, bar);
                    g.DrawRectangle(border, bar);
                }
                for (int i = 0; i < acts.Count; i++)
                {
                    Bitmap icon;
                    if (acts[i] == -1) icon = sprBath;
                    else if (acts[i] == -2) icon = sprFeed;
                    else if (acts[i] == -3) icon = sprRope;
                    else
                    {
                    Behavior b = behaviors[acts[i]];
                    icon = b.Name.Contains("水") ? sprDrink
                        : b.Name.Contains("提肛") ? sprJump
                        : (b.Name.Contains("活动") || b.Name.Contains("站")) ? sprStretch
                        : sprHappy;
                    }
                    if (icon != null)
                        g.DrawImage(icon, x0 + i * 36 + 3, y0, 30, 30);
                }
            }
        }
        if (canvas != null) canvas.Dispose();
        canvas = bmp;
        PushLayered(bmp);
    }

    void DrawBubble(Graphics g, float cx, float y, string text)
    {
        using (Font font = new Font("Microsoft YaHei", 11f, FontStyle.Bold))
        {
            SizeF ts = g.MeasureString(text, font);
            float w = ts.Width + 24, h = ts.Height + 13;
            float x = cx - w / 2;
            if (x < 2) x = 2;
            if (x + w > Width - 2) x = Width - 2 - w;
            using (GraphicsPath p = RoundedRect(x, y, w, h, 11))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(140, 185, 230), 1.6f))
                    g.DrawPath(pen, p);
            }
            PointF[] tail = new PointF[]
            {
                new PointF(cx - 7, y + h - 1),
                new PointF(cx + 7, y + h - 1),
                new PointF(cx, y + h + 9)
            };
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
                g.FillPolygon(b, tail);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(45, 85, 135)))
                g.DrawString(text, font, b, x + 12, y + 6);
        }
    }

    static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        GraphicsPath p = new GraphicsPath();
        p.AddArc(x, y, r * 2, r * 2, 180, 90);
        p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
        p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
        p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------- UpdateLayeredWindow（DIB section，颜色不失真） ----------
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pptDst,
        ref Size psize, IntPtr hdcSrc, ref Point pprSrc, int crKey,
        ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage,
        out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [StructLayout(LayoutKind.Sequential)]
    struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    void PushLayered(Bitmap bmp)
    {
        IntPtr screenDC = GetDC(IntPtr.Zero);
        IntPtr memDC = CreateCompatibleDC(screenDC);
        BITMAPINFO bmi = new BITMAPINFO();
        bmi.biSize = Marshal.SizeOf(typeof(BITMAPINFO));
        bmi.biWidth = bmp.Width;
        bmi.biHeight = -bmp.Height;
        bmi.biPlanes = 1;
        bmi.biBitCount = 32;
        bmi.biCompression = 0;
        IntPtr bits;
        IntPtr hBmp = CreateDIBSection(screenDC, ref bmi, 0, out bits, IntPtr.Zero, 0);
        if (hBmp != IntPtr.Zero)
        {
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int bytes = Math.Abs(data.Stride) * bmp.Height;
            byte[] buf = new byte[bytes];
            Marshal.Copy(data.Scan0, buf, 0, bytes);
            bmp.UnlockBits(data);
            Marshal.Copy(buf, 0, bits, bytes);

            IntPtr old = SelectObject(memDC, hBmp);
            Size size = new Size(bmp.Width, bmp.Height);
            Point src = new Point(0, 0);
            Point dst = Location;
            BLENDFUNCTION blend = new BLENDFUNCTION();
            blend.BlendOp = 0;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = 1;
            UpdateLayeredWindow(Handle, screenDC, ref dst, ref size, memDC, ref src, 0, ref blend, 2);
            SelectObject(memDC, old);
            DeleteObject(hBmp);
        }
        DeleteDC(memDC);
        ReleaseDC(IntPtr.Zero, screenDC);
    }

    // ---------- 全屏检测 ----------
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    struct RECT { public int Left, Top, Right, Bottom; }

    bool IsFullscreenAppActive()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle) return false;
            StringBuilder sb = new StringBuilder(64);
            GetClassName(fg, sb, 64);
            string cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false;
            RECT rc;
            if (!GetWindowRect(fg, out rc)) return false;
            Rectangle bounds = Screen.FromHandle(fg).Bounds;
            return rc.Left <= bounds.Left && rc.Top <= bounds.Top &&
                   rc.Right >= bounds.Right && rc.Bottom >= bounds.Bottom;
        }
        catch { return false; }
    }
}




// ---------- 陪打工小窗：趴着呼吸+眨眼，按键时尾巴抬起，气泡显示最后两个按键 ----------
class KeyCatForm : Form
{
    Bitmap proneBmp, blinkBmp, tailUpBmp, proneDizzyBmp;
    System.Windows.Forms.Timer timer;
    int pressTick = 0;
    int dizzyTick = 0;
    string hoverLabel = "";
    bool[] downState = new bool[256];
    string lastKey1 = "", lastKey2 = "";
    DateTime lastKeyAt = DateTime.MinValue;
    Point dragOffset;
    bool dragging = false;
    bool hovering = false;
    int hoverTick = 0;
    double circleAccum = 0;
    double lastAngle = double.NaN;
    long circleStart = 0;
    Bitmap iconBath, iconFeed, iconRope, iconDrink, iconJump, iconStretch;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pptDst,
        ref Size psize, IntPtr hdcSrc, ref Point pprSrc, int crKey,
        ref BLENDFUNCTION pblend, int dwFlags);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool DeleteDC(IntPtr hdc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool DeleteObject(IntPtr hObject);
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    static extern IntPtr GetDC(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage,
        out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
            return cp;
        }
    }

    public string ReminderText = "";
    public Point SavedPos;
    public bool HasSavedPos = false;
    public DateTime ReminderUntil = DateTime.MinValue;
    PetForm owner;

    public KeyCatForm(PetForm ownerForm)
    {
        owner = ownerForm;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(150, 128);
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Right - Width - 20, wa.Bottom - Height - 20);
        SavedPos = Location;
        proneBmp = LoadRes("frame_prone.png");
        blinkBmp = LoadRes("frame_prone_blink.png");
        tailUpBmp = LoadRes("frame_prone_tailup.png");
        proneDizzyBmp = LoadRes("frame_prone_dizzy.png");
        iconBath = LoadRes("frame_bath.png");
        iconFeed = LoadRes("frame_feed.png");
        iconRope = LoadRes("frame_rope.png");
        iconDrink = LoadRes("frame_drink.png");
        iconJump = LoadRes("frame_jump.png");
        iconStretch = LoadRes("frame_stretch.png");
        timer = new System.Windows.Forms.Timer();
        timer.Interval = 50;
        timer.Tick += OnTick;
        timer.Start();
        MouseDown += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { dragging = true; dragOffset = e.Location; }
            if (e.Button == MouseButtons.Right) owner.ShowKeyCatMenu(this, e.Location);
        };
        MouseEnter += delegate { hovering = true; hoverTick = 0; };
        MouseLeave += delegate { hovering = false; };
        MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (dragging)
            {
                Location = new Point(Location.X + e.X - dragOffset.X,
                                     Location.Y + e.Y - dragOffset.Y);
                Render();
                return;
            }
            // 悬停图标识别
            hoverLabel = "";
            if (hoverTick >= 20 && e.Y >= Height - 38)
            {
                string[] names = new string[] { "喝水打卡", "提肛打卡", "活动打卡", "洗澡", "喂小鱼干", "跳绳" };
                int iw2 = 24;
                int x02 = (Width - iw2 * 6) / 2;
                int idx2 = (e.X - x02) / iw2;
                if (idx2 >= 0 && idx2 < 6 && e.X >= x02) hoverLabel = names[idx2];
            }
            // 鼠标绕她转圈：2圈内触发晕（切回原形态）
            double ang = Math.Atan2(e.Y - Height / 2.0, e.X - Width / 2.0);
            long now = DateTime.Now.Ticks;
            if (!double.IsNaN(lastAngle))
            {
                double d = ang - lastAngle;
                if (d > Math.PI) d -= Math.PI * 2;
                if (d < -Math.PI) d += Math.PI * 2;
                if (circleAccum == 0) circleStart = now;
                circleAccum += d;
                if (Math.Abs(circleAccum) >= Math.PI * 4 &&
                    now - circleStart < 30000000)
                {
                    circleAccum = 0;
                    dizzyTick = 50;
                    return;
                }
                if (now - circleStart >= 30000000) circleAccum = 0;
            }
            lastAngle = ang;
        };
        int dragStartY = 0;
        MouseDown += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) dragStartY = Location.Y;
        };
        MouseUp += delegate
        {
            if (dragging && Location.Y < dragStartY - 80)
                owner.PerformParachute();
            else if (dragging)
            {
                SavedPos = Location;
                HasSavedPos = true;
            }
            dragging = false;
        };
        MouseDoubleClick += delegate { owner.KeyCatCheckin(); };
        MouseClick += delegate(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || hoverTick < 20) return;
            // 悬停图标区：底部三图标
            int iw = 24;
            int x0 = (Width - iw * 6) / 2;
            if (e.Y < Height - 38) return;
            int idx = (e.X - x0) / iw;
            if (idx == 0) owner.KeyCatBehaviorCheckin("水");
            else if (idx == 1) owner.KeyCatBehaviorCheckin("提肛");
            else if (idx == 2) owner.KeyCatBehaviorCheckin("活动");
            else if (idx == 3) owner.PerformInteraction("bath", "泡泡浴~");
            else if (idx == 4) owner.PerformInteraction("feed", "小鱼干！");
            else if (idx == 5) owner.PerformInteraction("rope", "跳绳啦！");
        };
    }

    Bitmap LoadRes(string name)
    {
        try
        {
            System.IO.Stream s = System.Reflection.Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(name);
            if (s != null) return new Bitmap(s);
        }
        catch { }
        return null;
    }

    string KeyName(int vk)
    {
        if (vk >= 65 && vk <= 90) return ((char)vk).ToString();
        if (vk >= 48 && vk <= 57) return ((char)vk).ToString();
        if (vk >= 96 && vk <= 105) return "Num" + (vk - 96);
        if (vk >= 112 && vk <= 123) return "F" + (vk - 111);
        switch (vk)
        {
            case 8: return "⌫";
            case 9: return "Tab";
            case 13: return "Enter";
            case 16: case 160: case 161: return "Shift";
            case 17: case 162: case 163: return "Ctrl";
            case 18: case 164: case 165: return "Alt";
            case 27: return "Esc";
            case 32: return "Space";
            case 37: return "←";
            case 38: return "↑";
            case 39: return "→";
            case 40: return "↓";
            case 46: return "Del";
            default: return "";
        }
    }

    void OnTick(object sender, EventArgs e)
    {
        for (int vk = 8; vk < 256; vk++)
        {
            bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (down && !downState[vk])
            {
                string kn = KeyName(vk);
                if (kn.Length > 0)
                {
                    lastKey2 = lastKey1;
                    lastKey1 = kn;
                    lastKeyAt = DateTime.Now;
                    pressTick = 5;   // 尾巴抬起约0.25秒后放下
                }
            }
            downState[vk] = down;
        }
        if (pressTick > 0) pressTick--;
        if (dizzyTick > 0) dizzyTick--;
        PollCircleKeyCat();
        if (hovering && hoverTick < 30) hoverTick++;
        Render();
    }

    void PollCircleKeyCat()
    {
        if (dragging || !Visible) return;
        Point cur = Cursor.Position;
        double cx = Location.X + Width / 2.0;
        double cy = Location.Y + Height / 2.0;
        double dist = Math.Sqrt((cur.X - cx) * (cur.X - cx) + (cur.Y - cy) * (cur.Y - cy));
        if (dist > 150) { lastAngle = double.NaN; circleAccum = 0; return; }
        double ang = Math.Atan2(cur.Y - cy, cur.X - cx);
        long now = DateTime.Now.Ticks;
        if (!double.IsNaN(lastAngle))
        {
            double d = ang - lastAngle;
            if (d > Math.PI) d -= Math.PI * 2;
            if (d < -Math.PI) d += Math.PI * 2;
            if (circleAccum == 0) circleStart = now;
            circleAccum += Math.Abs(d);
            if (circleAccum >= Math.PI * 4 && now - circleStart < 30000000)
            {
                circleAccum = 0;
                dizzyTick = 50;
            }
            if (now - circleStart >= 30000000) circleAccum = 0;
        }
        lastAngle = ang;
    }

    void Render()
    {
        using (Bitmap canvas = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        using (Graphics g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            bool blink = (DateTime.Now.Ticks / 1000000) % 40 < 2;
            Bitmap body = dizzyTick > 0 && proneDizzyBmp != null ? proneDizzyBmp
                : pressTick > 0 && tailUpBmp != null ? tailUpBmp
                : blink && blinkBmp != null ? blinkBmp : proneBmp;
            if (body != null && proneBmp != null)
            {
                // 呼吸感：高度84px上下轻微起伏，底部锚定
                double br = Math.Sin(DateTime.Now.Ticks / 3000000.0);
                int ph = 84 + (int)Math.Round(br * 1.5);
                int pw = proneBmp.Width * 84 / proneBmp.Height;
                g.DrawImage(body, (Width - pw) / 2, Height - ph - 2, pw, ph);
            }
            if (hovering && hoverTick >= 20)
            {
                Bitmap[] icons = new Bitmap[] { iconDrink, iconJump, iconStretch, iconBath, iconFeed, iconRope };
                int iw = 24;
                int x0 = (Width - iw * 6) / 2;
                for (int i = 0; i < 6; i++)
                {
                    if (icons[i] == null) continue;
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                        g.FillEllipse(bg, x0 + i * iw + 1, Height - 36, 22, 22);
                    int ih = 19;
                    int iwid = icons[i].Width * ih / icons[i].Height;
                    g.DrawImage(icons[i], x0 + i * iw + (iw - iwid) / 2, Height - 35, iwid, ih);
                }
            }
            bool keyFresh = lastKey1.Length > 0 && (DateTime.Now - lastKeyAt).TotalSeconds < 2;
            if (hoverLabel.Length > 0 || keyFresh || (DateTime.Now < ReminderUntil && ReminderText.Length > 0))
            {
                string text = hoverLabel.Length > 0 ? hoverLabel
                    : DateTime.Now < ReminderUntil && ReminderText.Length > 0
                    ? ReminderText
                    : lastKey2.Length > 0 ? lastKey2 + "  " + lastKey1 : lastKey1;
                using (Font font = new Font("Microsoft YaHei", 11f, FontStyle.Bold))
                {
                    SizeF sz = g.MeasureString(text, font);
                    float bw = sz.Width + 22, bh = 30;
                    float bx = (Width - bw) / 2, by = 4;
                    using (SolidBrush bg = new SolidBrush(Color.White))
                    using (Pen border = new Pen(Color.FromArgb(170, 195, 225)))
                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(70, 100, 140)))
                    {
                        g.FillEllipse(bg, bx, by, bw, bh);
                        g.DrawEllipse(border, bx, by, bw, bh);
                        StringFormat sf = new StringFormat();
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(text, font, fg, new RectangleF(bx, by, bw, bh), sf);
                    }
                }
            }
            PushLayered(canvas);
        }
    }

    void PushLayered(Bitmap bmp)
    {
        IntPtr screenDC = GetDC(IntPtr.Zero);
        IntPtr memDC = CreateCompatibleDC(screenDC);
        BITMAPINFO bmi = new BITMAPINFO();
        bmi.biSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(BITMAPINFO));
        bmi.biWidth = bmp.Width;
        bmi.biHeight = -bmp.Height;
        bmi.biPlanes = 1;
        bmi.biBitCount = 32;
        bmi.biCompression = 0;
        IntPtr bits;
        IntPtr hBmp = CreateDIBSection(screenDC, ref bmi, 0, out bits, IntPtr.Zero, 0);
        if (hBmp != IntPtr.Zero)
        {
            System.Drawing.Imaging.BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, bmp.Width, bmp.Height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int bytes = Math.Abs(data.Stride) * bmp.Height;
            byte[] buf = new byte[bytes];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, bytes);
            bmp.UnlockBits(data);
            System.Runtime.InteropServices.Marshal.Copy(buf, 0, bits, bytes);
            IntPtr old = SelectObject(memDC, hBmp);
            Size size = new Size(bmp.Width, bmp.Height);
            Point src = new Point(0, 0);
            Point dst = Location;
            BLENDFUNCTION blend = new BLENDFUNCTION();
            blend.BlendOp = 0;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = 1;
            UpdateLayeredWindow(Handle, screenDC, ref dst, ref size, memDC, ref src, 0, ref blend, 2);
            SelectObject(memDC, old);
            DeleteObject(hBmp);
        }
        DeleteDC(memDC);
        ReleaseDC(IntPtr.Zero, screenDC);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        if (proneBmp != null) proneBmp.Dispose();
        if (blinkBmp != null) blinkBmp.Dispose();
        if (tailUpBmp != null) tailUpBmp.Dispose();
        base.OnFormClosed(e);
    }
}
