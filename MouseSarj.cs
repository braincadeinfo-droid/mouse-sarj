// C# 5 only: build.bat uses the compiler that ships with Windows.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

class Battery
{
    public string Name;
    public int Percent;
}

static class Devices
{
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid Category;
        public uint Id;
        public PropertyKey(string category, uint id) { Category = new Guid(category); Id = id; }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List_SizeW(out int length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, int length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref int size, uint flags);

    const string MouseClass = "{4d36e96f-e325-11ce-bfc1-08002be10318}";
    const uint PresentInClass = 0x100 | 0x200;
    static PropertyKey nameKey = new PropertyKey("b725f130-47ef-101a-a5f1-02608c9eebac", 10);
    static PropertyKey batteryKey = new PropertyKey("104ea319-6ee2-4701-bd47-8ddbf425bbe5", 2);

    static byte[] Read(uint node, PropertyKey key)
    {
        uint type;
        byte[] buffer = new byte[1024];
        int size = buffer.Length;
        if (CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref size, 0) != 0) return null;
        Array.Resize(ref buffer, size);
        return buffer;
    }

    public static string Name(uint node)
    {
        byte[] raw = Read(node, nameKey);
        return raw == null ? "Mouse" : Encoding.Unicode.GetString(raw).TrimEnd('\0');
    }

    public static List<uint> Mice()
    {
        List<uint> nodes = new List<uint>();
        int length;
        if (CM_Get_Device_ID_List_SizeW(out length, MouseClass, PresentInClass) != 0) return nodes;
        char[] buffer = new char[length];
        if (CM_Get_Device_ID_ListW(MouseClass, buffer, length, PresentInClass) != 0) return nodes;
        foreach (string id in new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
        {
            uint node;
            if (CM_Locate_DevNodeW(out node, id, 0) == 0) nodes.Add(node);
        }
        return nodes;
    }

    // Windows stores the percentage on the Bluetooth device, a few levels above the mouse itself.
    public static Battery MouseBattery()
    {
        foreach (uint mouse in Mice())
        {
            uint node = mouse;
            do
            {
                byte[] raw = Read(node, batteryKey);
                if (raw != null && raw.Length > 0 && raw[0] <= 100)
                    return new Battery { Name = Name(node), Percent = raw[0] };
            } while (CM_Get_Parent(out node, node, 0) == 0);
        }
        return null;
    }
}

class DateFile
{
    readonly string path;
    public DateFile(string path) { this.path = path; }

    public DateTime? Load()
    {
        DateTime date;
        if (File.Exists(path) && DateTime.TryParseExact(File.ReadAllText(path).Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return date;
        return null;
    }

    public void Save(DateTime date)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    public static int DaysSince(DateTime date, DateTime now)
    {
        return Math.Max(0, (now.Date - date.Date).Days);
    }
}

// Battery wear, counted in days of typical use.
// The 180-day life is Microsoft's rating for its Mobile Mouse 1850. The idle/active rates are assumptions:
// they add up to one day of wear for 4 active and 20 idle hours.
static class Wear
{
    const double LifeDays = 180, Idle = 1.0 / 3, Active = 13.0 / 3;

    // sameRun is false for the first reading after the program starts.
    public static double Days(double seconds, bool moved, bool sameRun)
    {
        // The program runs every minute, so a long gap in one run means the computer was asleep.
        // While the program was closed nobody knows how much was use.
        double rate = !moved || (sameRun && seconds > 300) ? Idle : seconds <= 300 ? Active : 1;
        return Math.Max(0, seconds) / 86400 * rate;
    }

    // Never 0: a mouse that still works is not empty.
    public static int Percent(double used)
    {
        return (int)Math.Min(100, Math.Max(1, Math.Round(100 * (1 - used / LifeDays), MidpointRounding.AwayFromZero)));
    }
}

// Measured wear, kept in its own file so that damage here never loses the battery date.
class WearFile
{
    readonly string path;
    public double? Used { get; private set; }
    DateTime tick;
    Point cursor;
    bool savedThisRun;

    public WearFile(string path)
    {
        this.path = path;
        double used;
        long ticks;
        int x, y;
        CultureInfo plain = CultureInfo.InvariantCulture;
        string[] parts = File.Exists(path) ? File.ReadAllText(path).Split(' ') : new string[0];
        if (parts.Length == 4 && double.TryParse(parts[0], NumberStyles.Float, plain, out used) && used >= 0 && used < 1e6
            && long.TryParse(parts[1], NumberStyles.None, plain, out ticks) && ticks <= DateTime.MaxValue.Ticks
            && int.TryParse(parts[2], NumberStyles.AllowLeadingSign, plain, out x) && int.TryParse(parts[3], NumberStyles.AllowLeadingSign, plain, out y))
        {
            Used = used;
            tick = new DateTime(ticks, DateTimeKind.Utc);
            cursor = new Point(x, y);
        }
    }

    // Nothing was measured before now, so assume typical use since the battery went in.
    public void Restart(DateTime changedOn, DateTime utc, Point at) { Save(DateFile.DaysSince(changedOn, utc.ToLocalTime()), utc, at); }

    // shortcut: a touchpad also moves the pointer and counts as mouse use, read per-device raw input if that matters.
    public void Update(DateTime changedOn, DateTime utc, Point at)
    {
        if (Used.HasValue) Save(Used.Value + Wear.Days((utc - tick).TotalSeconds, at != cursor, savedThisRun), utc, at);
        else Restart(changedOn, utc, at);
    }

    void Save(double used, DateTime utc, Point at)
    {
        Used = used;
        tick = utc;
        cursor = at;
        savedThisRun = true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, string.Format(CultureInfo.InvariantCulture, "{0:G17} {1} {2} {3}", used, utc.Ticks, at.X, at.Y));
        }
        catch (IOException) { } // The next minute writes it again.
        catch (UnauthorizedAccessException) { }
    }
}

class Panel : Form
{
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    readonly DateFile file;
    readonly WearFile wear;
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 60000 };
    readonly Label title = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 6) };
    readonly Label detail = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    readonly ProgressBar bar = new ProgressBar { Width = 220, Height = 10, Margin = new Padding(3, 3, 3, 10), AccessibleName = "Mouse pili" };
    readonly Label dateLabel = new Label { AutoSize = true, Text = "Değişim tarihi", Anchor = AnchorStyles.Left };
    readonly DateTimePicker picker = new DateTimePicker { Format = DateTimePickerFormat.Short, ShowUpDown = true, Width = 120, AccessibleName = "Değişim tarihi" };
    // One row, shown as a unit: showing its parts one by one lets WinForms reorder them.
    readonly FlowLayoutPanel dateRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
    readonly Button changed = new Button { AutoSize = true, Text = "Pili bugün değiştirdim", Margin = new Padding(3, 8, 3, 3) };
    readonly Button quit = new Button { AutoSize = true, Text = "Çık" };
    readonly Font smallTitle = new Font(SystemFonts.MessageBoxFont.FontFamily, 12, FontStyle.Bold);
    readonly Font bigTitle = new Font(SystemFonts.MessageBoxFont.FontFamily, 20, FontStyle.Bold);
    IntPtr iconHandle;
    bool rendering;

    public Panel(DateFile file, WearFile wear)
    {
        this.file = file;
        this.wear = wear;
        Text = "Mouse Şarj";
        Font = SystemFonts.MessageBoxFont;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlowLayoutPanel layout = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12)
        };
        dateRow.Controls.AddRange(new Control[] { dateLabel, picker });
        layout.Controls.AddRange(new Control[] { title, bar, detail, dateRow, changed, quit });
        Controls.Add(layout);

        picker.ValueChanged += delegate { if (!rendering) SetDate(picker.Value); };
        changed.Click += delegate { SetDate(DateTime.Today); };
        quit.Click += delegate { Application.Exit(); };
        SizeChanged += delegate { PlaceAt(Location); };
        FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
        tray.MouseClick += delegate { PlaceAt(Cursor.Position); Open(); };
        timer.Tick += delegate { UpdateNow(); };

        UpdateNow();
        tray.Visible = true;
        timer.Start();
    }

    void SetDate(DateTime date)
    {
        file.Save(date);
        wear.Restart(date, DateTime.UtcNow, Cursor.Position);
        UpdateNow();
    }

    void UpdateNow()
    {
        Battery battery = Devices.MouseBattery();
        DateTime? date = file.Load();
        if (battery == null && date.HasValue) wear.Update(date.Value, DateTime.UtcNow, Cursor.Position);
        Render(battery, date);
    }

    public void Open()
    {
        UpdateNow();
        Show();
        // Windows may refuse Activate() from the background; this still brings the window to the front.
        TopMost = true;
        Activate();
        TopMost = false;
    }

    void PlaceAt(Point point)
    {
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(Math.Max(area.Left, Math.Min(point.X, area.Right - Width)),
                             Math.Max(area.Top, Math.Min(point.Y, area.Bottom - Height)));
    }

    public void Render(Battery battery, DateTime? date)
    {
        rendering = true;
        int days = date.HasValue ? DateFile.DaysSince(date.Value, DateTime.Now) : 0;
        int? percent = battery != null ? battery.Percent : date.HasValue ? Wear.Percent(wear.Used ?? 0) : (int?)null;
        title.Font = percent.HasValue ? bigTitle : smallTitle;
        title.Text = battery != null ? "%" + percent : date.HasValue ? "~%" + percent : "Pili ne zaman taktın?";
        detail.Text = battery != null ? battery.Name
            : date.HasValue ? "Tahmini. Pil " + (days == 0 ? "bugün takıldı." : days + " gündür takılı.")
            : "Mouse yüzde bildirmiyor. Tahmin için tarih gerekli.";
        bar.Visible = percent.HasValue;
        bar.Value = percent ?? 0;
        dateRow.Visible = changed.Visible = battery == null;
        picker.MaxDate = DateTime.Today;
        if (date.HasValue) picker.Value = date.Value < picker.MinDate ? picker.MinDate : date.Value > picker.MaxDate ? picker.MaxDate : date.Value;
        rendering = false;

        tray.Text = battery != null ? "Mouse şarjı %" + percent : date.HasValue ? "Mouse pili ~%" + percent + " (tahmini)" : title.Text;
        SetTrayIcon(percent.HasValue ? percent.ToString() : "?",
                    percent <= 20 ? Color.Firebrick : battery == null ? Color.SteelBlue : Color.SeaGreen);
    }

    // Windows tray icons cannot show text next to them, so the number is drawn into the icon.
    void SetTrayIcon(string text, Color color)
    {
        int size = SystemInformation.SmallIconSize.Width;
        using (Bitmap bitmap = new Bitmap(size, size))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        using (Font font = new Font("Segoe UI", size * (text.Length > 2 ? 0.5f : 0.7f), FontStyle.Bold, GraphicsUnit.Pixel))
        using (StringFormat center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            graphics.Clear(color);
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.DrawString(text, font, Brushes.White, new RectangleF(0, 0, size, size), center);
            IntPtr handle = bitmap.GetHicon();
            tray.Icon = Icon.FromHandle(handle);
            if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
            iconHandle = handle;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); tray.Dispose(); }
        base.Dispose(disposing);
    }

    public Bitmap Shot()
    {
        Application.DoEvents();
        Bitmap bitmap = new Bitmap(Width, Height + 40);
        DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
        using (Graphics graphics = Graphics.FromImage(bitmap)) graphics.DrawIcon(tray.Icon, 8, Height + 8);
        return bitmap;
    }

    public bool InOrder()
    {
        return title.Top < detail.Top && detail.Top < dateRow.Top && dateRow.Top < changed.Top && changed.Top < quit.Top && dateLabel.Left < picker.Left;
    }

    public string TitleText { get { return title.Text; } }
    public void ClickChanged() { changed.PerformClick(); }
    public void PickDate(DateTime date) { picker.Value = date; }
}

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 2 && args[0] == "--selftest") return SelfTest(args[1]);

        bool first;
        using (EventWaitHandle openAgain = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\MouseSarj", out first))
        {
            // Opening the exe again shows the window of the copy that is already running.
            if (!first) { openAgain.Set(); return 0; }
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseSarj");
            Panel panel = new Panel(new DateFile(Path.Combine(folder, "pil.txt")), new WearFile(Path.Combine(folder, "kullanim.txt")));
            IntPtr created = panel.Handle; // BeginInvoke needs the handle to exist.
            RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(openAgain,
                delegate { panel.BeginInvoke(new MethodInvoker(panel.Open)); }, null, -1, false);
            Application.Run(panel);
            wait.Unregister(null);
        }
        return 0;
    }

    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("FAILED: " + what);
    }

    // Writes log.txt and panel.png (every panel state with its tray icon) into the given folder.
    static int SelfTest(string folder)
    {
        Directory.CreateDirectory(folder);
        StringBuilder log = new StringBuilder();
        int code = 0;
        try
        {
            DateTime noon = new DateTime(2026, 12, 29, 12, 0, 0);
            Check(DateFile.DaysSince(noon, noon) == 0, "same day");
            Check(DateFile.DaysSince(noon.AddHours(-13), noon) == 1, "yesterday");
            Check(DateFile.DaysSince(noon.AddDays(1), noon) == 0, "future date");

            Check(new double[] { 0, 90, 162, 180, 400 }.Select(Wear.Percent).SequenceEqual(new[] { 100, 50, 10, 1, 1 }), "percent");
            Check(Math.Abs(240 * Wear.Days(60, true, true) + 1200 * Wear.Days(60, false, true) - 1) < 1e-9, "typical day");
            Check(Wear.Days(86400, true, false) == 1 && Wear.Days(86400, false, false) == 1.0 / 3, "program was closed");
            Check(Wear.Days(86400, true, true) == 1.0 / 3, "computer was asleep");
            Check(Wear.Days(-60, true, true) == 0, "clock set back");

            foreach (uint mouse in Devices.Mice()) log.AppendLine("mouse: " + Devices.Name(mouse));
            Battery found = Devices.MouseBattery();
            log.AppendLine("battery: " + (found == null ? "none" : found.Percent.ToString()));

            string path = Path.Combine(folder, "data", "pil.txt");
            DateFile file = new DateFile(path);
            string wearPath = Path.Combine(folder, "data", "kullanim.txt");
            DateTime utc = noon.ToUniversalTime();
            WearFile wear = new WearFile(wearPath);
            Check(wear.Used == null, "no wear before a date");
            wear.Update(noon.AddDays(-12), utc, new Point(1, 1));
            Check(wear.Used == 12, "a date saved by the old version still counts");
            wear.Update(noon.AddDays(-12), utc.AddSeconds(60), new Point(-5, 9));
            WearFile again = new WearFile(wearPath);
            Check(again.Used == wear.Used && again.Used == 12 + Wear.Days(60, true, true), "wear survives a restart");
            again.Update(noon.AddDays(-12), utc.AddSeconds(120), new Point(-5, 9));
            Check(again.Used == wear.Used + Wear.Days(60, false, true), "still pointer is idle");
            double before = again.Used.Value;
            again.Update(noon.AddDays(-12), utc.AddSeconds(86520), new Point(7, 7));
            Check(again.Used == before + 1.0 / 3, "a night asleep is idle even if the mouse woke it");
            before = again.Used.Value;
            WearFile reopened = new WearFile(wearPath);
            reopened.Update(noon.AddDays(-12), utc.AddSeconds(172920), new Point(8, 8));
            Check(reopened.Used == before + 1, "a day closed is a typical day");
            File.WriteAllText(wearPath, "bozuk 1 2 3");
            Check(new WearFile(wearPath).Used == null, "bad wear file is ignored");
            File.Delete(wearPath);
            List<Bitmap> shots = new List<Bitmap>();
            using (Panel panel = new Panel(file, new WearFile(wearPath)))
            {
                panel.Show();
                Check(file.Load() == null, "opening the panel must not save a date");
                shots.Add(panel.Shot());
                panel.ClickChanged();
                Check(file.Load() == DateTime.Today, "button saves today");
                panel.PickDate(DateTime.Today.AddDays(-12));
                Check(file.Load() == DateTime.Today.AddDays(-12), "picker saves the date");
                Check(panel.TitleText == "~%93", "12 days show about 93 percent, not " + panel.TitleText);
                panel.Show();
                shots.Add(panel.Shot());
                Check(panel.InOrder(), "controls are in order");
                Check(Screen.PrimaryScreen.WorkingArea.Contains(panel.Bounds), "panel stays on screen");
                panel.Render(new Battery { Name = "Test Mouse", Percent = 15 }, null);
                panel.Show();
                shots.Add(panel.Shot());
            }
            using (Bitmap all = new Bitmap(shots.Sum(s => s.Width + 10), shots.Max(s => s.Height)))
            using (Graphics graphics = Graphics.FromImage(all))
            {
                graphics.Clear(Color.White);
                int x = 0;
                foreach (Bitmap shot in shots) { graphics.DrawImageUnscaled(shot, x, 0); x += shot.Width + 10; }
                all.Save(Path.Combine(folder, "panel.png"));
            }
            File.WriteAllText(path, "bozuk");
            Check(file.Load() == null, "bad file is ignored");
            log.AppendLine("ok");
        }
        catch (Exception e)
        {
            log.AppendLine(e.ToString());
            code = 1;
        }
        File.WriteAllText(Path.Combine(folder, "log.txt"), log.ToString());
        return code;
    }
}
