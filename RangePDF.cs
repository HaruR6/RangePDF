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
                File.WriteAllLines(FilePath, new string[] { "SaveFolder=" + SaveFolder, "Hotkey=" + Hotkey }, Encoding.UTF8);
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

        readonly App app;
        readonly Rectangle inner;   // PDF にする範囲（画面上の位置）
        readonly bool barInside;    // ボタンを枠の中に置いたか（上下に置く場所がないとき）
        readonly float dpi;
        readonly PdfDocument doc = new PdfDocument();
        readonly Panel bar;
        readonly Label lbl;
        readonly Button btnPdf, btnClose;
        readonly System.Windows.Forms.Timer flashTimer = new System.Windows.Forms.Timer();
        string pdfPath;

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
            int wClose = (int)Math.Round(58 * scale);
            int barW = wLbl + wPdf + wClose + pad * 4;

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

            btnPdf = MakeButton("PDFにする", f, new Rectangle(pad * 2 + wLbl, pad, wPdf, barH - pad * 2));
            btnClose = MakeButton("消す", f, new Rectangle(pad * 3 + wLbl + wPdf, pad, wClose, barH - pad * 2));
            btnPdf.Click += delegate { CapturePage(); };
            btnClose.Click += delegate { Close(); };

            bar.Controls.Add(lbl);
            bar.Controls.Add(btnPdf);
            bar.Controls.Add(btnClose);
            Controls.Add(bar);

            flashTimer.Interval = 350;
            flashTimer.Tick += delegate { flashTimer.Stop(); SetColor(NormalColor); };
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

        void SetColor(Color c)
        {
            BackColor = c;
            bar.BackColor = c;
            Invalidate();
        }

        void CapturePage()
        {
            string folder = app.GetSaveFolder();
            if (folder == null) return;

            Bitmap bmp = new Bitmap(inner.Width, inner.Height, PixelFormat.Format24bppRgb);
            try
            {
                if (barInside)
                {
                    // ボタンが範囲の中にあるときだけ、写り込まないよう一瞬かくす
                    Visible = false;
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
                    MessageBox.Show("PDF を保存できませんでした。\n\nこの PDF を他のアプリで開いている場合は、閉じてからもう一度押してください。\n\n" + ex.Message,
                        "範囲PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("画面を取りこめませんでした。\n\n" + ex.Message, "範囲PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            finally
            {
                bmp.Dispose();
            }

            lbl.Text = doc.PageCount + "ページ";
            SetColor(FlashColor); // 保存できた合図に、枠を一瞬だけ緑にする
            flashTimer.Stop();
            flashTimer.Start();
        }

        static string NewPdfPath(string folder)
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);
            string path = Path.Combine(folder, stamp + ".pdf");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(folder, stamp + "_" + n + ".pdf");
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) flashTimer.Dispose();
            base.Dispose(disposing);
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
            return doc.PageCount == 3 ? 0 : 1;
        }
    }
}
