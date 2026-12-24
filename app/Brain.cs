// Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
// BrainUp: the digit-brain of the startup screen, the same as on the site (index.html).
// The site draws it in WebGL2; here it's the same computation done by the processor:
// the 3D model (NIH 3D, CC BY 4.0) is rendered into a small image (1 pixel = 1 character),
// lit like on the site, then each cell becomes a "heavier" digit where the area is bright.
using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BrainUp {

class BrainModel {
    public float[] W;      // centered positions, ~[-1, 1] (x, y, z)
    public float[] N;      // normals
    public int[] I;        // triangles

    static readonly Lazy<BrainModel> shared = new Lazy<BrainModel>(Load);   // the opening screen and the Boost page draw the same one
    public static BrainModel Shared { get { return shared.Value; } }

    // Data: app\brain.bin.gz, the same binary file as brain-data.js (see tools\pack_brain.py), compressed.
    public static BrainModel Load() {
        byte[] b;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("brain.bin.gz"))
        using (var z = new GZipStream(s, CompressionMode.Decompress))
        using (var m = new MemoryStream()) { z.CopyTo(m); b = m.ToArray(); }

        var lo = new float[3]; var hi = new float[3];
        for (int k = 0; k < 3; k++) { lo[k] = BitConverter.ToSingle(b, k * 4); hi[k] = BitConverter.ToSingle(b, 12 + k * 4); }
        int count = BitConverter.ToInt32(b, 24);
        int nv = 0, ni = 0;
        for (int m = 0; m < count; m++) { nv += BitConverter.ToInt32(b, 28 + m * 8); ni += BitConverter.ToInt32(b, 32 + m * 8); }
        float scale = 2 / Math.Max(hi[0] - lo[0], Math.Max(hi[1] - lo[1], hi[2] - lo[2]));
        var r = new BrainModel { W = new float[nv * 3], N = new float[nv * 3], I = new int[ni] };
        int off = 28 + count * 8, v0 = 0, i0 = 0;
        for (int m = 0; m < count; m++) {
            int mv = BitConverter.ToInt32(b, 28 + m * 8), mi = BitConverter.ToInt32(b, 32 + m * 8);
            for (int v = 0; v < mv; v++)
                for (int k = 0; k < 3; k++) {
                    float p = lo[k] + (BitConverter.ToInt16(b, off + v * 8 + k * 2) + 32767f) / 65534f * (hi[k] - lo[k]);
                    r.W[(v0 + v) * 3 + k] = (p - (lo[k] + hi[k]) / 2) * scale;
                }
            off += mv * 8;
            for (int v = 0; v < mv; v++)
                for (int k = 0; k < 3; k++) r.N[(v0 + v) * 3 + k] = Math.Max(-1f, (sbyte)b[off + v * 4 + k] / 127f);
            off += mv * 4;
            for (int i = 0; i < mi; i++) r.I[i0 + i] = v0 + BitConverter.ToInt32(b, off + i * 4);
            off += mi * 4;
            v0 += mv; i0 += mi;
        }
        return r;
    }
}

// Computes the digit-brain frames into a pixel buffer (BGRA).
class BrainRenderer {
    const string Digits = "1742359608";          // from the lightest digit to the heaviest
    readonly BrainModel model;
    readonly int W, H, cw, ch, cols, rows;
    readonly byte[][] atlas;                     // the 10 digits, white on black, at cell size
    readonly float[] sx, sy, sz, sw, vx, vy, vz, nx, ny, nz;
    readonly float[] zbuf; readonly int[] tri; readonly float[] b1, b2;
    readonly float[] scene;                      // brain color per cell (r, g, b), -1: background
    public readonly int[] Pixels;
    readonly float bgR, bgG, bgB;
    public double Rx = .15, Ry = 1.2;
    public double Charge = 1;                    // 0: at rest (scrub green), 1: boosting (cortex pink)
    public double Distance = 4.4; public bool Fade;   // Fade: the background digits thin out toward the edges
    double doneRx = double.NaN, doneRy;          // the angle already projected

    public BrainRenderer(BrainModel m, int width, int height, double dpi, Color bg) {
        model = m; W = width; H = height;
        ch = (int)Math.Round(14 * dpi);
        var face = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        cw = (int)Math.Round(new FormattedText("0", Sys.Fr, FlowDirection.LeftToRight, face, ch, Brushes.White, 1).WidthIncludingTrailingWhitespace);
        cols = (W + cw - 1) / cw; rows = (H + ch - 1) / ch;
        atlas = new byte[10][];
        for (int d = 0; d < 10; d++) {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, cw, ch));
                var t = new FormattedText(Digits[d].ToString(), Sys.Fr, FlowDirection.LeftToRight, face, ch, Brushes.White, 1);
                dc.DrawText(t, new Point((cw - t.WidthIncludingTrailingWhitespace) / 2, (ch - t.Height) / 2 + 1));
            }
            var bmp = new RenderTargetBitmap(cw, ch, 96, 96, PixelFormats.Pbgra32); bmp.Render(dv);
            var px = new int[cw * ch]; bmp.CopyPixels(px, cw * 4, 0);
            atlas[d] = new byte[cw * ch];
            for (int i = 0; i < px.Length; i++) atlas[d][i] = (byte)((px[i] >> 16) & 255);
        }
        int nv = m.W.Length / 3;
        sx = new float[nv]; sy = new float[nv]; sz = new float[nv]; sw = new float[nv];
        vx = new float[nv]; vy = new float[nv]; vz = new float[nv]; nx = new float[nv]; ny = new float[nv]; nz = new float[nv];
        zbuf = new float[cols * rows]; tri = new int[cols * rows]; b1 = new float[cols * rows]; b2 = new float[cols * rows];
        scene = new float[cols * rows * 3];
        Pixels = new int[W * H];
        bgR = bg.R / 255f; bgG = bg.G / 255f; bgB = bg.B / 255f;
    }

    static double Fract(double x) { return x - Math.Floor(x); }
    static double Hash(double x, double y, double z) {
        x = Fract(x * .1031); y = Fract(y * .1030); z = Fract(z * .0973);
        double d = x * (y + 33.33) + y * (x + 33.33) + z * (z + 33.33);   // dot(p, p.yxz + 33.33)
        x += d; y += d; z += d;
        return Fract((x + y) * z);
    }
    static double Mix(double a, double b, double t) { return a + (b - a) * t; }
    static double Noise(double x, double y, double z) {
        double ix = Math.Floor(x), iy = Math.Floor(y), iz = Math.Floor(z), fx = x - ix, fy = y - iy, fz = z - iz;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
        return Mix(Mix(Mix(Hash(ix, iy, iz), Hash(ix + 1, iy, iz), fx), Mix(Hash(ix, iy + 1, iz), Hash(ix + 1, iy + 1, iz), fx), fy),
                   Mix(Mix(Hash(ix, iy, iz + 1), Hash(ix + 1, iy, iz + 1), fx), Mix(Hash(ix, iy + 1, iz + 1), Hash(ix + 1, iy + 1, iz + 1), fx), fy), fz);
    }
    static double Smooth(double a, double b, double x) { double t = Math.Max(0, Math.Min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); }
    static double H2(double cx, double cy, double s) { return Fract(Math.Sin(cx * 12.9898 + cy * 78.233 + s * 17.31) * 43758.5453); }

    public static double[] Times = new double[4];

    void Project() {
        var clk = System.Diagnostics.Stopwatch.StartNew();
        // pass 1: the 3D brain, small (cols x rows), like the site's first render
        double aspect = (double)W / H, f = 1 / Math.Tan((aspect < 1 ? .9 : .55) / 2), near = .1, far = 20, nf = 1 / (near - far);
        double dist = aspect < 1 ? 5.2 : Distance;
        double cx = Math.Cos(Rx), sxr = Math.Sin(Rx), cy = Math.Cos(Ry), syr = Math.Sin(Ry);
        float[] P = model.W, Nn = model.N;
        System.Threading.Tasks.Parallel.For(0, sx.Length, v => {
            double px = P[v * 3], py = P[v * 3 + 1], pz = P[v * 3 + 2];
            double ex = cy * px + syr * pz, ey = sxr * syr * px + cx * py - sxr * cy * pz, ez = -cx * syr * px + sxr * py + cx * cy * pz - dist;
            vx[v] = (float)ex; vy[v] = (float)ey; vz[v] = (float)ez;
            double w = -ez;
            sx[v] = (float)((f / aspect * ex / w + 1) * .5 * cols); sy[v] = (float)((f * ey / w + 1) * .5 * rows);
            sz[v] = (float)(((far + near) * nf * ez + 2 * far * near * nf) / w); sw[v] = (float)w;
            double qx = Nn[v * 3], qy = Nn[v * 3 + 1], qz = Nn[v * 3 + 2];
            nx[v] = (float)(cy * qx + syr * qz); ny[v] = (float)(sxr * syr * qx + cx * qy - sxr * cy * qz); nz[v] = (float)(-cx * syr * qx + sxr * qy + cx * cy * qz);
        });
        Times[0] += clk.Elapsed.TotalMilliseconds; clk.Restart();
        for (int i = 0; i < zbuf.Length; i++) { zbuf[i] = float.MaxValue; tri[i] = -1; }
        int[] I = model.I;
        // sort in parallel: most triangles are smaller than a cell and touch no cell center
        const int parts = 64; int nt = I.Length / 3;
        var cand = new System.Collections.Generic.List<int>[parts];
        System.Threading.Tasks.Parallel.For(0, parts, part => {
            var l = new System.Collections.Generic.List<int>();
            for (int t3 = nt * part / parts, end = nt * (part + 1) / parts; t3 < end; t3++) {
                int k = t3 * 3; int a = I[k], b = I[k + 1], c = I[k + 2];
                if (Math.Ceiling(Math.Min(sx[a], Math.Min(sx[b], sx[c])) - .5f) > Math.Floor(Math.Max(sx[a], Math.Max(sx[b], sx[c])) - .5f)) continue;
                if (Math.Ceiling(Math.Min(sy[a], Math.Min(sy[b], sy[c])) - .5f) > Math.Floor(Math.Max(sy[a], Math.Max(sy[b], sy[c])) - .5f)) continue;
                l.Add(k);
            }
            cand[part] = l;
        });
        foreach (var list in cand) foreach (int k in list) {
            int a = I[k], b = I[k + 1], c = I[k + 2];
            float ax = sx[a], ay = sy[a], bx = sx[b], by = sy[b], qx = sx[c], qy = sy[c];
            int x0 = Math.Max(0, (int)Math.Ceiling(Math.Min(ax, Math.Min(bx, qx)) - .5f)), x1 = Math.Min(cols - 1, (int)Math.Floor(Math.Max(ax, Math.Max(bx, qx)) - .5f));
            if (x0 > x1) continue;
            int y0 = Math.Max(0, (int)Math.Ceiling(Math.Min(ay, Math.Min(by, qy)) - .5f)), y1 = Math.Min(rows - 1, (int)Math.Floor(Math.Max(ay, Math.Max(by, qy)) - .5f));
            if (y0 > y1) continue;
            float area = (bx - ax) * (qy - ay) - (by - ay) * (qx - ax);
            if (area == 0) continue;
            float inv = 1 / area;
            for (int y = y0; y <= y1; y++) {
                float py = y + .5f;
                for (int x = x0; x <= x1; x++) {
                    float px = x + .5f;
                    float w0 = ((bx - px) * (qy - py) - (by - py) * (qx - px)) * inv;
                    float w1 = ((qx - px) * (ay - py) - (qy - py) * (ax - px)) * inv;
                    float w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    float z = w0 * sz[a] + w1 * sz[b] + w2 * sz[c];
                    int o = y * cols + x;
                    if (z < -1 || z >= zbuf[o]) continue;
                    zbuf[o] = z; tri[o] = k; b1[o] = w1; b2[o] = w2;
                }
            }
        }
        Times[1] += clk.Elapsed.TotalMilliseconds;
    }

    public void Frame(double t, double reveal) {
        if (Rx != doneRx || Ry != doneRy) { Project(); doneRx = Rx; doneRy = Ry; }   // most of the cost: skipped while the brain is still
        var clk = System.Diagnostics.Stopwatch.StartNew();
        float[] P = model.W; int[] I = model.I;
        // lighting of each cell: the same shader as the site
        double kx = -.5, ky = .8, kz = .6, kl = Math.Sqrt(kx * kx + ky * ky + kz * kz); kx /= kl; ky /= kl; kz /= kl;
        double fx = .7, fy = -.2, fz = .5, fl = Math.Sqrt(fx * fx + fy * fy + fz * fz); fx /= fl; fy /= fl; fz /= fl;
        double tr = Mix(.74, 1.25, Charge), tg = Mix(1.02, .78, Charge), tb = Mix(.94, .88, Charge), pulse = Mix(.35, 1.1, Charge);
        System.Threading.Tasks.Parallel.For(0, tri.Length, o => {
            if (tri[o] < 0) { scene[o * 3] = -1; return; }
            int k = tri[o], a = I[k], b = I[k + 1], c = I[k + 2];
            // perspective-correct interpolation, as on the graphics card
            double q1 = b1[o] / sw[b], q2 = b2[o] / sw[c], q0 = (1 - b1[o] - b2[o]) / sw[a], qs = q0 + q1 + q2; q0 /= qs; q1 /= qs; q2 /= qs;
            double Nx = q0 * nx[a] + q1 * nx[b] + q2 * nx[c], Ny = q0 * ny[a] + q1 * ny[b] + q2 * ny[c], Nz = q0 * nz[a] + q1 * nz[b] + q2 * nz[c];
            double nl = Math.Sqrt(Nx * Nx + Ny * Ny + Nz * Nz); if (nl == 0) nl = 1; Nx /= nl; Ny /= nl; Nz /= nl;
            double Vx = -(q0 * vx[a] + q1 * vx[b] + q2 * vx[c]), Vy = -(q0 * vy[a] + q1 * vy[b] + q2 * vy[c]), Vz = -(q0 * vz[a] + q1 * vz[b] + q2 * vz[c]);
            double vl = Math.Sqrt(Vx * Vx + Vy * Vy + Vz * Vz); Vx /= vl; Vy /= vl; Vz /= vl;
            double ndv = Nx * Vx + Ny * Vy + Nz * Vz;
            if (ndv < 0) { Nx = -Nx; Ny = -Ny; Nz = -Nz; ndv = -ndv; }   // double-sided model
            double nk = Nx * kx + Ny * ky + Nz * kz;
            double wrap = Math.Max((nk + .35) / 1.35, 0), fil = Math.Max(Nx * fx + Ny * fy + Nz * fz, 0), hemi = .5 + .5 * Ny;
            double rim = Math.Pow(1 - Math.Max(ndv, 0), 2.5);
            double rx = 2 * nk * Nx - kx, ry = 2 * nk * Ny - ky, rz = 2 * nk * Nz - kz;           // reflect(-key, n)
            double spec = Math.Pow(Math.Max(rx * Vx + ry * Vy + rz * Vz, 0), 24) * .12;
            double cr = .88 * (wrap * 1.00 * .85 + fil * .55 * .25 + Mix(.16, .3, hemi));
            double cg = .84 * (wrap * .97 * .85 + fil * .60 * .25 + Mix(.13, .28, hemi));
            double cb = .80 * (wrap * .93 * .85 + fil * .70 * .25 + Mix(.12, .27, hemi));
            double sh = Math.Pow(1 - wrap, 3) * .06; cr += .9 * sh; cg += .45 * sh; cb += .3 * sh;
            cr += spec + rim * .35; cg += spec + rim * .72 * .35; cb += spec + rim * .4 * .35;
            cr *= tr; cg *= tg; cb *= tb;
            // nerve impulses: bright threads sliding over the surface
            double wx = q0 * P[a * 3] + q1 * P[b * 3] + q2 * P[c * 3], wy = q0 * P[a * 3 + 1] + q1 * P[b * 3 + 1] + q2 * P[c * 3 + 1], wz = q0 * P[a * 3 + 2] + q1 * P[b * 3 + 2] + q2 * P[c * 3 + 2];
            double fn = Noise(wx * 3, wy * 3, wz * 3) * 22 + Noise(wx * 7, wy * 7, wz * 7) * 4;
            double wave = Smooth(.975, 1, Math.Sin(fn - t * 2.2)) * Smooth(.55, .75, Noise(wx * 1.5 + t * .08, wy * 1.5 + t * .08, wz * 1.5 + t * .08));
            cr += wave * pulse; cg += .84 * wave * pulse; cb += .62 * wave * pulse;
            // the site's texture is 8-bit: colors clamped to [0, 1]
            scene[o * 3] = (float)Math.Min(1, cr * reveal); scene[o * 3 + 1] = (float)Math.Min(1, cg * reveal); scene[o * 3 + 2] = (float)Math.Min(1, cb * reveal);
        });

        Times[2] += clk.Elapsed.TotalMilliseconds; clk.Restart();
        // pass 2: the digit screen
        double tick = Math.Floor(t * 8);
        int bgPx = Pack(bgR, bgG, bgB);
        System.Threading.Tasks.Parallel.For(0, rows, gy => {
            int top = Math.Max(0, H - (gy + 1) * ch), bottom = Math.Min(H, H - gy * ch);   // the pixel rows of this row
            for (int i = top * W; i < bottom * W; i++) Pixels[i] = bgPx;
            for (int gx = 0; gx < cols; gx++) {
                int o = gy * cols + gx; int idx; double r, g, bl;
                if (scene[o * 3] < 0) {   // background: a few dark digits that change slowly
                    double h = H2(gx, gy, Math.Floor(t * .6 + H2(gx, gy, 1) * 9));
                    if (h > .2) continue;
                    if (Fade) { double ex = 2.0 * gx / cols - 1, ey = 2.0 * gy / rows - 1; if (H2(gx, gy, 3) < 1.5 * (ex * ex + ey * ey)) continue; }
                    idx = (int)Math.Floor(h / .2 * 10); r = .11; g = .20; bl = .18;
                } else {
                    double sr = scene[o * 3], sg = scene[o * 3 + 1], sb = scene[o * 3 + 2];
                    double L = Math.Pow(sr * .3 + sg * .59 + sb * .11, 2.4);   // boosted contrast: the grooves stand out
                    idx = (int)Math.Floor(Math.Max(0, Math.Min(.999, L * 1.3)) * 10);
                    if (H2(gx, gy, tick) > .88) idx = (int)((idx + 1 + Math.Floor(H2(gx, gy, tick + .5) * 3)) % 10);   // the digits "compute"
                    double m = .3 + 1.1 * L; r = Math.Min(1, sr * m); g = Math.Min(1, sg * m); bl = Math.Min(1, sb * m);
                }
                Blit(gx, gy, Math.Min(9, Math.Max(0, idx)), r, g, bl);
            }
        });
        Times[3] += clk.Elapsed.TotalMilliseconds;
    }

    // Cell (gx, gy) starts from the bottom of the image, as on the graphics card.
    void Blit(int gx, int gy, int idx, double r, double g, double b) {
        byte[] mask = atlas[idx];
        int top = H - (gy + 1) * ch, left = gx * cw;
        for (int y = 0; y < ch; y++) {
            int py = top + y; if (py < 0 || py >= H) continue;
            for (int x = 0; x < cw; x++) {
                int px = left + x; if (px >= W) break;
                float m = mask[y * cw + x] / 255f; if (m == 0) continue;
                Pixels[py * W + px] = Pack((float)(r * m + bgR * (1 - m)), (float)(g * m + bgG * (1 - m)), (float)(b * m + bgB * (1 - m)));
            }
        }
    }

    static int Pack(float r, float g, float b) {
        return (255 << 24) | ((int)(Math.Min(1, r) * 255 + .5f) << 16) | ((int)(Math.Min(1, g) * 255 + .5f) << 8) | (int)(Math.Min(1, b) * 255 + .5f);
    }
}

// Startup screen: the brain spins while the app gets ready. It has its own thread
// to stay smooth while the main window loads.
static class Splash {
    static readonly ManualResetEvent ready = new ManualResetEvent(false);
    static Dispatcher dispatcher; static Window window;

    // Only for test launches (--solo): what the startup screen does.
    static void Trace(string s) { if (Environment.GetCommandLineArgs().Contains("--solo")) try { File.AppendAllText(Path.Combine(App.DataDir, "errors.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + Environment.NewLine); } catch { } }

    public static bool Busy { get; private set; }

    // Can be restarted: each time the app is reopened.
    public static void Start() {
        Busy = true; ready.Reset(); closed = false; dispatcher = null; window = null;
        var t = new Thread(() => {
            try { Run(); }
            catch (Exception e) {
                ready.Set(); Busy = false;   // the app opens anyway, without the startup screen
                try { File.AppendAllText(Path.Combine(App.DataDir, "errors.txt"), DateTime.Now + " startup screen: " + e + Environment.NewLine); } catch { }
            }
        });
        t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
    }

    static void Run() {
        dispatcher = Dispatcher.CurrentDispatcher;
        var bg = Theme.Ground.Color;
        window = new Window {
            Title = "BrainUp", Width = 980, Height = 620, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(bg), ShowInTaskbar = true
        };
        var img = new Image { Stretch = Stretch.Fill };
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 34) };
        title.Children.Add(new TextBlock { Text = "BrainUp", FontFamily = new FontFamily("Bahnschrift"), FontSize = 36, Foreground = Theme.Text, HorizontalAlignment = HorizontalAlignment.Center });
        title.Children.Add(new TextBlock { Text = "Click the brain to enter", FontFamily = new FontFamily("Segoe UI"), FontSize = 14, Foreground = Theme.Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        var shade = new Border { Height = 160, VerticalAlignment = VerticalAlignment.Bottom,
                                 Background = new LinearGradientBrush(Color.FromArgb(0, bg.R, bg.G, bg.B), Color.FromArgb(0xE6, bg.R, bg.G, bg.B), 90) };
        window.Content = new Grid { Children = { img, shade, title } };
        window.Show();

        double dpi = VisualTreeHelper.GetDpi(window).DpiScaleX;
        int w = (int)Math.Round(window.ActualWidth * dpi), h = (int)Math.Round(window.ActualHeight * dpi);
        var r = new BrainRenderer(BrainModel.Shared, w, h, dpi, bg);
        var bmp = new WriteableBitmap(w, h, 96 * dpi, 96 * dpi, PixelFormats.Bgr32, null);
        img.Source = bmp;
        var clock = System.Diagnostics.Stopwatch.StartNew(); double last = 0;
        // 30 images a second, then after 30 s without a click the brain holds still and only its digits move:
        // left open at Windows startup, this screen used a third of a processor core all day.
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        EventHandler frame = null;
        frame = (s, e) => {
            double t = clock.Elapsed.TotalSeconds, dt = Math.Min(.05, t - last); last = t;
            if (t < 30) r.Ry += dt * .18; else timer.Interval = TimeSpan.FromMilliseconds(250);
            r.Frame(t, Math.Min(1, t / 1.5));
            bmp.WritePixels(new Int32Rect(0, 0, w, h), r.Pixels, w * 4, 0);
        };
        frames = 0; frame += (s, e) => frames++;
        Trace("shown, " + w + "x" + h + " pixels");
        // The brain stays shown until you click it (or Enter, Space, Esc).
        window.Cursor = System.Windows.Input.Cursors.Hand;
        window.MouseLeftButtonUp += (s, e) => ready.Set();
        window.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Space || e.Key == System.Windows.Input.Key.Escape) ready.Set(); };
        if (Environment.GetCommandLineArgs().Contains("--solo")) {   // test launch: simulated click after 3 s
            var auto = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromSeconds(3) }; auto.Tick += (s, e) => { auto.Stop(); Trace("simulated click"); ready.Set(); }; auto.Start();
        }
        timer.Tick += frame; timer.Start();
        window.Closed += (s, e) => { Trace("closed after " + frames + " frames in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s"); closed = true; Busy = false; ready.Set(); timer.Stop(); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); };
        Dispatcher.Run();
    }

    // Shows the main window once the animation has played, then fades out the startup screen.
    public static async void ThenShow(Action show) {
        await System.Threading.Tasks.Task.Run(() => ready.WaitOne());
        show();
        var d = dispatcher; var main = SynchronizationContext.Current;
        if (d == null) return;
        var op = d.BeginInvoke(new Action(() => {   // no wait: the main window continues
            if (closed) return;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(350));
            fade.Completed += (s, e) => { window.Close(); if (main != null) main.Post(_ => show(), null); };   // the main window takes over
            window.BeginAnimation(UIElement.OpacityProperty, fade);
        }));
    }
    static bool closed; static volatile int frames;

    // For checking: launches the startup screen, saves it as PNG once the brain is fully lit, then closes it.
    public static int Test(string file) {
        Start();
        for (int i = 0; i < 150 && frames < 50; i++) Thread.Sleep(100);
        dispatcher.Invoke(new Action(() => {
            var root = (FrameworkElement)window.Content;
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32); bmp.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(file)) enc.Save(f);
        }));
        ready.Set();   // like a click
        bool ok = frames >= 50;
        dispatcher.Invoke(new Action(() => window.Close()));
        return ok ? 0 : 1;
    }

    // To check the rendering: one brain frame at time t, saved as PNG.
    public static void Snapshot(string file, double t) {
        var bg = Theme.Ground.Color;
        var r = new BrainRenderer(BrainModel.Load(), 980, 620, 1, bg) { Distance = 3.2, Fade = true };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        r.Ry += t * .18; r.Frame(t, Math.Min(1, t / 1.5));
        long ms = sw.ElapsedMilliseconds; sw.Restart();
        for (int i = 0; i < 20; i++) r.Frame(t + i * .016, 1);
        Console.WriteLine("frame: " + ms + " ms, then " + sw.ElapsedMilliseconds / 20.0 + " ms on average (" + string.Join(" / ", BrainRenderer.Times.Select(x => (x / 21).ToString("0.0"))) + ")");
        var bmp = BitmapSource.Create(980, 620, 96, 96, PixelFormats.Bgr32, null, r.Pixels, 980 * 4);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(file)) enc.Save(f);
    }
}

// The brain on the Boost page. At rest only its digits move, a few times a second; it turns under the mouse
// and makes one full spin when the boost switches. It stops as soon as the window is in the background.
public class BrainView : Border {
    readonly Image img = new Image { Stretch = Stretch.Fill };
    readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    BrainRenderer r; WriteableBitmap bmp; double last, charge, target, spin; bool busy, drawn;

    public BrainView() {
        Child = img; Background = Brushes.Transparent;
        SizeChanged += (s, e) => { r = null; Tick(); };
        IsVisibleChanged += (s, e) => { if (IsVisible) { timer.Start(); Tick(); } else timer.Stop(); };
        timer.Tick += (s, e) => Tick();
    }

    public bool Charged {
        get { return target == 1; }
        set { double t = value ? 1 : 0; if (t == target) return; target = t; spin = 2 * Math.PI; timer.Interval = TimeSpan.FromMilliseconds(33); }
    }

    async void Tick() {
        if (busy || !IsVisible || ActualWidth < 40 || ActualHeight < 40) return;
        var w = Window.GetWindow(this); bool moving = spin > 0 || charge != target || IsMouseOver;
        timer.Interval = TimeSpan.FromMilliseconds(moving ? 33 : 160);
        if (drawn && r != null && !moving && (w == null || !w.IsActive)) return;
        busy = true;
        try {
            var model = await System.Threading.Tasks.Task.Run(() => BrainModel.Shared);
            if (r == null) {
                double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                int pw = (int)Math.Round(ActualWidth * dpi), ph = (int)Math.Round(ActualHeight * dpi);
                r = new BrainRenderer(model, pw, ph, dpi * .58, Theme.Ground.Color) { Charge = charge, Distance = 3.35, Fade = true };
                bmp = new WriteableBitmap(pw, ph, 96 * dpi, 96 * dpi, PixelFormats.Bgr32, null); img.Source = bmp;
            }
            double t = clock.Elapsed.TotalSeconds, dt = Math.Min(.1, t - last); last = t;
            if (spin > 0) { double step = Math.Min(spin, dt * (.6 + spin * 1.6)); spin -= step; if (spin < .01) spin = 0; r.Ry += step; }   // slows down as it lands
            else if (IsMouseOver) r.Ry += dt * .35;
            charge = charge < target ? Math.Min(target, charge + dt * 1.2) : Math.Max(target, charge - dt * 1.2); r.Charge = charge;
            var cur = r; var b = bmp;
            await System.Threading.Tasks.Task.Run(() => cur.Frame(t, 1));
            b.WritePixels(new Int32Rect(0, 0, b.PixelWidth, b.PixelHeight), cur.Pixels, b.PixelWidth * 4, 0);
            drawn = true;
        } finally { busy = false; }
    }
}
}
