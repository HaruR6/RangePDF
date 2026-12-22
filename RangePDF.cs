// 範囲PDF (RangePDF)
// ドラッグで選んだ画面の範囲を、ボタンを押すたびにPDFの1ページとして保存するソフト。
// Windows に最初から入っている .NET Framework 4.x だけで動きます（C# 5 の書き方に限定）。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace RangePDF
{
    // ---------------------------------------------------------------
    // Windows の機能を直接呼ぶための宣言
    // ---------------------------------------------------------------
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr handle);
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        public const int VK_ESCAPE = 0x1B;

        // キーを 1 回押して離す（今いちばん手前にあるアプリに届く）
        public static void PressKey(Keys key)
        {
            byte vk = (byte)((int)(key & Keys.KeyCode) & 0xFF);
            byte scan = (byte)MapVirtualKey(vk, 0);
            uint ext = 0;
            switch (key & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                case Keys.Prior: case Keys.Next: case Keys.Home: case Keys.End:
                case Keys.Insert: case Keys.Delete:
                    ext = 1; break;
            }
            keybd_event(vk, scan, ext, UIntPtr.Zero);
            System.Threading.Thread.Sleep(30);
            keybd_event(vk, scan, ext | 2, UIntPtr.Zero);
        }

        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
        public const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

        // 画面の拡大率（100%=96, 150%=144 など）をモニターごとに調べる
        public static float DpiAt(Point p)
        {
            try
            {
                POINT pt; pt.X = p.X; pt.Y = p.Y;
                IntPtr mon = MonitorFromPoint(pt, 2 /* 一番近いモニター */);
                uint x, y;
                if (GetDpiForMonitor(mon, 0, out x, out y) == 0 && x > 0) return x;
            }
            catch { }
            return Program.SystemDpi;
        }
    }

    // ---------------------------------------------------------------
    // 設定（保存先フォルダとショートカットキー）
    // %APPDATA%\RangePDF\settings.ini に保存
    // ---------------------------------------------------------------
    class Settings
    {
        public string SaveFolder = "";
        public string Hotkey = "Ctrl+Shift+P";

        // マクロ（PDF化 → キーを押す → 待つ、のくり返し）の設定
        public string MacroKey = "Right";     // 押すキー
        public double MacroInterval = 0.7;    // キーを押してから次の PDF 化までの秒数
        public bool MacroUseCount = false;    // 回数を指定するか
        public int MacroCount = 50;           // 指定する回数
        public bool MacroStopSame = true;     // 画面が変わらなくなったら止めるか

        static string FilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RangePDF");
                return Path.Combine(dir, "settings.ini");
            }
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i <= 0) continue;
                        string key = line.Substring(0, i).Trim();
                        string val = line.Substring(i + 1).Trim();
                        if (key == "SaveFolder") s.SaveFolder = val;
                        else if (key == "Hotkey" && val.Length > 0) s.Hotkey = val;
                        else if (key == "MacroKey" && val.Length > 0) s.MacroKey = val;
                        else if (key == "MacroInterval")
                        {
                            double d;
                            if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d >= 0.2 && d <= 10) s.MacroInterval = d;
                        }
                        else if (key == "MacroUseCount") s.MacroUseCount = val == "1";
                        else if (key == "MacroCount")
                        {
                            int n;
                            if (int.TryParse(val, out n) && n >= 1 && n <= 9999) s.MacroCount = n;
                        }
                        else if (key == "MacroStopSame") s.MacroStopSame = val == "1";
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new string[] {
                    "SaveFolder=" + SaveFolder,
                    "Hotkey=" + Hotkey,
                    "MacroKey=" + MacroKey,
                    "MacroInterval=" + MacroInterval.ToString("0.0", CultureInfo.InvariantCulture),
                    "MacroUseCount=" + (MacroUseCount ? "1" : "0"),
                    "MacroCount=" + MacroCount,
                    "MacroStopSame=" + (MacroStopSame ? "1" : "0")
                }, Encoding.UTF8);
            }
            catch { }
        }

        // "Ctrl+Shift+P" のような文字を、Windows に登録できる形に直す
        public static bool ParseHotkey(string text, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (text == null) return false;
            string[] parts = text.Split(new char[] { '+' });
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim().ToLowerInvariant();
                if (t.Length == 0) return false;
                if (i < parts.Length - 1)
                {
                    if (t == "ctrl" || t == "control") mods |= Native.MOD_CONTROL;
                    else if (t == "shift") mods |= Native.MOD_SHIFT;
                    else if (t == "alt") mods |= Native.MOD_ALT;
                    else if (t == "win") mods |= Native.MOD_WIN;
                    else return false;
                }
                else
                {
                    if (t.Length == 1 && t[0] >= '0' && t[0] <= '9') t = "d" + t;
                    try
                    {
                        Keys k = (Keys)Enum.Parse(typeof(Keys), t, true);
                        vk = (uint)(k & Keys.KeyCode);
                    }
                    catch { return false; }
                }
            }
            return vk != 0 && mods != 0;
        }
    }

    // ---------------------------------------------------------------
    // PDF を作る部分（画像を劣化なしで1ページずつ入れる）
    // ---------------------------------------------------------------
    class PdfPage
    {
        public int Width, Height;       // 画像の大きさ（ピクセル）
        public double WidthPt, HeightPt; // ページの大きさ（PDFの単位）
        public byte[] Data;             // 圧縮した画像データ
    }

    class PdfDocument
    {
        readonly List<PdfPage> pages = new List<PdfPage>();

        public int PageCount { get { return pages.Count; } }

        public void AddPage(Bitmap bmp, float dpi)
        {
            if (dpi < 48) dpi = 96;
            PdfPage p = new PdfPage();
            p.Width = bmp.Width;
            p.Height = bmp.Height;
            p.WidthPt = bmp.Width * 72.0 / dpi;
            p.HeightPt = bmp.Height * 72.0 / dpi;
            p.Data = EncodeImage(bmp);
            pages.Add(p);
        }

        public void RemoveLastPage()
        {
            if (pages.Count > 0) pages.RemoveAt(pages.Count - 1);
        }

        // 画像を PDF 用に圧縮する（PNG と同じ方式。画質は落ちない）
        static byte[] EncodeImage(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height, rowLen = w * 3;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                long scan0 = bd.Scan0.ToInt64();
                int stride = bd.Stride;
                byte[] raw = new byte[rowLen];
                byte[] cur = new byte[rowLen], prev = new byte[rowLen];
                byte[] fSub = new byte[rowLen], fUp = new byte[rowLen];
                byte[] one = new byte[1];
                uint a = 1, b = 0;

                MemoryStream ms = new MemoryStream();
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (DeflateStream ds = new DeflateStream(ms, CompressionMode.Compress, true))
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(new IntPtr(scan0 + (long)y * stride), raw, 0, rowLen);
                        for (int x = 0; x < rowLen; x += 3)
                        {
                            cur[x] = raw[x + 2]; cur[x + 1] = raw[x + 1]; cur[x + 2] = raw[x];
                        }
                        long sNone = 0, sSub = 0, sUp = 0;
                        for (int i = 0; i < rowLen; i++)
                        {
                            int c = cur[i];
                            int left = i >= 3 ? cur[i - 3] : 0;
                            byte s = (byte)(c - left);
                            byte u = (byte)(c - prev[i]);
                            fSub[i] = s; fUp[i] = u;
                            sNone += c < 128 ? c : 256 - c;
                            sSub += s < 128 ? s : 256 - s;
                            sUp += u < 128 ? u : 256 - u;
                        }
                        byte[] buf = cur; byte ft = 0;
                        if (sSub < sNone && sSub <= sUp) { buf = fSub; ft = 1; }
                        else if (sUp < sNone) { buf = fUp; ft = 2; }

                        one[0] = ft;
                        ds.Write(one, 0, 1);
                        ds.Write(buf, 0, rowLen);
                        Adler(ref a, ref b, one, 1);
                        Adler(ref a, ref b, buf, rowLen);

                        byte[] t = prev; prev = cur; cur = t;
                    }
                }
                uint adler = (b << 16) | a;
                ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16));
                ms.WriteByte((byte)(adler >> 8)); ms.WriteByte((byte)adler);
                return ms.ToArray();
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        static void Adler(ref uint a, ref uint b, byte[] buf, int len)
        {
            int off = 0;
            while (len > 0)
            {
                int n = len < 5552 ? len : 5552;
                for (int i = 0; i < n; i++) { a += buf[off + i]; b += a; }
                a %= 65521; b %= 65521;
                off += n; len -= n;
            }
        }

        static string Num(double v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        static void Put(Stream s, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        // PDF ファイル全体を書き出す。いったん仮のファイルに書いてから置きかえるので、
        // 途中で失敗しても前の状態のファイルは壊れない。
        public void Save(string path)
        {
            string tmp = path + ".tmp";
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    int total = 2 + pages.Count * 3;
                    long[] offsets = new long[total + 1];

                    Put(fs, "%PDF-1.4\n");
                    fs.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 6);

                    offsets[1] = fs.Position;
                    Put(fs, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

                    StringBuilder kids = new StringBuilder();
                    for (int i = 0; i < pages.Count; i++) kids.Append(3 + i * 3).Append(" 0 R ");
                    offsets[2] = fs.Position;
                    Put(fs, "2 0 obj\n<< /Type /Pages /Count " + pages.Count + " /Kids [ " + kids + "] >>\nendobj\n");

                    for (int i = 0; i < pages.Count; i++)
                    {
                        PdfPage p = pages[i];
                        int pageId = 3 + i * 3, contentId = pageId + 1, imageId = pageId + 2;

                        offsets[pageId] = fs.Position;
                        Put(fs, pageId + " 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + Num(p.WidthPt) + " " + Num(p.HeightPt) + "]"
                            + " /Resources << /XObject << /Im0 " + imageId + " 0 R >> >> /Contents " + contentId + " 0 R >>\nendobj\n");

                        string content = "q " + Num(p.WidthPt) + " 0 0 " + Num(p.HeightPt) + " 0 0 cm /Im0 Do Q";
                        offsets[contentId] = fs.Position;
                        Put(fs, contentId + " 0 obj\n<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream\nendobj\n");

                        offsets[imageId] = fs.Position;
                        Put(fs, imageId + " 0 obj\n<< /Type /XObject /Subtype /Image /Width " + p.Width + " /Height " + p.Height
                            + " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode"
                            + " /DecodeParms << /Predictor 15 /Colors 3 /BitsPerComponent 8 /Columns " + p.Width + " >>"
                            + " /Length " + p.Data.Length + " >>\nstream\n");
                        fs.Write(p.Data, 0, p.Data.Length);
                        Put(fs, "\nendstream\nendobj\n");
                    }

                    long xref = fs.Position;
                    Put(fs, "xref\n0 " + (total + 1) + "\n0000000000 65535 f \n");
                    for (int i = 1; i <= total; i++)
                        Put(fs, offsets[i].ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
                    Put(fs, "trailer\n<< /Size " + (total + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    // ---------------------------------------------------------------
    // 範囲選択の画面（画面全体を少し暗くして、ドラッグで囲む）
    // ---------------------------------------------------------------
    class SelectionForm : Form
    {
        Bitmap shot, dim;
        Point start;
        Rectangle sel = Rectangle.Empty;
        Rectangle lastLabel = Rectangle.Empty;
        bool dragging;
        readonly Font font;

        public Rectangle Result = Rectangle.Empty; // 選ばれた範囲（画面上の位置）

        public SelectionForm()
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = vs;
            TopMost = true;
            ShowInTaskbar = false;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            font = new Font("Yu Gothic UI", 15f * Program.SystemDpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);

            shot = new Bitmap(vs.Width, vs.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(shot))
                g.CopyFromScreen(vs.Location, Point.Empty, vs.Size);
            dim = new Bitmap(shot);
            using (Graphics g = Graphics.FromImage(dim))
            using (SolidBrush br = new SolidBrush(Color.FromArgb(115, 0, 0, 0)))
                g.FillRectangle(br, 0, 0, dim.Width, dim.Height);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = SystemInformation.VirtualScreen;
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            Rectangle clip = e.ClipRectangle;
            g.DrawImage(dim, clip, clip, GraphicsUnit.Pixel);

            if (sel.Width > 0 && sel.Height > 0)
            {
                g.DrawImage(shot, sel, sel, GraphicsUnit.Pixel);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                using (Pen pen = new Pen(Color.FromArgb(0, 120, 215), 2f))
                    g.DrawRectangle(pen, sel.X, sel.Y, sel.Width, sel.Height);
                DrawLabel(g, sel.Width + " × " + sel.Height, LabelRect(g));
            }
            else
            {
                g.PixelOffsetMode = PixelOffsetMode.Default;
                string hint = "ドラッグで範囲を選ぶ　／　Esc でやめる";
                Rectangle ps = Screen.PrimaryScreen.Bounds;
                ps.Offset(-Left, -Top);
                SizeF sz = g.MeasureString(hint, font);
                Rectangle r = new Rectangle(ps.Left + (int)((ps.Width - sz.Width) / 2) - 12, ps.Top + (int)(40 * Program.SystemDpi / 96f),
                    (int)sz.Width + 24, (int)sz.Height + 12);
                DrawLabel(g, hint, r);
            }
        }

        Rectangle LabelRect(Graphics g)
        {
            SizeF sz = g.MeasureString(sel.Width + " × " + sel.Height, font);
            int w = (int)sz.Width + 12, h = (int)sz.Height + 6;
            int y = sel.Top - h - 4;
            if (y < 0) y = sel.Top + 4;
            return new Rectangle(sel.Left, y, w, h);
        }

        void DrawLabel(Graphics g, string text, Rectangle r)
        {
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(220, 30, 30, 30)))
                g.FillRectangle(bg, r);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(text, font, Brushes.White, r, sf);
            }
        }

        void UpdateSelection(Point p)
        {
            Rectangle old = sel;
            sel = Rectangle.FromLTRB(Math.Min(start.X, p.X), Math.Min(start.Y, p.Y), Math.Max(start.X, p.X), Math.Max(start.Y, p.Y));
            Rectangle label;
            using (Graphics g = CreateGraphics()) label = LabelRect(g);
            Rectangle a = old; a.Inflate(4, 4);
            Rectangle b = sel; b.Inflate(4, 4);
            Invalidate(a); Invalidate(b);
            Invalidate(lastLabel); Invalidate(label);
            lastLabel = label;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                start = e.Location;
                dragging = true;
                sel = Rectangle.Empty;
                Invalidate();
            }
            else if (e.Button == MouseButtons.Right)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) UpdateSelection(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            dragging = false;
            UpdateSelection(e.Location);
            if (sel.Width >= 10 && sel.Height >= 10)
            {
                Rectangle r = sel;
                r.Offset(Left, Top);
                Result = r;
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                sel = Rectangle.Empty; // 小さすぎるときは選び直し
                Invalidate();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (shot != null) shot.Dispose();
                if (dim != null) dim.Dispose();
                font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------
    // 画面に残る枠（線だけのウィンドウ＋右上のボタン）
    // 枠の中は「穴」になっていて、下のアプリをそのまま操作できる
    // ---------------------------------------------------------------
    class FrameForm : Form
    {
        static readonly Color NormalColor = Color.FromArgb(0, 120, 215);
        static readonly Color FlashColor = Color.FromArgb(30, 170, 70);
        static readonly Color MacroColor = Color.FromArgb(215, 90, 0);   // マクロ中はオレンジ

        readonly App app;
        readonly Rectangle inner;   // PDF にする範囲（画面上の位置）
        readonly bool barInside;    // ボタンを枠の中に置いたか（上下に置く場所がないとき）
        readonly float dpi;
        readonly PdfDocument doc = new PdfDocument();
        readonly Panel bar;
        readonly Label lbl;
        readonly Button btnPdf, btnMacro, btnClose;
        readonly System.Windows.Forms.Timer flashTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer macroTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer escTimer = new System.Windows.Forms.Timer();
        string pdfPath;
        byte[] lastPixels;          // 最後に PDF にした画面（同じ画面かどうかの判定用）

        // マクロの状態
        bool macroOn;
        bool escRegistered;
        bool firstStep;
        int countdown;
        int macroPages;
        int sameRetries;
        Keys macroKey = Keys.Right;
        int macroIntervalMs = 700;
        int macroLimit;             // 0 = 回数の指定なし
        bool macroStopSame = true;

        public int PageCount { get { return doc.PageCount; } }
        public string PdfPath { get { return pdfPath; } }

        public FrameForm(Rectangle selection, App owner)
        {
            app = owner;
            inner = selection;
            dpi = Native.DpiAt(new Point(inner.Left + inner.Width / 2, inner.Top + inner.Height / 2));
            float scale = dpi / 96f;

            int b = Math.Max(2, (int)Math.Round(3 * scale));
            int pad = Math.Max(2, (int)Math.Round(3 * scale));
            int barH = (int)Math.Round(32 * scale);
            int wLbl = (int)Math.Round(76 * scale);
            int wPdf = (int)Math.Round(96 * scale);
            int wMacro = (int)Math.Round(72 * scale);
            int wClose = (int)Math.Round(58 * scale);
            int barW = wLbl + wPdf + wMacro + wClose + pad * 5;

            Rectangle outer = inner; outer.Inflate(b, b);
            Screen scr = Screen.FromRectangle(inner);
            int x = Math.Max(scr.Bounds.Left, outer.Right - barW);
            Rectangle barRect;
            if (outer.Top - barH >= scr.Bounds.Top)
                barRect = new Rectangle(x, outer.Top - barH, barW, barH);          // 枠の上（ふつうはここ）
            else if (outer.Bottom + barH <= scr.WorkingArea.Bottom)
                barRect = new Rectangle(x, outer.Bottom, barW, barH);              // 上に置けないときは下
            else
            {
                barRect = new Rectangle(Math.Max(inner.Left, inner.Right - barW), inner.Top, Math.Min(barW, inner.Width), barH);
                barInside = true;                                                 // どちらも無理なら枠の中
            }

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = NormalColor;
            Rectangle all = Rectangle.Union(outer, barRect);
            Bounds = all;

            Rectangle rOuter = outer, rInner = inner, rBar = barRect;
            rOuter.Offset(-all.Left, -all.Top); rInner.Offset(-all.Left, -all.Top); rBar.Offset(-all.Left, -all.Top);
            Region rg = new Region(rOuter);
            rg.Exclude(rInner);
            rg.Union(rBar);
            Region = rg;

            Font f = new Font("Yu Gothic UI", 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            bar = new Panel();
            bar.Bounds = rBar;
            bar.BackColor = NormalColor;

            lbl = new Label();
            lbl.AutoSize = false;
            lbl.Font = f;
            lbl.ForeColor = Color.White;
            lbl.TextAlign = ContentAlignment.MiddleCenter;
            lbl.Text = "0ページ";
            lbl.Bounds = new Rectangle(pad, pad, wLbl, barH - pad * 2);

            int bx = pad * 2 + wLbl;
            btnPdf = MakeButton("PDFにする", f, new Rectangle(bx, pad, wPdf, barH - pad * 2));
            bx += wPdf + pad;
            btnMacro = MakeButton("マクロ", f, new Rectangle(bx, pad, wMacro, barH - pad * 2));
            bx += wMacro + pad;
            btnClose = MakeButton("消す", f, new Rectangle(bx, pad, wClose, barH - pad * 2));
            btnPdf.Click += delegate { CaptureOnce(); };
            btnMacro.Click += delegate { MacroButton(); };
            btnClose.Click += delegate { Close(); };

            bar.Controls.Add(lbl);
            bar.Controls.Add(btnPdf);
            bar.Controls.Add(btnMacro);
            bar.Controls.Add(btnClose);
            Controls.Add(bar);

            flashTimer.Interval = 250;
            flashTimer.Tick += delegate { flashTimer.Stop(); SetColor(macroOn ? MacroColor : NormalColor); };
            macroTimer.Tick += delegate { MacroTick(); };
            escTimer.Interval = 40;
            escTimer.Tick += delegate
            {
                if (macroOn && (Native.GetAsyncKeyState(Native.VK_ESCAPE) & 0x8000) != 0) StopMacro("Esc が押されました。");
            };
        }

        static Button MakeButton(string text, Font f, Rectangle r)
        {
            Button bt = new Button();
            bt.Text = text;
            bt.Font = f;
            bt.Bounds = r;
            bt.FlatStyle = FlatStyle.Flat;
            bt.FlatAppearance.BorderSize = 0;
            bt.BackColor = Color.White;
            bt.ForeColor = Color.Black;
            bt.TabStop = false;
            bt.Cursor = Cursors.Hand;
            return bt;
        }

        // ボタンを押しても、下で使っているアプリから操作（フォーカス）を奪わない設定
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            // マクロ中だけ登録している Esc キー
            if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == 2)
            {
                StopMacro("Esc が押されました。");
                return;
            }
            base.WndProc(ref m);
        }

        void SetColor(Color c)
        {
            BackColor = c;
            bar.BackColor = c;
            Invalidate();
        }

        void Flash()
        {
            SetColor(FlashColor); // 保存できた合図に、枠を一瞬だけ緑にする
            flashTimer.Stop();
            flashTimer.Start();
        }

        // ---- 画面の取りこみと保存 ----

        // 枠の中の今の画面を画像にする
        Bitmap Grab()
        {
            bool toastClosed = Toast.CloseIfOverlapping(inner);
            Bitmap bmp = new Bitmap(inner.Width, inner.Height, PixelFormat.Format24bppRgb);
            try
            {
                // ボタンやお知らせが範囲の中にあるときだけ、写り込まないよう一瞬かくす
                if (barInside) Visible = false;
                if (barInside || toastClosed)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(220);
                }
                try
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(inner.Location, Point.Empty, inner.Size);
                }
                finally
                {
                    if (barInside) Visible = true;
                }
                return bmp;
            }
            catch
            {
                bmp.Dispose();
                throw;
            }
        }

        // 画像を PDF の最後のページとして足し、ファイルに保存する
        bool AddPage(Bitmap bmp, byte[] pixels)
        {
            string folder = app.GetSaveFolder();
            if (folder == null) return false;
            if (pdfPath == null) pdfPath = NewPdfPath(folder);
            doc.AddPage(bmp, dpi);
            try
            {
                doc.Save(pdfPath);
            }
            catch (Exception ex)
            {
                doc.RemoveLastPage();
                if (doc.PageCount == 0) pdfPath = null;
                StopMacro(null);
                MessageBox.Show("PDF を保存できませんでした。\n\nこの PDF を他のアプリで開いている場合は、閉じてからもう一度押してください。\n\n" + ex.Message,
                    "範囲PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            lastPixels = pixels;
            lbl.Text = doc.PageCount + "ページ";
            Flash();
            return true;
        }

        void CaptureOnce()
        {
            if (macroOn) return;
            try
            {
                using (Bitmap bmp = Grab())
                    AddPage(bmp, Pixels(bmp));
            }
            catch (Exception ex)
            {
                MessageBox.Show("画面を取りこめませんでした。\n\n" + ex.Message, "範囲PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static string NewPdfPath(string folder)
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);
            string path = Path.Combine(folder, stamp + ".pdf");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(folder, stamp + "_" + n + ".pdf");
            return path;
        }

        // 画像の色の並びを取り出す（同じ画面かどうかを比べるため）
        public static byte[] Pixels(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height, rowLen = w * 3;
            byte[] data = new byte[rowLen * h];
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                long scan0 = bd.Scan0.ToInt64();
                for (int y = 0; y < h; y++)
                    Marshal.Copy(new IntPtr(scan0 + (long)y * bd.Stride), data, y * rowLen, rowLen);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return data;
        }

        // 2 つの画面が「同じ」かどうか。文字カーソルの点滅くらいの小さな差は同じとみなす
        public static bool SameImage(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int limit = Math.Max(50, (a.Length / 3) / 20000);
            int diff = 0;
            for (int i = 0; i + 2 < a.Length; i += 3)
            {
                int d0 = a[i] - b[i], d1 = a[i + 1] - b[i + 1], d2 = a[i + 2] - b[i + 2];
                if (d0 > 12 || d0 < -12 || d1 > 12 || d1 < -12 || d2 > 12 || d2 < -12)
                {
                    diff++;
                    if (diff > limit) return false;
                }
            }
            return true;
        }

        // ---- マクロ（PDF化 → キーを押す → 待つ、のくり返し） ----

        void MacroButton()
        {
            if (macroOn)
            {
                StopMacro("「止める」が押されました。");
                return;
            }

            // 設定画面を出す前に、いま操作しているアプリを覚えておく（あとでそこへ戻すため）
            IntPtr target = Native.GetForegroundWindow();
            Settings st = app.Settings;
            DialogResult dr;
            bool start;
            using (MacroDialog d = new MacroDialog(st, dpi, Screen.FromRectangle(inner)))
            {
                dr = d.ShowDialog();
                start = d.StartRequested;
            }
            if (target != IntPtr.Zero && target != Handle) Native.SetForegroundWindow(target);
            if (dr != DialogResult.OK) return;
            st.Save();
            if (!start) return; // 「保存して閉じる」のときは、設定を覚えるだけ

            try { macroKey = (Keys)Enum.Parse(typeof(Keys), st.MacroKey, true); }
            catch { macroKey = Keys.Right; }
            macroIntervalMs = Math.Max(200, (int)Math.Round(st.MacroInterval * 1000));
            macroLimit = st.MacroUseCount ? st.MacroCount : 0;
            macroStopSame = st.MacroStopSame;

            macroOn = true;
            firstStep = true;
            macroPages = 0;
            sameRetries = 0;
            countdown = 3;
            btnPdf.Enabled = false;
            btnMacro.Text = "止める";
            lbl.Text = "開始 " + countdown;
            flashTimer.Stop();
            SetColor(MacroColor);

            // マクロ中は Esc を「止める」専用にする（下のアプリには Esc が届かない）
            try { escRegistered = Native.RegisterHotKey(Handle, 2, Native.MOD_NOREPEAT, (uint)Native.VK_ESCAPE); }
            catch { escRegistered = false; }
            escTimer.Start();
            macroTimer.Interval = 1000;
            macroTimer.Start();
        }

        void MacroTick()
        {
            macroTimer.Stop();
            if (!macroOn) return;

            if (countdown > 0)
            {
                countdown--;
                if (countdown > 0)
                {
                    lbl.Text = "開始 " + countdown;
                    macroTimer.Interval = 1000;
                    macroTimer.Start();
                    return;
                }
                lbl.Text = doc.PageCount + "ページ";
            }

            try
            {
                using (Bitmap bmp = Grab())
                {
                    if (!macroOn) return; // 取りこみの間に止められた
                    byte[] px = Pixels(bmp);
                    bool same = SameImage(px, lastPixels);

                    if (same && firstStep)
                    {
                        // 始める前に手で PDF にした画面と同じなら、二重に入れずに次へ進む
                    }
                    else if (same && macroStopSame)
                    {
                        // 表示が遅いだけかもしれないので、少し待って 2 回まで見直す
                        sameRetries++;
                        if (sameRetries > 2)
                        {
                            StopMacro("キーを押しても画面が変わらなくなったので、最後まで来たと判断しました。");
                            return;
                        }
                        macroTimer.Interval = macroIntervalMs;
                        macroTimer.Start();
                        return;
                    }
                    else
                    {
                        if (!AddPage(bmp, px)) { StopMacro(null); return; }
                        macroPages++;
                        if (macroLimit > 0 && macroPages >= macroLimit)
                        {
                            StopMacro("指定した " + macroLimit + " 回に達しました。");
                            return;
                        }
                    }
                    firstStep = false;
                    sameRetries = 0;
                }
            }
            catch (Exception ex)
            {
                StopMacro(null);
                MessageBox.Show("画面を取りこめなかったので、マクロを止めました。\n\n" + ex.Message, "範囲PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!macroOn) return;
            Native.PressKey(macroKey);
            macroTimer.Interval = macroIntervalMs;
            macroTimer.Start();
        }

        void StopMacro(string reason)
        {
            if (!macroOn) return;
            macroOn = false;
            macroTimer.Stop();
            escTimer.Stop();
            if (escRegistered)
            {
                try { Native.UnregisterHotKey(Handle, 2); } catch { }
                escRegistered = false;
            }
            btnPdf.Enabled = true;
            btnMacro.Text = "マクロ";
            lbl.Text = doc.PageCount + "ページ";
            flashTimer.Stop();
            SetColor(NormalColor);
            if (reason != null)
                Toast.Popup("マクロを止めました", reason + "\n今の PDF は " + doc.PageCount + " ページです。", null);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopMacro(null);
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                flashTimer.Dispose();
                macroTimer.Dispose();
                escTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------
    // マクロの設定画面（押すキー、間隔、止まる条件）
    // ---------------------------------------------------------------
    class MacroDialog : Form
    {
        readonly Settings settings;
        readonly float k;
        readonly Button keyBtn;
        readonly NumericUpDown numInterval, numCount;
        readonly CheckBox chkCount, chkSame;
        Keys key = Keys.Right;
        bool capturing;

        public bool StartRequested; // 「開始」で閉じたら true、「保存して閉じる」なら false

        int S(float v) { return (int)Math.Round(v * k); }

        public MacroDialog(Settings s, float dpi, Screen screen)
        {
            settings = s;
            k = dpi / 96f;
            try { key = (Keys)Enum.Parse(typeof(Keys), s.MacroKey, true); } catch { key = Keys.Right; }

            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Yu Gothic UI", 14f * k, FontStyle.Regular, GraphicsUnit.Pixel);
            Text = "マクロの設定";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(S(430), S(346));
            Rectangle wa = screen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);

            Label l1 = new Label();
            l1.AutoSize = true;
            l1.Text = "押すキー";
            l1.Location = new Point(S(18), S(22));

            keyBtn = new Button();
            keyBtn.Bounds = new Rectangle(S(170), S(16), S(240), S(34));
            keyBtn.Text = KeyName(key);
            keyBtn.Click += delegate
            {
                capturing = true;
                keyBtn.Text = "使いたいキーを押してください";
            };

            Label l2 = new Label();
            l2.AutoSize = true;
            l2.Text = "間隔（秒）";
            l2.Location = new Point(S(18), S(68));

            numInterval = new NumericUpDown();
            numInterval.Bounds = new Rectangle(S(170), S(64), S(100), S(30));
            numInterval.DecimalPlaces = 1;
            numInterval.Increment = 0.1M;
            numInterval.Minimum = 0.2M;
            numInterval.Maximum = 10M;
            decimal iv = (decimal)Math.Round(s.MacroInterval, 1);
            if (iv < 0.2M) iv = 0.2M;
            if (iv > 10M) iv = 10M;
            numInterval.Value = iv;

            chkCount = new CheckBox();
            chkCount.AutoSize = true;
            chkCount.Text = "回数を指定する";
            chkCount.Location = new Point(S(18), S(110));
            chkCount.Checked = s.MacroUseCount;

            numCount = new NumericUpDown();
            numCount.Bounds = new Rectangle(S(170), S(108), S(100), S(30));
            numCount.Minimum = 1;
            numCount.Maximum = 9999;
            int cnt = s.MacroCount;
            if (cnt < 1) cnt = 1;
            if (cnt > 9999) cnt = 9999;
            numCount.Value = cnt;
            numCount.Enabled = chkCount.Checked;
            chkCount.CheckedChanged += delegate { numCount.Enabled = chkCount.Checked; };

            Label l3 = new Label();
            l3.AutoSize = true;
            l3.Text = "回";
            l3.Location = new Point(S(278), S(112));

            chkSame = new CheckBox();
            chkSame.AutoSize = true;
            chkSame.Text = "画面が変わらなくなったら止める";
            chkSame.Location = new Point(S(18), S(152));
            chkSame.Checked = s.MacroStopSame;

            Label note = new Label();
            note.AutoSize = false;
            note.Font = new Font("Yu Gothic UI", 12.5f * k, FontStyle.Regular, GraphicsUnit.Pixel);
            note.ForeColor = Color.FromArgb(70, 70, 70);
            note.Bounds = new Rectangle(S(18), S(192), S(396), S(92));
            note.Text = "「PDF化 → キーを押す → 待つ」をくり返します。\n"
                + "「開始」を押すと、設定を保存して 3 秒後に始まります。その間に、キーを送りたいアプリをクリックしておいてください。\n"
                + "途中で止めるときは Esc を押します。";

            Button ok = new Button();
            ok.Text = "開始";
            ok.Bounds = new Rectangle(S(66), S(296), S(92), S(36));
            ok.Click += delegate
            {
                Apply();
                StartRequested = true;
                DialogResult = DialogResult.OK;
                Close();
            };

            // 設定だけ覚えさせて、マクロは始めずに閉じる
            Button save = new Button();
            save.Text = "保存して閉じる";
            save.Bounds = new Rectangle(S(166), S(296), S(136), S(36));
            save.Click += delegate
            {
                Apply();
                StartRequested = false;
                DialogResult = DialogResult.OK;
                Close();
            };

            Button cancel = new Button();
            cancel.Text = "キャンセル";
            cancel.Bounds = new Rectangle(S(310), S(296), S(104), S(36));
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            Controls.Add(l1); Controls.Add(keyBtn);
            Controls.Add(l2); Controls.Add(numInterval);
            Controls.Add(chkCount); Controls.Add(numCount); Controls.Add(l3);
            Controls.Add(chkSame);
            Controls.Add(note);
            Controls.Add(ok); Controls.Add(save); Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        // 画面の内容を設定に書きもどす
        void Apply()
        {
            settings.MacroKey = key.ToString();
            settings.MacroInterval = (double)numInterval.Value;
            settings.MacroUseCount = chkCount.Checked;
            settings.MacroCount = (int)numCount.Value;
            settings.MacroStopSame = chkSame.Checked;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        static string KeyName(Keys key)
        {
            switch (key)
            {
                case Keys.Right: return "→（右）";
                case Keys.Left: return "←（左）";
                case Keys.Up: return "↑（上）";
                case Keys.Down: return "↓（下）";
                case Keys.Next: return "PageDown";
                case Keys.Prior: return "PageUp";
                case Keys.Space: return "スペース";
                case Keys.Return: return "Enter";
                case Keys.Tab: return "Tab";
                case Keys.Back: return "BackSpace";
            }
            return key.ToString();
        }

        // 「押すキー」を選んでいる間は、矢印や Enter もふくめて、押されたキーをそのまま受け取る
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (capturing)
            {
                Keys code = keyData & Keys.KeyCode;
                if (code == Keys.None || code == Keys.ShiftKey || code == Keys.ControlKey || code == Keys.Menu
                    || code == Keys.LWin || code == Keys.RWin) return true;
                capturing = false;
                if (code != Keys.Escape) key = code; // Esc は「止める」専用なので選べない
                keyBtn.Text = KeyName(key);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    // ---------------------------------------------------------------
    // 画面右下に数秒だけ出るお知らせ
    // （Windows の通知がオフ・応答不可モードでも見えるように、自前で表示する）
    // ---------------------------------------------------------------
    class Toast : Form
    {
        static Toast current;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly EventHandler onClick;

        public static void Popup(string title, string text, EventHandler click)
        {
            try
            {
                if (current != null) current.Close();
                Toast t = new Toast(title, text, click);
                current = t;
                t.FormClosed += delegate { if (current == t) current = null; t.Dispose(); };
                t.Show();
            }
            catch { }
        }

        // お知らせが PDF にする範囲に重なっているときは、写り込まないよう先に消す
        public static bool CloseIfOverlapping(Rectangle area)
        {
            try
            {
                if (current != null && current.Bounds.IntersectsWith(area))
                {
                    current.Close();
                    return true;
                }
            }
            catch { }
            return false;
        }

        Toast(string title, string text, EventHandler click)
        {
            onClick = click;
            float scale = Program.SystemDpi / 96f;
            int pad = (int)(14 * scale);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(0, 120, 215);
            Cursor = Cursors.Hand;

            Label lt = new Label();
            lt.AutoSize = false;
            lt.Font = new Font("Yu Gothic UI", 16f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            lt.ForeColor = Color.White;
            lt.Text = title;
            lt.MaximumSize = new Size((int)(420 * scale), 0);
            lt.Size = lt.GetPreferredSize(new Size((int)(420 * scale), 0));
            lt.Location = new Point(pad, pad);

            Label lb = new Label();
            lb.AutoSize = false;
            lb.Font = new Font("Yu Gothic UI", 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            lb.ForeColor = Color.White;
            lb.Text = text;
            lb.MaximumSize = new Size((int)(420 * scale), 0);
            lb.Size = lb.GetPreferredSize(new Size((int)(420 * scale), 0));
            lb.Location = new Point(pad, lt.Bottom + (int)(6 * scale));

            Controls.Add(lt);
            Controls.Add(lb);
            ClientSize = new Size(Math.Max(lt.Right, lb.Right) + pad, lb.Bottom + pad);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - pad, wa.Bottom - Height - pad);

            EventHandler h = delegate
            {
                EventHandler c = onClick;
                Close();
                if (c != null) c(this, EventArgs.Empty);
            };
            Click += h; lt.Click += h; lb.Click += h;

            timer.Interval = 8000;
            timer.Tick += delegate { timer.Stop(); Close(); };
            timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------
    // ショートカットキーを受け取るための見えないウィンドウ
    // ---------------------------------------------------------------
    class HotkeyWindow : NativeWindow
    {
        public event EventHandler Pressed;
        bool registered;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        public bool Register(uint mods, uint vk)
        {
            Unregister();
            try { registered = Native.RegisterHotKey(Handle, 1, mods | Native.MOD_NOREPEAT, vk); }
            catch { registered = false; }
            return registered;
        }

        public void Unregister()
        {
            if (registered)
            {
                try { Native.UnregisterHotKey(Handle, 1); } catch { }
                registered = false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && Pressed != null) Pressed(this, EventArgs.Empty);
            base.WndProc(ref m);
        }
    }

    // ---------------------------------------------------------------
    // ソフト全体の流れ（右下のアイコン、ショートカット、枠の管理）
    // ---------------------------------------------------------------
    class App : ApplicationContext
    {
        public const string Title = "範囲PDF";
        readonly Settings settings;
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkey;
        readonly Icon trayIcon;
        FrameForm frame;
        bool selecting;

        public Settings Settings { get { return settings; } }

        public App()
        {
            settings = Settings.Load();

            if (settings.SaveFolder.Length == 0 || !Directory.Exists(settings.SaveFolder))
            {
                MessageBox.Show("はじめに、PDF を保存するフォルダを選んでください。\n（あとから変えられます）", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (!ChooseFolder())
                {
                    Environment.Exit(0);
                    return;
                }
            }

            uint mods, vk;
            if (!Settings.ParseHotkey(settings.Hotkey, out mods, out vk))
            {
                settings.Hotkey = "Ctrl+Shift+P";
                Settings.ParseHotkey(settings.Hotkey, out mods, out vk);
            }
            string keyText = settings.Hotkey.Replace("+", " + ");

            trayIcon = MakeIcon();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("範囲を選ぶ（" + keyText + "）", null, delegate { StartSelection(true); });
            menu.Items.Add("保存先フォルダを開く", null, delegate { OpenFolder(); });
            menu.Items.Add("保存先フォルダを変える…", null, delegate { ChooseFolder(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("終了", null, delegate { Quit(); });

            tray = new NotifyIcon();
            tray.Icon = trayIcon;
            tray.Text = Title + "（" + keyText + " で範囲を選ぶ）";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { StartSelection(true); };

            hotkey = new HotkeyWindow();
            hotkey.Pressed += delegate { StartSelection(false); };
            if (hotkey.Register(mods, vk))
            {
                Toast.Popup(Title + " を起動しました", keyText + " で範囲を選べます。\n終了：画面右下の「＾」の中の青いアイコンを右クリック", null);
            }
            else
            {
                MessageBox.Show(keyText + " は他のアプリが使っているため、ショートカットを登録できませんでした。\n\n"
                    + "画面右下のアイコンをダブルクリックすれば、範囲選択は使えます。", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static Icon MakeIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(0, 120, 215)))
                        g.FillRectangle(br, 1, 1, 30, 30);
                    using (Pen pen = new Pen(Color.White, 3f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.DrawRectangle(pen, 7, 7, 18, 18);
                    }
                }
                IntPtr h = bmp.GetHicon();
                try { return (Icon)Icon.FromHandle(h).Clone(); }
                finally { Native.DestroyIcon(h); }
            }
        }

        void StartSelection(bool fromMenu)
        {
            if (selecting) return;
            if (frame != null)
            {
                Toast.Popup(Title, "今の枠を「消す」で消してから、新しい範囲を選んでください。", null);
                return;
            }
            selecting = true;
            try
            {
                if (fromMenu)
                {
                    // メニューが画面から消えるのを少し待つ（暗くした画面に写り込まないように）
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(250);
                }
                using (SelectionForm f = new SelectionForm())
                {
                    DialogResult dr = f.ShowDialog();
                    Rectangle picked = f.Result;
                    if (dr == DialogResult.OK && !picked.IsEmpty)
                    {
                        frame = new FrameForm(picked, this);
                        frame.FormClosed += OnFrameClosed;
                        frame.Show();
                    }
                }
            }
            finally
            {
                selecting = false;
            }
        }

        void OnFrameClosed(object sender, FormClosedEventArgs e)
        {
            FrameForm f = frame;
            frame = null;
            if (f == null) return;
            if (f.PageCount > 0 && f.PdfPath != null)
                Toast.Popup("保存しました（" + f.PageCount + "ページ）", Path.GetFileName(f.PdfPath) + "\nここを押すと保存先フォルダを開きます。", delegate { OpenFolder(); });
            f.Dispose();
        }

        // 保存先フォルダを返す。フォルダが消されていたら選び直してもらう
        public string GetSaveFolder()
        {
            if (settings.SaveFolder.Length > 0 && Directory.Exists(settings.SaveFolder)) return settings.SaveFolder;
            MessageBox.Show("保存先フォルダが見つかりません。もう一度選んでください。", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return ChooseFolder() ? settings.SaveFolder : null;
        }

        bool ChooseFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "PDF を保存するフォルダを選んでください";
                dlg.ShowNewFolderButton = true;
                if (settings.SaveFolder.Length > 0 && Directory.Exists(settings.SaveFolder)) dlg.SelectedPath = settings.SaveFolder;
                if (dlg.ShowDialog() != DialogResult.OK || dlg.SelectedPath.Length == 0) return false;
                settings.SaveFolder = dlg.SelectedPath;
                settings.Save();
                return true;
            }
        }

        void OpenFolder()
        {
            try
            {
                if (Directory.Exists(settings.SaveFolder)) Process.Start("explorer.exe", "\"" + settings.SaveFolder + "\"");
            }
            catch { }
        }

        void Quit()
        {
            if (frame != null) frame.Close();
            hotkey.Unregister();
            hotkey.DestroyHandle();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }
    }

    static class Program
    {
        public static float SystemDpi = 96f;

        [STAThread]
        static int Main(string[] args)
        {
            // 動作確認用：画面を使わずに PDF だけ作る（ふだんは使いません）
            if (args.Length == 2 && args[0] == "--selftest") return SelfTest(args[1]);

            // 画面の拡大率（125%, 150% など）に関係なく、正確な位置と大きさで取りこむための設定
            try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware(); }
            catch { try { Native.SetProcessDPIAware(); } catch { } }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { ReportError("エラーが起きました。", e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { ReportError("エラーが起きて終了します。", e.ExceptionObject as Exception); };

            System.Threading.Mutex mutex = null;
            try
            {
                bool created;
                mutex = new System.Threading.Mutex(true, "RangePDF_SingleInstance", out created);
                if (!created)
                {
                    // すでに動いている（古い版をふくむ）ときは、そちらを終了して入れかわる
                    mutex.Dispose();
                    mutex = null;
                    if (MessageBox.Show("範囲PDF はすでに起動しています。\n\n動いているほうを終了して、起動し直しますか？", App.Title,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
                    KillOthers();
                    for (int i = 0; i < 30 && !created; i++)
                    {
                        System.Threading.Thread.Sleep(200);
                        mutex = new System.Threading.Mutex(true, "RangePDF_SingleInstance", out created);
                        if (!created) { mutex.Dispose(); mutex = null; }
                    }
                    if (!created)
                    {
                        MessageBox.Show("動いている範囲PDF を終了できませんでした。\nPC を再起動してから、もう一度起動してください。", App.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return 1;
                    }
                }
                try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) SystemDpi = g.DpiX; } catch { }

                App app;
                try { app = new App(); }
                catch (Exception ex) { ReportError("起動の途中でエラーが起きました。", ex); return 1; }
                Application.Run(app);
            }
            finally
            {
                if (mutex != null) mutex.Dispose();
            }
            return 0;
        }

        static void KillOthers()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id != me && p.ProcessName.StartsWith("RangePDF", StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
            }
        }

        // エラーは画面に出し、%APPDATA%\RangePDF\error.log にも残す
        static void ReportError(string head, Exception ex)
        {
            string detail = ex == null ? "(詳細なし)" : ex.ToString();
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RangePDF");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "error.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + detail + "\r\n\r\n", Encoding.UTF8);
            }
            catch { }
            try
            {
                MessageBox.Show(head + "\n\n" + (ex == null ? "" : ex.Message) + "\n\nこの画面の内容を Claude に伝えてください。", App.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }

        static int SelfTest(string outPath)
        {
            PdfDocument doc = new PdfDocument();
            int[][] sizes = new int[][] { new int[] { 640, 400 }, new int[] { 1001, 333 }, new int[] { 37, 911 } };
            float[] dpis = new float[] { 96f, 144f, 96f };
            Random rnd = new Random(7);
            for (int n = 0; n < sizes.Length; n++)
            {
                int w = sizes[n][0], h = sizes[n][1];
                using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.White, Color.SteelBlue, 35f))
                            g.FillRectangle(br, 0, 0, w, h);
                        for (int i = 0; i < 40; i++)
                            using (Pen pen = new Pen(Color.FromArgb(rnd.Next(256), rnd.Next(256), rnd.Next(256)), 1 + rnd.Next(3)))
                                g.DrawLine(pen, rnd.Next(w), rnd.Next(h), rnd.Next(w), rnd.Next(h));
                    }
                    for (int i = 0; i < 2000; i++)
                        bmp.SetPixel(rnd.Next(w), rnd.Next(h), Color.FromArgb(rnd.Next(256), rnd.Next(256), rnd.Next(256)));
                    bmp.Save(outPath + ".page" + (n + 1) + ".png", ImageFormat.Png);
                    doc.AddPage(bmp, dpis[n]);
                    doc.Save(outPath); // 押すたびに全体を書き直す動きをそのまま再現
                }
            }
            // 「画面が変わっていないか」の判定の確認
            using (Bitmap a = new Bitmap(300, 200, PixelFormat.Format24bppRgb))
            using (Bitmap b = new Bitmap(300, 200, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(a)) g.Clear(Color.White);
                using (Graphics g = Graphics.FromImage(b)) g.Clear(Color.White);
                byte[] pa = FrameForm.Pixels(a);
                if (!FrameForm.SameImage(pa, FrameForm.Pixels(b))) return 2;          // 同じ画面
                for (int i = 0; i < 20; i++) b.SetPixel(10, 10 + i, Color.Black);    // 文字カーソルの点滅くらいの差
                if (!FrameForm.SameImage(pa, FrameForm.Pixels(b))) return 3;
                using (Graphics g = Graphics.FromImage(b)) g.FillRectangle(Brushes.Black, 50, 50, 80, 12); // 1 行ぶんの文字くらいの差
                if (FrameForm.SameImage(pa, FrameForm.Pixels(b))) return 4;
            }
            return doc.PageCount == 3 ? 0 : 1;
        }
    }
}
