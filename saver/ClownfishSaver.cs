// ASCII clownfish screensaver for Windows.
//
// Plays back the animation baked by bake/bake.py from the ASCII Lab clownfish scene
// (https://github.com/sapozhkov/ascii-lab-public/tree/main/01-clownfish).
// The scene is the original, widened from 90 to 274 columns so it fills a 16:9 screen; the fish,
// the camera that follows it and its zoom are unchanged.
//
// Written for C# 5 so it builds with the csc.exe that ships with Windows (see build.ps1).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("ASCII Clownfish")]
[assembly: AssemblyDescription("ASCII Clownfish screensaver")]

namespace ClownfishSaver
{
    // One baked loop: per frame, a glyph id (ASCII - 32) and an RGB colour for every cell.
    sealed class Clip
    {
        public int Rows, Cols, Frames;
        public float Fps;
        public byte[][] Chars;
        public byte[][] Ink;

        public static Clip Load(string resource)
        {
            Stream raw = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
            if (raw == null) throw new InvalidOperationException("Missing embedded resource " + resource);
            using (var gz = new GZipStream(raw, CompressionMode.Decompress))
            using (var br = new BinaryReader(new BufferedStream(gz, 1 << 16)))
            {
                if (new string(br.ReadChars(4)) != "CFSH") throw new InvalidDataException("Bad frame file");
                int version = br.ReadInt32();
                if (version != 1) throw new InvalidDataException("Unknown frame file version");
                var c = new Clip();
                c.Rows = br.ReadInt32(); c.Cols = br.ReadInt32(); c.Frames = br.ReadInt32(); c.Fps = br.ReadSingle();
                int cells = c.Rows * c.Cols;
                c.Chars = new byte[c.Frames][];
                c.Ink = new byte[c.Frames][];
                for (int f = 0; f < c.Frames; f++)
                {
                    c.Chars[f] = ReadExactly(br, cells);
                    c.Ink[f] = ReadExactly(br, cells * 3);
                }
                return c;
            }
        }

        static byte[] ReadExactly(BinaryReader br, int n)
        {
            byte[] b = br.ReadBytes(n);
            if (b.Length != n) throw new EndOfStreamException("Frame file is truncated");
            return b;
        }
    }

    // Draws the tiled scene into a pixel buffer of a given size.
    sealed class Renderer
    {
        const float GlowNear = 0.6f, GlowFar = 0.5f, GlowRays = 0.10f;   // the original paint()'s glow mix

        readonly Clip clip;
        readonly int width, height, cellW, cellH, rows, cols, gridCols, originX, originY;
        readonly float[][] atlas;        // per glyph: coverage 0..1 for each pixel of a cell
        readonly float[] coverage;       // per glyph: mean coverage, which feeds the glow
        readonly float[] ink, energy, near, far, rays, tmp, glow;
        readonly byte[] glyph;
        readonly int[] gxOf, pxOf, bx0, bx1; readonly float[] bwx;
        readonly int[] gyOf, pyOf, by0, by1; readonly float[] bwy;
        public readonly int[] Pixels;

        public Renderer(Clip clip, int width, int height)
        {
            this.clip = clip;
            this.width = Math.Max(1, width); this.height = Math.Max(1, height);
            rows = clip.Rows; cols = clip.Cols;

            // Cells keep the original's 2:3 shape and the whole frame height fits the screen.
            // The scene is centred: a wider screen gets black margins, a narrower one loses a little of each side.
            cellH = Math.Max(1, this.height / rows);
            cellW = Math.Max(1, (int)Math.Round(cellH * 2.0 / 3.0));
            gridCols = cols;
            originX = (this.width - cols * cellW) / 2;
            originY = (this.height - rows * cellH) / 2;

            BuildAtlas(out atlas, out coverage);

            int n = rows * gridCols;
            glyph = new byte[n];
            ink = new float[n * 3]; energy = new float[n * 3]; near = new float[n * 3];
            far = new float[n * 3]; rays = new float[n * 3]; tmp = new float[n * 3]; glow = new float[n * 3];
            Pixels = new int[this.width * this.height];

            gxOf = new int[this.width]; pxOf = new int[this.width]; bx0 = new int[this.width]; bx1 = new int[this.width]; bwx = new float[this.width];
            for (int x = 0; x < this.width; x++)
            {
                int u = x - originX;
                gxOf[x] = u >= 0 ? u / cellW : -1; pxOf[x] = u >= 0 ? u % cellW : 0;
                float fx = (u + 0.5f) / cellW - 0.5f;
                int i0 = (int)Math.Floor(fx);
                bwx[x] = fx - i0;
                bx0[x] = Clamp(i0, 0, gridCols - 1); bx1[x] = Clamp(i0 + 1, 0, gridCols - 1);
            }
            gyOf = new int[this.height]; pyOf = new int[this.height]; by0 = new int[this.height]; by1 = new int[this.height]; bwy = new float[this.height];
            for (int y = 0; y < this.height; y++)
            {
                int v = y - originY;
                gyOf[y] = v >= 0 ? v / cellH : -1; pyOf[y] = v >= 0 ? v % cellH : 0;
                float fy = (v + 0.5f) / cellH - 0.5f;
                int j0 = (int)Math.Floor(fy);
                bwy[y] = fy - j0;
                by0[y] = Clamp(j0, 0, rows - 1); by1[y] = Clamp(j0 + 1, 0, rows - 1);
            }
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        void BuildAtlas(out float[][] masks, out float[] means)
        {
            // Rasterise ASCII 32..126 the way the original does: a 20 px font in a 12x18 cell, lifted 3 px.
            const int refW = 12, refH = 18;
            float[][] reference = Rasterise(refW, refH);
            means = new float[95];
            for (int g = 0; g < 95; g++)
            {
                float s = 0; foreach (float a in reference[g]) s += a;
                means[g] = s / (refW * refH);
            }
            if (cellH >= 7)
            {
                masks = Rasterise(cellW, cellH);
            }
            else
            {
                // Too small to read a letter (e.g. the preview box in Settings): each cell becomes a dot of its colour.
                masks = new float[95][];
                for (int g = 0; g < 95; g++)
                {
                    masks[g] = new float[cellW * cellH];
                    for (int i = 0; i < masks[g].Length; i++) masks[g][i] = Math.Min(1f, means[g] * 3.2f);
                }
            }
        }

        static float[][] Rasterise(int w, int h)
        {
            var result = new float[95][];
            float scale = h / 18f;
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font("Consolas", 20f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                fmt.FormatFlags |= StringFormatFlags.NoClip;
                for (int i = 0; i < 95; i++)
                {
                    char ch = (char)(32 + i);
                    g.Clear(Color.Black);
                    float lift = (ch == '_' ? 5f : 3f) * scale;
                    float advance = g.MeasureString("M", font, PointF.Empty, fmt).Width;
                    g.DrawString(ch.ToString(), font, Brushes.White, (w - advance) / 2f, -lift + 2f * scale, fmt);
                    var mask = new float[w * h];
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                            mask[y * w + x] = bmp.GetPixel(x, y).R / 255f;
                    result[i] = mask;
                }
            }
            return result;
        }

        public void Render(double seconds)
        {
            int f = (int)(seconds * clip.Fps);
            int frame = ((f % clip.Frames) + clip.Frames) % clip.Frames;

            // 1. this frame's cells
            byte[] chars = clip.Chars[frame], rgb = clip.Ink[frame];
            for (int s = 0; s < rows * cols; s++)
            {
                byte g = chars[s];
                if (g > 94) g = 0;
                glyph[s] = g;
                float cov = coverage[g];
                for (int k = 0; k < 3; k++)
                {
                    float v = rgb[s * 3 + k] / 255f;
                    ink[s * 3 + k] = v;
                    energy[s * 3 + k] = v * cov;
                }
            }

            // 2. the glow: a tight halo, a wide haze and a soft vertical streak, as in the original paint()
            BlurH(energy, tmp, 1, true); BlurV(tmp, near, 1, true);
            BlurH(energy, tmp, 3, false); BlurH(tmp, far, 3, false); BlurV(far, tmp, 2, false); BlurV(tmp, far, 2, false);
            BlurV(energy, rays, 5, false);
            for (int i = 0; i < glow.Length; i++)
                glow[i] = 255f * (GlowNear * near[i] + GlowFar * far[i] + GlowRays * rays[i]);

            // 3. pixels: the letter in its colour, plus the glow sampled smoothly between cell centres
            Parallel.For(0, height, y =>
            {
                int row = y * width;
                int gy = gyOf[y];
                if (gy < 0 || gy >= rows)
                {
                    for (int x = 0; x < width; x++) Pixels[row + x] = unchecked((int)0xFF000000);
                    return;
                }
                int py = pyOf[y];
                int r0 = by0[y] * gridCols, r1 = by1[y] * gridCols;
                float wy = bwy[y];
                for (int x = 0; x < width; x++)
                {
                    int gx = gxOf[x];
                    int cell = gy * gridCols + gx;
                    float m = gx >= 0 && gx < gridCols ? atlas[glyph[cell]][py * cellW + pxOf[x]] : 0f;
                    int a0 = (r0 + bx0[x]) * 3, a1 = (r0 + bx1[x]) * 3, b0 = (r1 + bx0[x]) * 3, b1 = (r1 + bx1[x]) * 3;
                    float wx = bwx[x];
                    int argb = unchecked((int)0xFF000000);
                    for (int k = 0; k < 3; k++)
                    {
                        float top = glow[a0 + k] + (glow[a1 + k] - glow[a0 + k]) * wx;
                        float bot = glow[b0 + k] + (glow[b1 + k] - glow[b0 + k]) * wx;
                        float v = top + (bot - top) * wy;
                        if (m > 0f) v += m * ink[cell * 3 + k] * 255f;
                        int iv = v >= 255f ? 255 : (int)v;
                        argb |= iv << (16 - 8 * k);
                    }
                    Pixels[row + x] = argb;
                }
            });
        }

        // Box blurs over the cell grid (3 channels). "tent" uses a 1-2-1 kernel instead of a flat box.
        void BlurH(float[] src, float[] dst, int r, bool tent)
        {
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < gridCols; x++)
                    for (int k = 0; k < 3; k++)
                    {
                        float s = 0, wsum = 0;
                        for (int d = -r; d <= r; d++)
                        {
                            int xx = x + d;
                            if (xx < 0 || xx >= gridCols) continue;
                            float w = tent ? (r + 1 - Math.Abs(d)) : 1f;
                            s += w * src[(y * gridCols + xx) * 3 + k]; wsum += w;
                        }
                        dst[(y * gridCols + x) * 3 + k] = s / (tent ? (r + 1) * (r + 1) : 2 * r + 1);
                    }
        }

        void BlurV(float[] src, float[] dst, int r, bool tent)
        {
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < gridCols; x++)
                    for (int k = 0; k < 3; k++)
                    {
                        float s = 0;
                        for (int d = -r; d <= r; d++)
                        {
                            int yy = y + d;
                            if (yy < 0 || yy >= rows) continue;
                            float w = tent ? (r + 1 - Math.Abs(d)) : 1f;
                            s += w * src[(yy * gridCols + x) * 3 + k];
                        }
                        dst[(y * gridCols + x) * 3 + k] = s / (tent ? (r + 1) * (r + 1) : 2 * r + 1);
                    }
        }
    }

    sealed class SaverForm : Form
    {
        readonly Renderer renderer;
        readonly Bitmap frame;
        readonly Stopwatch clock;
        readonly bool preview;
        readonly IntPtr previewParent;
        readonly System.Windows.Forms.Timer timer;
        Point startMouse;
        int lastFrame = -1;
        readonly float fps;

        public SaverForm(Clip clip, Rectangle bounds, Stopwatch clock, IntPtr previewParent)
        {
            this.clock = clock;
            this.previewParent = previewParent;
            preview = previewParent != IntPtr.Zero;
            fps = clip.Fps;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            Bounds = bounds;
            if (!preview) TopMost = true;

            renderer = new Renderer(clip, bounds.Width, bounds.Height);
            frame = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), PixelFormat.Format32bppPArgb);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 10;
            timer.Tick += delegate { Tick(); };

            if (!preview)
            {
                startMouse = Cursor.Position;
                Cursor.Hide();
                KeyDown += delegate { Program.Quit(); };
                MouseDown += delegate { Program.Quit(); };
                MouseMove += delegate
                {
                    Point p = Cursor.Position;
                    if (Math.Abs(p.X - startMouse.X) + Math.Abs(p.Y - startMouse.Y) > 12) Program.Quit();
                };
            }
            Shown += delegate { Tick(); timer.Start(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (previewParent != IntPtr.Zero)
                {
                    cp.Style = unchecked((int)0x50000000);   // WS_CHILD | WS_VISIBLE: live inside the Settings preview box
                    cp.Parent = previewParent;
                }
                return cp;
            }
        }

        void Tick()
        {
            if (preview && !Native.IsWindow(previewParent)) { Program.Quit(); return; }
            double t = clock.Elapsed.TotalSeconds;
            int f = (int)(t * fps);
            if (f == lastFrame) return;
            lastFrame = f;
            renderer.Render(t);
            var rect = new Rectangle(0, 0, frame.Width, frame.Height);
            BitmapData data = frame.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(renderer.Pixels, 0, data.Scan0, renderer.Pixels.Length);
            frame.UnlockBits(data);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.DrawImageUnscaled(frame, 0, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); frame.Dispose(); }
            base.Dispose(disposing);
        }
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    }

    static class Program
    {
        static bool quitting;

        public static void Quit()
        {
            if (quitting) return;
            quitting = true;
            Application.Exit();
        }

        [STAThread]
        static void Main(string[] args)
        {
            // Windows passes /s (run), /c or /c:<hwnd> (settings), /p <hwnd> (preview). Double-click gives /s.
            string mode = "/c";
            string arg = null;
            if (args.Length > 0)
            {
                string a = args[0].Trim().ToLowerInvariant();
                mode = a.Length >= 2 ? a.Substring(0, 2) : a;
                if (a.Length > 3 && a[2] == ':') arg = a.Substring(3);
                else if (args.Length > 1) arg = args[1];
            }

            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();

            if (mode == "/c")
            {
                MessageBox.Show(
                    "ASCII Clownfish screensaver\n\n" +
                    "Animation: the clownfish & anemone scene from ASCII Lab by sapozhkov\n" +
                    "github.com/sapozhkov/ascii-lab-public\n\n" +
                    "There are no settings. The original scene is shown widened to fill the screen.",
                    "ASCII Clownfish", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Clip clip;
            try
            {
                clip = Clip.Load("wide.bin.gz");
            }
            catch (Exception e)
            {
                if (mode != "/p") MessageBox.Show("Could not load the animation: " + e.Message, "ASCII Clownfish");
                return;
            }

            if (mode == "/r")
            {
                // Test hook: /r <out.png> <seconds> <width> <height> renders one frame to a file.
                int w = int.Parse(args[3]), h = int.Parse(args[4]);
                var r = new Renderer(clip, w, h);
                var sw = Stopwatch.StartNew();
                r.Render(double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
                long first = sw.ElapsedMilliseconds; sw.Restart();
                for (int i = 1; i <= 30; i++) r.Render(i / 30.0);
                Console.WriteLine("first frame " + first + " ms, then " + (sw.ElapsedMilliseconds / 30.0).ToString("0.0") + " ms per frame");
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    r.Render(double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
                    BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(r.Pixels, 0, d.Scan0, r.Pixels.Length);
                    bmp.UnlockBits(d);
                    bmp.Save(args[1], ImageFormat.Png);
                }
                return;
            }

            var clock = Stopwatch.StartNew();
            var forms = new List<Form>();
            if (mode == "/p")
            {
                long h;
                if (arg == null || !long.TryParse(arg, out h)) return;
                var parent = new IntPtr(h);
                Native.RECT rc;
                Native.GetClientRect(parent, out rc);
                forms.Add(new SaverForm(clip, new Rectangle(0, 0, rc.Right - rc.Left, rc.Bottom - rc.Top), clock, parent));
            }
            else
            {
                foreach (Screen s in Screen.AllScreens)
                    forms.Add(new SaverForm(clip, s.Bounds, clock, IntPtr.Zero));
            }
            foreach (Form f in forms) f.Show();
            Application.Run();
        }
    }
}
