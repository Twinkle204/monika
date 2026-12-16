using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

static class MonikaWindows {
    delegate bool WindowVisitor(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visit, IntPtr state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr handle, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder title, int max);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    struct Rect { public int Left, Top, Right, Bottom; }
    static int reason;

    static string ApplicationName(int pid) {
        var handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == IntPtr.Zero) return null;
        try {
            int length = 2048;
            var path = new StringBuilder(length);
            return QueryFullProcessImageName(handle, 0, path, ref length) ? Path.GetFileName(path.ToString()) : null;
        } finally { CloseHandle(handle); }
    }

    static bool Allowed(Rectangle bounds, string[] blocked, IntPtr foreground, List<Rectangle> masks) {
        reason = 10;
        if (foreground == IntPtr.Zero || foreground != GetForegroundWindow()) return false;
        var focused = AutomationElement.FocusedElement;
        reason = 11;
        if (focused == null) return false;
        reason = 12;
        if (focused.Current.IsPassword) return false;
        reason = 13;
        return EnumWindows(delegate(IntPtr window, IntPtr state) {
            try {
                if (!IsWindowVisible(window) || IsIconic(window)) return true;
                Rect r;
                if (!GetWindowRect(window, out r)) { reason = 14; return false; }
                if (!bounds.IntersectsWith(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom))) return true;
                var title = new StringBuilder(2048);
                GetWindowText(window, title, title.Capacity);
                int pid;
                GetWindowThreadProcessId(window, out pid);
                string app = ApplicationName(pid);
                if (app == null) { reason = 16; return false; }
                if (app.Equals("Monika.exe", StringComparison.OrdinalIgnoreCase))
                    masks.Add(new Rectangle(r.Left - bounds.Left, r.Top - bounds.Top, r.Right - r.Left, r.Bottom - r.Top));
                string name = app + " " + title;
                if (blocked.Any(s => name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) {
                    reason = 3;
                    return false;
                }
                return true;
            } catch { reason = 15; return false; }
        }, IntPtr.Zero);
    }

    static int Capture(bool checkOnly) {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        string words = "password,passcode,密码,口令,登录验证,验证码,credential,凭据," + Console.In.ReadToEnd();
        string[] blocked = words.Split(',', '，').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        Rectangle area = Screen.FromPoint(Cursor.Position).Bounds;
        var foreground = GetForegroundWindow();
        var masks = new List<Rectangle>();
        if (!Allowed(area, blocked, foreground, masks)) return checkOnly ? reason : 3;
        if (checkOnly) return 0;
        using (var original = new Bitmap(area.Width, area.Height)) {
            using (var g = Graphics.FromImage(original))
                g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            if (!Allowed(area, blocked, foreground, masks) || Screen.FromPoint(Cursor.Position).Bounds != area) return 3;
            using (var g = Graphics.FromImage(original))
                foreach (var rect in masks) g.FillRectangle(Brushes.Black, rect);
            double scale = Math.Min(1, 1800.0 / Math.Max(area.Width, area.Height));
            using (var small = new Bitmap(original, (int)(area.Width * scale), (int)(area.Height * scale)))
            using (var bytes = new MemoryStream()) {
                small.Save(bytes, ImageFormat.Jpeg);
                bytes.WriteTo(Console.OpenStandardOutput());
            }
        }
        return 0;
    }

    [MTAThread]
    static int Main(string[] args) {
        try {
            Console.InputEncoding = new UTF8Encoding(false);
            return Capture(args.Contains("--check-only"));
        } catch { return 1; }
    }
}
