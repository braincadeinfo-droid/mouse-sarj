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

class Panel : Form
{
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    readonly DateFile file;
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 60000 };
    readonly Label title = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 6) };
    readonly Label detail = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    readonly ProgressBar bar = new ProgressBar { Width = 220, Height = 10, Margin = new Padding(3, 3, 3, 10), AccessibleName = "Mouse şarjı" };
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

    public Panel(DateFile file)
    {
        this.file = file;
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
        UpdateNow();
    }

    void UpdateNow() { Render(Devices.MouseBattery(), file.Load()); }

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
        title.Font = battery != null ? bigTitle : smallTitle;
        title.Text = battery != null ? "%" + battery.Percent : date.HasValue ? "Pil " + days + " gündür takılı" : "Pil tarihi girilmedi";
        detail.Text = battery != null ? battery.Name : "Bağlı mouse pil yüzdesi bildirmiyor.";
        bar.Visible = battery != null;
        bar.Value = battery != null ? battery.Percent : 0;
        dateRow.Visible = battery == null && date.HasValue;
        changed.Visible = battery == null;
        picker.MaxDate = DateTime.Today;
        if (date.HasValue) picker.Value = date.Value < picker.MinDate ? picker.MinDate : date.Value > picker.MaxDate ? picker.MaxDate : date.Value;
        rendering = false;

        tray.Text = battery != null ? "Mouse şarjı %" + battery.Percent : title.Text;
        SetTrayIcon(battery != null ? battery.Percent.ToString() : date.HasValue ? days.ToString() : "?",
                    battery == null ? Color.SteelBlue : battery.Percent <= 20 ? Color.Firebrick : Color.SeaGreen);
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
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Panel panel = new Panel(new DateFile(Path.Combine(folder, "MouseSarj", "pil.txt")));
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

            foreach (uint mouse in Devices.Mice()) log.AppendLine("mouse: " + Devices.Name(mouse));
            Battery found = Devices.MouseBattery();
            log.AppendLine("battery: " + (found == null ? "none" : found.Percent.ToString()));

            string path = Path.Combine(folder, "data", "pil.txt");
            DateFile file = new DateFile(path);
            List<Bitmap> shots = new List<Bitmap>();
            using (Panel panel = new Panel(file))
            {
                panel.Show();
                Check(file.Load() == null, "opening the panel must not save a date");
                shots.Add(panel.Shot());
                panel.ClickChanged();
                Check(file.Load() == DateTime.Today, "button saves today");
                panel.PickDate(DateTime.Today.AddDays(-12));
                Check(file.Load() == DateTime.Today.AddDays(-12), "picker saves the date");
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
