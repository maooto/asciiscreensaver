// ASCII Typewriter Rain screensaver for Windows.
//
// Columns of ASCII characters rain slowly down a sheet of beige paper, struck in a Garamond face
// (EB Garamond, embedded) as if by an old typewriter. Now and then one column stops on a phrase,
// printed in pure black bold capitals, and holds it for 10-15 seconds.
//
// On start the desktop dissolves into the paper colour, grain by grain.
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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("ASCII Typewriter Rain")]
[assembly: AssemblyDescription("ASCII Typewriter Rain screensaver")]

namespace MatrixSaver
{
    // Everything worth tuning lives here.
    static class Look
    {
        public const int PaperR = 0xC7, PaperG = 0xC3, PaperB = 0xA5;   // #C7C3A5
        public const int InkGray = 0x17;                                // #171717, charcoal
        public const int PhraseGray = 0x00;                             // #000000, the phrases

        public const int TargetRows = 36;          // lines of text down the screen (30 px cells at 1080p)
        public const float CellAspect = 0.62f;     // cell width / cell height
        public const float FontEm = 0.92f;         // font size / cell height

        public const double DissolveSeconds = 2.2; // desktop -> paper
        public const double RainDelay = 0.4;       // pause on blank paper before the first letters

        // Where a column of text has fully faded out: x across the screen (0 = left, 1 = right) ->
        // y down the screen (0 = top, 1 = bottom). Points are joined with a smooth curve.
        // Traced from the hand-drawn curve: high on the left, a steep drop through the middle, low on the right.
        public static readonly float[,] FadeCurve =
        {
            { 0.00f, 0.11f }, { 0.10f, 0.14f }, { 0.20f, 0.14f }, { 0.29f, 0.18f }, { 0.39f, 0.23f },
            { 0.43f, 0.30f }, { 0.47f, 0.34f }, { 0.48f, 0.43f }, { 0.52f, 0.52f }, { 0.55f, 0.58f },
            { 0.58f, 0.68f }, { 0.63f, 0.78f }, { 0.67f, 0.82f }, { 0.75f, 0.88f }, { 0.80f, 0.90f },
            { 0.86f, 0.91f }, { 0.93f, 0.93f }, { 1.00f, 0.93f },
        };
        public const float FadeJitter = 0.06f;     // each drop's fade point moves up or down by up to this much of the height
        public const float FadeBand = 0.28f;       // and its text starts to fade this far above that point,
        public const float MaxBandShare = 0.5f;    // but never more than this share of the way down to it (short columns on the left)

        public const float MinSpeed = 3.5f, MaxSpeed = 7f;     // rows per second
        public const float MinTrail = 8f, MaxTrail = 24f;      // rows of text behind a drop's head before it fades
        public const float SpawnPerColumn = 0.16f;             // new drops per column per second
        public const float RampSeconds = 6f;                   // the rain builds up over this long
        public const float MinGapRows = 5f;                    // rows between drops in one column

        public const float MutatePerSecond = 0.3f;             // how often a letter in a trail changes
        public const float MorphSeconds = 0.2f;                // and how long it blends into the new one
        public const float StrikeSeconds = 0.14f;              // a new letter starts pure black and settles to charcoal

        public static readonly string[] Phrases =
        {
            "I Must Not Fear",
            "Fear Is The Mind Killer",
            "Fear is the Little Death",
            "I will face my fear",
            "Only I will remain",
        };
        public const double FirstPhraseMin = 6, FirstPhraseMax = 12;     // seconds after the rain starts
        public const double PhraseGapMin = 20, PhraseGapMax = 40;        // seconds from one phrase leaving to the next
        public const double HoldMin = 10, HoldMax = 15;                  // how long a whole phrase stays
        public const float PhraseFadeSeconds = 2.5f;
    }

    // EB Garamond, embedded in the .scr (SIL Open Font License, see fonts\OFL.txt).
    static class Typeface
    {
        static PrivateFontCollection collection;
        static IntPtr memory;

        public static FontFamily Family
        {
            get
            {
                if (collection == null)
                {
                    collection = new PrivateFontCollection();
                    try
                    {
                        Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("EBGaramond-Regular.ttf");
                        if (s != null)
                        {
                            byte[] bytes;
                            using (var ms = new MemoryStream()) { s.CopyTo(ms); bytes = ms.ToArray(); }
                            memory = Marshal.AllocCoTaskMem(bytes.Length);   // stays allocated for the life of the process
                            Marshal.Copy(bytes, 0, memory, bytes.Length);
                            collection.AddMemoryFont(memory, bytes.Length);
                        }
                    }
                    catch (Exception) { }
                }
                if (collection.Families.Length > 0) return collection.Families[0];
                try { return new FontFamily("Garamond"); }
                catch (ArgumentException) { return new FontFamily(GenericFontFamilies.Serif); }
            }
        }
    }

    sealed class Drop
    {
        public int Col;
        public float Head;          // row of the head, fractional
        public int LastRow = -1;    // last row it has typed
        public float Speed;         // rows per second
        public float TrailSeconds;  // how long its letters last
        public float LineRow;       // row where its letters have fully faded
        public float BandStart;     // row where they start to fade
        public int Phrase = -1;     // index into Look.Phrases, or -1
        public int PhraseStart;     // first row of the phrase
        public bool Dead;
    }

    sealed class Rain
    {
        const int Glyphs = 94;      // ASCII 33..126
        const int Variants = 3;     // inked versions of each letter, for an uneven ribbon

        const byte Normal = 0, Locked = 1, Releasing = 2;

        readonly int width, height, cellW, cellH, rows, cols, originX, originY, pad, maskW, maskH, jitter;
        readonly float[][] masks;   // [glyph * Variants + variant] -> coverage 0..1, maskW x maskH
        readonly float[][] boldMasks;   // the same letters double-struck, for the phrases
        readonly float[] colLine;   // per column: row where text has fully faded (before jitter)
        readonly Random rng;
        readonly int[] paper;       // the blank page
        readonly int[] desktop;     // screenshot to dissolve from, or null for black
        readonly byte[] grain;      // per pixel: when it turns to paper during the dissolve, 0..255
        public readonly int[] Pixels;

        // per cell
        readonly short[] glyph, prev;
        readonly float[] birth, changed, life, posAlpha, inkVar;
        readonly sbyte[] jx, jy;
        readonly byte[] variant, kind, ink;

        readonly List<Drop> drops = new List<Drop>();
        readonly Drop[] lastDrop;

        // the phrase on screen, if any
        int phraseCol = -1, phraseIndex = -1, phraseStart;
        double holdUntil = double.NaN, nextPhraseAt;

        double lastSim = -1;

        public Rain(int width, int height, int[] desktop, int seed)
        {
            this.width = Math.Max(1, width); this.height = Math.Max(1, height);
            this.desktop = desktop != null && desktop.Length == this.width * this.height ? desktop : null;
            rng = new Random(seed);

            cellH = Math.Max(8, (int)Math.Round(this.height / (double)Look.TargetRows));
            cellW = Math.Max(5, (int)Math.Round(cellH * Look.CellAspect));
            rows = Math.Max(1, this.height / cellH);
            cols = Math.Max(1, this.width / cellW);
            originX = (this.width - cols * cellW) / 2;
            originY = (this.height - rows * cellH) / 2;
            pad = Math.Max(2, cellH / 5);
            maskW = cellW + 2 * pad; maskH = cellH + 2 * pad;
            jitter = Math.Max(1, cellH / 22);

            BuildMasks(out masks, out boldMasks);

            colLine = new float[cols];
            for (int c = 0; c < cols; c++) colLine[c] = FadeY((c + 0.5f) / cols) * rows;

            int n = rows * cols;
            glyph = new short[n]; prev = new short[n];
            for (int i = 0; i < n; i++) glyph[i] = prev[i] = -1;
            birth = new float[n]; changed = new float[n]; life = new float[n]; posAlpha = new float[n]; inkVar = new float[n];
            jx = new sbyte[n]; jy = new sbyte[n]; variant = new byte[n]; kind = new byte[n]; ink = new byte[n];
            lastDrop = new Drop[cols];

            Pixels = new int[this.width * this.height];
            paper = new int[this.width * this.height];
            int paperArgb = unchecked((int)(0xFF000000u | (uint)(Look.PaperR << 16 | Look.PaperG << 8 | Look.PaperB)));
            for (int i = 0; i < paper.Length; i++) paper[i] = paperArgb;

            // Dissolve grain: 2x2 px specks, each turning at its own moment.
            grain = new byte[this.width * this.height];
            int gw = (this.width + 1) / 2;
            var specks = new byte[gw * ((this.height + 1) / 2)];
            rng.NextBytes(specks);
            for (int y = 0; y < this.height; y++)
                for (int x = 0; x < this.width; x++)
                    grain[y * this.width + x] = specks[(y / 2) * gw + x / 2];

            nextPhraseAt = Look.FirstPhraseMin + rng.NextDouble() * (Look.FirstPhraseMax - Look.FirstPhraseMin);
        }

        static float FadeY(float x)
        {
            float[,] p = Look.FadeCurve;
            int n = p.GetLength(0);
            if (x <= p[0, 0]) return p[0, 1];
            for (int i = 0; i < n - 1; i++)
            {
                if (x > p[i + 1, 0]) continue;
                float t = (x - p[i, 0]) / Math.Max(1e-6f, p[i + 1, 0] - p[i, 0]);
                // Catmull-Rom through the neighbouring points, for a smooth curve.
                float y0 = p[Math.Max(0, i - 1), 1], y1 = p[i, 1], y2 = p[i + 1, 1], y3 = p[Math.Min(n - 1, i + 2), 1];
                return 0.5f * (2 * y1 + (-y0 + y2) * t + (2 * y0 - 5 * y1 + 4 * y2 - y3) * t * t + (-y0 + 3 * y1 - 3 * y2 + y3) * t * t * t);
            }
            return p[n - 1, 1];
        }

        void BuildMasks(out float[][] result, out float[][] bold)
        {
            result = new float[Glyphs * Variants][];
            bold = new float[Glyphs * Variants][];
            int shift = Math.Max(1, (int)Math.Round(cellH / 16.0));   // a typewriter's bold: the same key struck again, a hair to the right
            FontFamily family = Typeface.Family;
            float em = cellH * Look.FontEm;
            float ascent = family.GetCellAscent(FontStyle.Regular) * em / family.GetEmHeight(FontStyle.Regular);
            float baseline = pad + cellH * 0.74f;
            using (var bmp = new Bitmap(maskW, maskH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font(family, em, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                fmt.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
                var raw = new int[maskW * maskH];
                for (int i = 0; i < Glyphs; i++)
                {
                    string ch = ((char)(33 + i)).ToString();
                    g.Clear(Color.Black);
                    float w = g.MeasureString(ch, font, PointF.Empty, fmt).Width;
                    g.DrawString(ch, font, Brushes.White, pad + (cellW - w) / 2f, baseline - ascent, fmt);
                    BitmapData d = bmp.LockBits(new Rectangle(0, 0, maskW, maskH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(d.Scan0, raw, 0, raw.Length);
                    bmp.UnlockBits(d);
                    for (int v = 0; v < Variants; v++)
                    {
                        var m = new float[raw.Length];
                        float[] tex = RibbonTexture();
                        var b = new float[raw.Length];
                        for (int k = 0; k < raw.Length; k++)
                        {
                            float a = ((raw[k] >> 16) & 0xFF) / 255f;
                            m[k] = a * tex[k];
                            int x = k % maskW;
                            float s = 0f;
                            for (int o = 1; o <= shift; o++) if (x - o >= 0) s = Math.Max(s, ((raw[k - o] >> 16) & 0xFF) / 255f);
                            b[k] = Math.Min(1f, Math.Max(a, s)) * tex[k];
                        }
                        result[i * Variants + v] = m;
                        bold[i * Variants + v] = b;
                    }
                }
            }
        }

        // A soft, uneven inking pattern: mostly full ink, some thinner patches.
        float[] RibbonTexture()
        {
            var noise = new float[maskW * maskH];
            for (int k = 0; k < noise.Length; k++) noise[k] = (float)rng.NextDouble();
            var tex = new float[noise.Length];
            for (int y = 0; y < maskH; y++)
                for (int x = 0; x < maskW; x++)
                {
                    float s = 0; int c = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx < 0 || yy < 0 || xx >= maskW || yy >= maskH) continue;
                            s += noise[yy * maskW + xx]; c++;
                        }
                    float n = s / c;                                    // ~0.5, gently varying
                    tex[y * maskW + x] = Math.Min(1f, 0.55f + 0.9f * n); // ~0.75..1
                }
            return tex;
        }

        // ---- simulation ----

        public void Render(double t)
        {
            double rainT = t - Look.DissolveSeconds - Look.RainDelay;
            if (t < Look.DissolveSeconds)
            {
                Dissolve(t / Look.DissolveSeconds);
                return;
            }
            if (rainT > 0)
            {
                if (lastSim < 0) lastSim = 0;
                // Step in small pieces so a slow frame does not skip rows or bunch up drops.
                while (lastSim < rainT)
                {
                    double step = Math.Min(1 / 30.0, rainT - lastSim);
                    lastSim += step;
                    Advance(lastSim, (float)step);
                }
            }
            Draw((float)Math.Max(0, rainT));
        }

        void Advance(double now, float dt)
        {
            float tnow = (float)now;
            int n = rows * cols;

            // age, fade and occasionally change letters
            for (int i = 0; i < n; i++)
            {
                if (kind[i] == Locked) continue;
                if (glyph[i] < 0 && kind[i] != Releasing) continue;
                float age = tnow - birth[i];
                if (age >= life[i])
                {
                    glyph[i] = -1; prev[i] = -1; kind[i] = Normal;
                    continue;
                }
                if (kind[i] == Normal && age > Look.StrikeSeconds && rng.NextDouble() < Look.MutatePerSecond * dt)
                {
                    prev[i] = glyph[i];
                    glyph[i] = (short)rng.Next(Glyphs);
                    changed[i] = tnow;
                }
            }

            // a held phrase lets go
            if (phraseCol >= 0 && !double.IsNaN(holdUntil) && now >= holdUntil)
            {
                string text = Look.Phrases[phraseIndex];
                for (int k = 0; k < text.Length; k++)
                {
                    int i = (phraseStart + k) * cols + phraseCol;
                    kind[i] = Releasing; birth[i] = tnow; life[i] = Look.PhraseFadeSeconds;
                }
                phraseCol = -1; holdUntil = double.NaN;
                nextPhraseAt = now + Look.PhraseGapMin + rng.NextDouble() * (Look.PhraseGapMax - Look.PhraseGapMin);
            }

            // move drops and type the rows they reach
            foreach (Drop d in drops)
            {
                d.Head += d.Speed * dt;
                int target = (int)Math.Floor(d.Head);
                while (d.LastRow < target)
                {
                    d.LastRow++;
                    if (d.LastRow >= rows || d.LastRow > d.LineRow + 1) { d.Dead = true; break; }
                    Type(d, d.LastRow, tnow, now);
                }
            }
            drops.RemoveAll(x => x.Dead);

            // start a phrase
            if (phraseCol < 0 && now >= nextPhraseAt) StartPhrase(now);

            // start ordinary drops
            float ramp = Math.Min(1f, tnow / Look.RampSeconds);
            for (int c = 0; c < cols; c++)
            {
                if (c == phraseCol) continue;
                Drop last = lastDrop[c];
                if (last != null && !last.Dead && last.Head < Look.MinGapRows) continue;
                if (rng.NextDouble() >= Look.SpawnPerColumn * ramp * dt) continue;
                lastDrop[c] = NewDrop(c, -1);
            }
        }

        Drop NewDrop(int c, int phrase)
        {
            var d = new Drop();
            d.Col = c;
            d.Speed = Look.MinSpeed + (float)rng.NextDouble() * (Look.MaxSpeed - Look.MinSpeed);
            float trailRows = Look.MinTrail + (float)rng.NextDouble() * (Look.MaxTrail - Look.MinTrail);
            d.TrailSeconds = trailRows / d.Speed;
            d.LineRow = colLine[c] + ((float)rng.NextDouble() * 2 - 1) * Look.FadeJitter * rows;
            d.BandStart = d.LineRow - Math.Min(Look.FadeBand * rows, Look.MaxBandShare * Math.Max(0f, d.LineRow));
            d.Head = -(float)rng.NextDouble();   // stagger the first row a little
            d.Phrase = phrase;
            drops.Add(d);
            return d;
        }

        void StartPhrase(double now)
        {
            int idx = rng.Next(Look.Phrases.Length);
            int len = Look.Phrases[idx].Length;
            // Columns where the whole phrase fits above the fade, and no drop is still above the phrase's rows.
            var options = new List<int>();
            for (int c = 0; c < cols; c++)
            {
                int room = (int)Math.Floor(colLine[c] - Look.FadeJitter * rows) - 1;
                if (room < len) continue;
                bool clear = true;
                foreach (Drop d in drops) if (d.Col == c && d.Head < room) { clear = false; break; }
                if (clear) options.Add(c);
            }
            if (options.Count == 0) { nextPhraseAt = now + 1; return; }
            int col = options[rng.Next(options.Count)];
            int maxStart = (int)Math.Floor(colLine[col] - Look.FadeJitter * rows) - 1 - len;
            phraseCol = col; phraseIndex = idx; holdUntil = double.NaN;
            phraseStart = rng.Next(Math.Max(1, maxStart / 2 + 1));   // upper half of the room, so it reads well
            lastDrop[col] = NewDrop(col, idx);
            lastDrop[col].PhraseStart = phraseStart;
        }

        void Type(Drop d, int r, float tnow, double now)
        {
            int i = r * cols + d.Col;
            if (kind[i] == Locked) return;
            if (d.Phrase >= 0 && r >= d.PhraseStart && r < d.PhraseStart + Look.Phrases[d.Phrase].Length)
            {
                char ch = char.ToUpperInvariant(Look.Phrases[d.Phrase][r - d.PhraseStart]);   // phrases print in capitals
                glyph[i] = ch == ' ' ? (short)-1 : (short)(ch - 33);
                kind[i] = Locked; ink[i] = Look.PhraseGray;
                posAlpha[i] = 1f; inkVar[i] = 1f;
                if (r == d.PhraseStart + Look.Phrases[d.Phrase].Length - 1)
                    holdUntil = now + Look.HoldMin + rng.NextDouble() * (Look.HoldMax - Look.HoldMin);
            }
            else
            {
                float center = r + 0.5f;
                float a = center <= d.BandStart ? 1f : 1f - (center - d.BandStart) / Math.Max(1f, d.LineRow - d.BandStart);
                if (a <= 0.01f) { glyph[i] = -1; kind[i] = Normal; return; }
                glyph[i] = (short)rng.Next(Glyphs);
                kind[i] = Normal; ink[i] = Look.InkGray;
                posAlpha[i] = Math.Min(1f, a);
                inkVar[i] = 0.8f + 0.2f * (float)rng.NextDouble();
                life[i] = d.TrailSeconds * (0.8f + 0.4f * (float)rng.NextDouble());
            }
            prev[i] = -1; changed[i] = -100f; birth[i] = tnow;
            jx[i] = (sbyte)rng.Next(-jitter, jitter + 1);
            jy[i] = (sbyte)rng.Next(-jitter, jitter + 1);
            variant[i] = (byte)rng.Next(Variants);
        }

        // ---- drawing ----

        void Dissolve(double p)
        {
            // Eased progress; each speck flips to paper when progress passes its grain value.
            p = p * p * (3 - 2 * p);
            int threshold = (int)(p * 256);
            int paperArgb = paper[0];
            Parallel.For(0, height, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int k = row + x;
                    Pixels[k] = grain[k] < threshold ? paperArgb : (desktop != null ? desktop[k] | unchecked((int)0xFF000000) : unchecked((int)0xFF000000));
                }
            });
        }

        void Draw(float tnow)
        {
            Array.Copy(paper, Pixels, Pixels.Length);
            // Letters spill a few pixels past their cell, so rows two apart never touch: draw even rows, then odd.
            for (int parity = 0; parity < 2; parity++)
            {
                int p = parity;
                Parallel.For(0, (rows - p + 1) / 2, h =>
                {
                    int r = h * 2 + p;
                    for (int c = 0; c < cols; c++) DrawCell(r * cols + c, r, c, tnow);
                });
            }
        }

        void DrawCell(int i, int r, int c, float tnow)
        {
            int g = glyph[i];
            if (g < 0) return;
            float age = tnow - birth[i];
            float alpha = posAlpha[i] * inkVar[i];
            if (kind[i] != Locked)
            {
                float f = 1f - age / Math.Max(0.01f, life[i]);
                if (f <= 0f) return;
                alpha *= kind[i] == Releasing ? f : (float)Math.Pow(f, 0.7);
            }
            if (alpha <= 0.01f) return;

            float gray = ink[i];
            if (kind[i] == Normal && age < Look.StrikeSeconds) gray *= age / Look.StrikeSeconds;   // the strike

            float[][] set = kind[i] == Normal ? masks : boldMasks;   // phrases print in bold
            float[] m = set[g * Variants + variant[i]];
            float[] mPrev = null;
            float morph = 1f;
            if (prev[i] >= 0)
            {
                morph = (tnow - changed[i]) / Look.MorphSeconds;
                if (morph < 1f) mPrev = set[prev[i] * Variants + variant[i]];
                else prev[i] = -1;
            }

            int x0 = originX + c * cellW - pad + jx[i];
            int y0 = originY + r * cellH - pad + jy[i];
            for (int my = 0; my < maskH; my++)
            {
                int py = y0 + my;
                if (py < 0 || py >= height) continue;
                int row = py * width, mrow = my * maskW;
                for (int mx = 0; mx < maskW; mx++)
                {
                    int px = x0 + mx;
                    if (px < 0 || px >= width) continue;
                    float cov = m[mrow + mx];
                    if (mPrev != null) cov = mPrev[mrow + mx] + (cov - mPrev[mrow + mx]) * morph;
                    float a = cov * alpha;
                    if (a < 0.004f) continue;
                    int k = row + px;
                    int dst = Pixels[k];
                    int dr = (dst >> 16) & 0xFF, dg = (dst >> 8) & 0xFF, db = dst & 0xFF;
                    dr += (int)((gray - dr) * a); dg += (int)((gray - dg) * a); db += (int)((gray - db) * a);
                    Pixels[k] = unchecked((int)0xFF000000) | (dr << 16) | (dg << 8) | db;
                }
            }
        }
    }

    sealed class SaverForm : Form
    {
        readonly Rain rain;
        readonly Bitmap frame;
        readonly Stopwatch clock;
        readonly bool preview;
        readonly IntPtr previewParent;
        readonly System.Windows.Forms.Timer timer;
        Point startMouse;

        public SaverForm(Rectangle bounds, int[] desktop, int seed, Stopwatch clock, IntPtr previewParent)
        {
            this.clock = clock;
            this.previewParent = previewParent;
            preview = previewParent != IntPtr.Zero;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            Bounds = bounds;
            if (!preview) TopMost = true;

            rain = new Rain(bounds.Width, bounds.Height, desktop, seed);
            frame = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), PixelFormat.Format32bppPArgb);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 30;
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
            Tick();   // the first frame is the desktop itself, so the window appears without a flash
            Shown += delegate { timer.Start(); };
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
            rain.Render(clock.Elapsed.TotalSeconds);
            var rect = new Rectangle(0, 0, frame.Width, frame.Height);
            BitmapData data = frame.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(rain.Pixels, 0, data.Scan0, rain.Pixels.Length);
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

        static int[] Capture(Rectangle bounds)
        {
            try
            {
                using (var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                    var px = new int[bounds.Width * bounds.Height];
                    BitmapData d = bmp.LockBits(new Rectangle(Point.Empty, bounds.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(d.Scan0, px, 0, px.Length);
                    bmp.UnlockBits(d);
                    return px;
                }
            }
            catch (Exception) { return null; }   // e.g. a locked session: dissolve from black instead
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
                    "ASCII Typewriter Rain screensaver\n\n" +
                    "Typeface: EB Garamond (SIL Open Font License).\n\n" +
                    "There are no settings.",
                    "ASCII Typewriter Rain", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (mode == "/r")
            {
                // Test hook: /r <out.png> <seconds> <width> <height> [seed] renders one frame to a file.
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                double at = double.Parse(args[2], inv);
                int w = int.Parse(args[3]), h = int.Parse(args[4]);
                int seed = args.Length > 5 ? int.Parse(args[5]) : 1;
                var fake = new int[w * h];   // a stand-in desktop: a dark blue gradient
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        fake[y * w + x] = unchecked((int)0xFF000000) | (20 << 16) | ((40 + 60 * y / h) << 8) | (90 + 100 * x / w);
                var sw = Stopwatch.StartNew();
                var r = new Rain(w, h, fake, seed);
                long setup = sw.ElapsedMilliseconds; sw.Restart();
                int frames = 0;
                for (double t = 0; t < at; t += 1 / 30.0) { r.Render(t); frames++; }
                r.Render(at); frames++;
                Console.WriteLine("setup " + setup + " ms, " + (sw.ElapsedMilliseconds / (double)frames).ToString("0.0") + " ms per frame");
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(r.Pixels, 0, d.Scan0, r.Pixels.Length);
                    bmp.UnlockBits(d);
                    bmp.Save(args[1], ImageFormat.Png);
                }
                return;
            }

            var clock = new Stopwatch();
            var forms = new List<Form>();
            int seed0 = Environment.TickCount;
            if (mode == "/p")
            {
                long hwnd;
                if (arg == null || !long.TryParse(arg, out hwnd)) return;
                var parent = new IntPtr(hwnd);
                Native.RECT rc;
                Native.GetClientRect(parent, out rc);
                forms.Add(new SaverForm(new Rectangle(0, 0, rc.Right - rc.Left, rc.Bottom - rc.Top), null, seed0, clock, parent));
            }
            else
            {
                // Grab every screen before any window covers it.
                Screen[] screens = Screen.AllScreens;
                var shots = new int[screens.Length][];
                for (int i = 0; i < screens.Length; i++) shots[i] = Capture(screens[i].Bounds);
                for (int i = 0; i < screens.Length; i++)
                    forms.Add(new SaverForm(screens[i].Bounds, shots[i], seed0 + 7919 * i, clock, IntPtr.Zero));
            }
            clock.Start();
            foreach (Form f in forms) f.Show();
            Application.Run();
        }
    }
}
