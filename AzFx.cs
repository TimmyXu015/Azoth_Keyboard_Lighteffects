using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

// Lighting engine for ROG Azoth Extreme (ANSI). Uses AzHid for transport.
public static class AzFx
{
    // key geometry: x center (units), row, LED id, name — generated from G-Helper's Azoth layout
    public static readonly string[] Names;
    public static readonly double[] X;
    public static readonly int[] Row;
    public static readonly byte[] Led = {0x00,0x08,0x10,0x18,0x20,0x28,0x30,0x38,0x40,0x48,0x50,0x58,0x60,0x01,0x09,0x11,0x19,0x21,0x29,0x31,0x39,0x41,0x49,0x51,0x59,0x61,0x69,0x79,0x02,0x0A,0x12,0x1A,0x22,0x2A,0x32,0x3A,0x42,0x4A,0x52,0x5A,0x62,0x6A,0x7A,0x03,0x0B,0x13,0x1B,0x23,0x2B,0x33,0x3B,0x43,0x4B,0x53,0x5B,0x6B,0x7B,0x04,0x14,0x1C,0x24,0x2C,0x34,0x3C,0x44,0x4C,0x54,0x5C,0x64,0x74,0x7C,0x05,0x0D,0x15,0x35,0x55,0x5D,0x65,0x6D,0x75,0x7D};
    public const int N = 81;

    static AzFx()
    {
        string[][] rows = {
            new[]{"Esc:1","F1:1","F2:1","F3:1","F4:1","F5:1","F6:1","F7:1","F8:1","F9:1","F10:1","F11:1","F12:1"},
            new[]{"`:1","1:1","2:1","3:1","4:1","5:1","6:1","7:1","8:1","9:1","0:1","-:1","=:1","Bksp:2","Ins:1"},
            new[]{"Tab:1.5","Q:1","W:1","E:1","R:1","T:1","Y:1","U:1","I:1","O:1","P:1","[:1","]:1","\\:1.5","Del:1"},
            new[]{"Caps:1.75","A:1","S:1","D:1","F:1","G:1","H:1","J:1","K:1","L:1",";:1","':1","Enter:2.25","PgUp:1"},
            new[]{"Shift:2.25","Z:1","X:1","C:1","V:1","B:1","N:1","M:1",",:1",".:1","/:1","RShift:1.75","Up:1","PgDn:1"},
            new[]{"Ctrl:1.25","Win:1.25","Alt:1.25","Space:6.25","RAlt:1","Fn:1","RCtrl:1","Left:1","Down:1","Right:1"}
        };
        var n = new List<string>(); var x = new List<double>(); var r = new List<int>();
        for (int ri = 0; ri < rows.Length; ri++)
        {
            double cx = 0;
            foreach (var k in rows[ri])
            {
                int c = k.LastIndexOf(':');
                double w = double.Parse(k.Substring(c + 1), System.Globalization.CultureInfo.InvariantCulture);
                n.Add(k.Substring(0, c)); x.Add(cx + w / 2); r.Add(ri); cx += w;
            }
        }
        Names = n.ToArray(); X = x.ToArray(); Row = r.ToArray();
    }

    public static AzHid Open()
    {
        var p = AzHid.Paths("vid_0b05&pid_1b3f&mi_01");
        if (p.Count == 0) throw new IOException("Azoth Extreme control interface not found");
        var d = new AzHid(p[0]); d.TimeoutMs = 300; return d;
    }

    public static int Brightness = 100;

    // send one full per-key frame; rgb is N*3 bytes in key order
    public static bool SendFrame(AzHid d, byte[] rgb)
    {
        for (int i = 0; i < N; i += 14)
        {
            int cnt = Math.Min(14, N - i);
            byte[] p = new byte[5 + cnt * 4];
            p[1] = 0xC0; p[2] = 0x81; p[3] = (byte)cnt;
            for (int j = 0; j < cnt; j++)
            {
                int k = i + j;
                p[5 + j * 4] = Led[k];
                p[6 + j * 4] = (byte)(rgb[k * 3] * Brightness / 100);
                p[7 + j * 4] = (byte)(rgb[k * 3 + 1] * Brightness / 100);
                p[8 + j * 4] = (byte)(rgb[k * 3 + 2] * Brightness / 100);
            }
            if (d.XferFast(p) == null) return false;
        }
        return true;
    }

    public static byte[] Aura(byte mode, int speed, int bright, int[] c1, int[] c2, int[] c3, int colorMode)
    {
        byte[] p = new byte[19];
        p[1] = 0x51; p[2] = 0x2C; p[3] = mode; p[5] = (byte)speed; p[6] = (byte)Math.Min(100, bright);
        p[7] = (byte)colorMode; p[9] = 0x02;
        p[10] = (byte)c1[0]; p[11] = (byte)c1[1]; p[12] = (byte)c1[2];
        p[13] = (byte)c2[0]; p[14] = (byte)c2[1]; p[15] = (byte)c2[2];
        p[16] = (byte)c3[0]; p[17] = (byte)c3[1]; p[18] = (byte)c3[2];
        return p;
    }

    // ---------- software animation ----------
    static double Frac(double v) { return v - Math.Floor(v); }
    static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    static double Hash(int a, int b) { uint h = (uint)(a * 374761393 + b * 668265263); h = (h ^ (h >> 13)) * 1274126177; return (h ^ (h >> 16)) / 4294967295.0; }
    static void Mix(double[] a, double[] b, double t, double[] o) { for (int i = 0; i < 3; i++) o[i] = a[i] + (b[i] - a[i]) * t; }

    // palette: list of RGB stops (0-255)
    static void Pal(List<double[]> pal, double t, double[] o)
    {
        t = Frac(t) * pal.Count; int i = (int)t; double f = t - i;
        Mix(pal[i % pal.Count], pal[(i + 1) % pal.Count], f, o);
    }

    static double[] histL = new double[64], histR = new double[64]; static int histPos; static double lastAudioT = -1, envL, envR;
    static void AudioTick(double t)
    {
        if (t - lastAudioT < 0.03 && lastAudioT >= 0) return;
        lastAudioT = t;
        float[] p = AzAudio.Peaks();
        envL = Math.Max(p[0], envL * 0.86); envR = Math.Max(p[1], envR * 0.86);
        histPos = (histPos + 1) % 64; histL[histPos] = envL; histR[histPos] = envR;
    }
    static double Hist(double[] h, int back) { return h[((histPos - back) % 64 + 64) % 64]; }

    // ---- "wheel" (赤轮): three reels; sides scroll down, centre scrolls up; fast -> slow -> align (lock flash) -> accelerate
    static double wS, wV, wFlash;
    // speed profile (rows/s), one continuous cycle of WTm seconds, no stop: the low-speed flanks are the old sharp-peak curve
    // u = WA*(1-|x|^WN)^WM (|x| slightly rounded at 0), and the top is blunted with a soft cap v = u/(1+(u/WC)^WP)^(1/WP)
    // (peak ~16.3 rows/s, top 10% of speed ~15% of the cycle), and a soft floor of WF rows/s so it never looks stopped. Distance per cycle is a whole number of band pitches so the
    // zero-speed instant between cycles is aligned. Position comes from a cumulative table.
    const double WTh = 0.0, WTm = 9.0, WN = 0.855, WM = 1.3, WA = 26.26, WC = 20.3301, WP = 2, WDL = 0.03, WF = 2.5;
    const int WK = 4000;
    static double[] wCum; static double wD, wScale;
    static double WAbs(double x)
    {
        double ax = (Math.Sqrt(x * x + WDL * WDL) - WDL) / (Math.Sqrt(1 + WDL * WDL) - WDL);
        double u = WA * Math.Pow(Math.Max(0, 1 - Math.Pow(Math.Min(1, ax), WN)), WM);
        double v = u / Math.Pow(1 + Math.Pow(u / WC, WP), 1 / WP);
        return Math.Sqrt(WF * WF + v * v);   // soft speed floor: never slower than WF rows/s (slow scrolling read as standing still)
    }
    static void WheelInit()
    {
        wCum = new double[WK + 1];
        for (int i = 0; i < WK; i++) { double x0 = -1 + 2.0 * i / WK, x1 = -1 + 2.0 * (i + 1) / WK; wCum[i + 1] = wCum[i] + (WAbs(x0) + WAbs(x1)) / 2 * (2.0 / WK); }
        double dist = WTm / 2 * wCum[WK];
        wD = Math.Max(3, Math.Round(dist / 3) * 3); wScale = wD / dist;
    }
    public static void WheelState(double t, out double s, out double vn, out double flash)
    {
        if (wCum == null) WheelInit();
        double T = WTm + WTh, cyc = Math.Floor(t / T), tau = t - cyc * T, b = cyc * wD;
        flash = 0;
        if (tau < WTm)
        {
            double x = 2 * tau / WTm - 1, f = (x + 1) / 2 * WK; int i = Math.Min(WK - 1, (int)f); double fr = f - i;
            s = b + wScale * WTm / 2 * (wCum[i] + (wCum[i + 1] - wCum[i]) * fr);
            vn = wScale * WAbs(x) / WA;   // motion-blur tail follows absolute speed (1.0 = old 26 rows/s peak)
        }
        else { s = b + wD; vn = 0; }
    }
    static void WheelKey(double x, double y, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0], red = cols.Count > 1 ? cols[1] : cols[0], hot = cols.Count > 2 ? cols[2] : red;
        const double P = 3;
        int zone; double zc, zh;
        if (x < 4.6) { zone = 0; zc = 2.3; zh = 2.3; }
        else if (x > 5.6 && x < 10.4) { zone = 1; zc = 8.0; zh = 2.4; }
        else if (x > 11.4) { zone = 2; zc = 13.7; zh = 2.3; }
        else { zone = -1; zc = 0; zh = 1; }
        if (zone < 0) { c[0] = bg[0]; c[1] = bg[1]; c[2] = bg[2]; return; }   // hub gaps stay dark, always
        // two-row bands: sides scroll down (head offset by one row so all reels align on rows 0-1 and 3-4), centre scrolls up
        double q = zone == 1 ? y + wS : y - wS - 1;
        double ph = Frac(q / P);
        double ahead = zone == 1 ? P * (1 - ph) : P * ph;
        double behind = zone == 1 ? P * ph : P * (1 - ph);
        double tail = 0.30 + 1.25 * wV;
        double core = behind <= 1.0 ? 1.0 : Math.Exp(-(behind - 1.0) / tail);
        double I = Math.Max(Math.Exp(-Math.Pow(ahead / (0.30 + 0.25 * wV), 2)), core);
        I = Clamp01(Math.Pow(I, 0.8));
        double u = (x - zc) / zh; double shade = 0.86 + 0.14 * Math.Cos(Clamp01(Math.Abs(u)) * Math.PI / 2);
        Mix(bg, red, Clamp01(I * shade), c);
    }

    const int NStars = 9;
    static double[] gsX = new double[NStars], gsY = new double[NStars], gsW = new double[NStars], gsH = new double[NStars], gsPh = new double[NStars], gsR = new double[NStars];
    static void GlitchStars(double t)
    {
        for (int i = 0; i < NStars; i++)
        {
            double rate = 0.45 + 0.35 * Hash(i, 1), u = t * rate + Hash(i, 2) * 10; int slot = (int)Math.Floor(u);
            int b = slot * 7;
            double w = Math.Min(5, 1 + Math.Floor(Math.Pow(Hash(i, b + 3), 1.6) * 5)), h = Math.Min(5, 1 + Math.Floor(Math.Pow(Hash(i, b + 4), 1.6) * 5));
            gsW[i] = w; gsH[i] = h; gsX[i] = Hash(i, b + 5) * (16 - w); gsY[i] = Math.Floor(Hash(i, b + 6) * (6 - h + 1));
            gsPh[i] = u - slot; gsR[i] = Hash(i, b + 8);
        }
    }

    // ---- "balls" (弹球): colour discs bouncing off walls and each other; fixed-step physics so any frame rate gives the same motion
    const int NB = 6; const double BRP = 1.35, BDT = 1.0 / 120;
    static double[] bx = new double[NB], by = new double[NB], bvx = new double[NB], bvy = new double[NB];
    static double bT = -1;
    static List<double[]> sparks = new List<double[]>(); // x, y, t, i, j
    static void BallsInit()
    {
        bT = 0; sparks.Clear();
        for (int i = 0; i < NB; i++)
        {
            double ang = Hash(i, 11) * Math.PI * 2, sp = 6.5 + 2.5 * Hash(i, 12);
            bx[i] = 1.6 + i * 2.5; by[i] = i % 2 == 0 ? 1.3 : 3.7; bvx[i] = Math.Cos(ang) * sp; bvy[i] = Math.Sin(ang) * sp * 0.6;
        }
    }
    static void BallsStep()
    {
        double xmin = -0.5 + BRP, xmax = 16.0 - BRP, ymin = -0.5 + BRP * 0.8, ymax = 5.5 - BRP * 0.8;
        bT += BDT;
        for (int i = 0; i < NB; i++) { bx[i] += bvx[i] * BDT; by[i] += bvy[i] * BDT; }
        for (int i = 0; i < NB; i++)
        {
            if (bx[i] < xmin) { bx[i] = xmin; bvx[i] = Math.Abs(bvx[i]); sparks.Add(new double[] { bx[i] - BRP, by[i], bT, i, i }); }
            if (bx[i] > xmax) { bx[i] = xmax; bvx[i] = -Math.Abs(bvx[i]); sparks.Add(new double[] { bx[i] + BRP, by[i], bT, i, i }); }
            if (by[i] < ymin) { by[i] = ymin; bvy[i] = Math.Abs(bvy[i]); sparks.Add(new double[] { bx[i], by[i] - BRP, bT, i, i }); }
            if (by[i] > ymax) { by[i] = ymax; bvy[i] = -Math.Abs(bvy[i]); sparks.Add(new double[] { bx[i], by[i] + BRP, bT, i, i }); }
        }
        for (int i = 0; i < NB; i++)
            for (int j = i + 1; j < NB; j++)
            {
                double dx = bx[j] - bx[i], dy = by[j] - by[i], d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= 0 || d >= 2 * BRP) continue;
                double nx = dx / d, ny = dy / d, rv = (bvx[j] - bvx[i]) * nx + (bvy[j] - bvy[i]) * ny, ov = (2 * BRP - d) / 2;
                bx[i] -= nx * ov; by[i] -= ny * ov; bx[j] += nx * ov; by[j] += ny * ov;
                if (rv < 0)
                {
                    bvx[i] += rv * nx; bvy[i] += rv * ny; bvx[j] -= rv * nx; bvy[j] -= rv * ny;
                    sparks.Add(new double[] { (bx[i] + bx[j]) / 2, (by[i] + by[j]) / 2, bT, i, j });
                }
            }
        sparks.RemoveAll(sp => bT - sp[2] >= 0.4);
    }
    static void BallsRunTo(double t)
    {
        if (bT < 0 || t < bT - 1) BallsInit();
        int guard = 0;
        while (bT + BDT <= t && guard++ < 2400) BallsStep();
        if (bT + BDT <= t) bT = t; // after a long pause, skip ahead instead of replaying
    }
    static void BallsKey(double x, double y, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0]; int nc = Math.Max(1, cols.Count - 1);
        double I1 = 0, I2 = 0; int i1 = -1, i2 = -1;
        for (int i = 0; i < NB; i++)
        {
            double dx = x - bx[i], dy = (y - by[i]) * 1.05, d = Math.Sqrt(dx * dx + dy * dy);
            if (d >= 3.0) continue;
            double core = d < BRP ? 1 : Math.Max(0, 1 - (d - BRP) / 0.45);
            double halo = 0.22 * (1 - d / 3.0) * (1 - d / 3.0);
            double I = Math.Max(core, halo);
            if (I > I1) { I2 = I1; i2 = i1; I1 = I; i1 = i; } else if (I > I2) { I2 = I; i2 = i; }
        }
        c[0] = bg[0]; c[1] = bg[1]; c[2] = bg[2];
        if (i1 >= 0) { double[] col = cols[1 + i1 % nc]; Mix(bg, col, I1, c); }
        if (i2 >= 0) { double[] col = cols[1 + i2 % nc]; for (int ch = 0; ch < 3; ch++) c[ch] = Math.Min(255, c[ch] + col[ch] * I2 * 0.35); }
        foreach (var sp in sparks)
        {
            double age = bT - sp[2], r = age * 8, d = Math.Sqrt((x - sp[0]) * (x - sp[0]) + (y - sp[1]) * (y - sp[1]));
            double I = Math.Exp(-Math.Pow((d - r) / 0.5, 2)) * Math.Pow(Math.Max(0, 1 - age / 0.4), 1.5);
            if (I < 0.01) continue;
            double[] ca = cols[1 + (int)sp[3] % nc], cb = cols[1 + (int)sp[4] % nc];
            double[] sc = { Math.Min(255, (ca[0] + cb[0]) / 2 * 0.4 + 150), Math.Min(255, (ca[1] + cb[1]) / 2 * 0.4 + 150), Math.Min(255, (ca[2] + cb[2]) / 2 * 0.4 + 150) };
            Mix(c, sc, Math.Min(1, I), c);
        }
    }

    // ---- "orb" (双层球): one ball, core colour cols[1] (2 keys wide), ring cols[2] (4 keys wide), wall sparks
    const double ORC = 1.0, ORO = 2.0, ORW = 1.6;
    static double oX, oY, oVX, oVY, oT = -1; static List<double[]> oSparks = new List<double[]>();
    static void OrbStep()
    {
        oT += BDT; oX += oVX * BDT; oY += oVY * BDT;
        double xmin = -0.5 + ORW, xmax = 16 - ORW, ymin = -0.5 + ORW, ymax = 5.5 - ORW;
        if (oX < xmin) { oX = xmin; oVX = Math.Abs(oVX); oSparks.Add(new double[] { oX - ORO, oY, oT }); }
        if (oX > xmax) { oX = xmax; oVX = -Math.Abs(oVX); oSparks.Add(new double[] { oX + ORO, oY, oT }); }
        if (oY < ymin) { oY = ymin; oVY = Math.Abs(oVY); oSparks.Add(new double[] { oX, oY - ORO, oT }); }
        if (oY > ymax) { oY = ymax; oVY = -Math.Abs(oVY); oSparks.Add(new double[] { oX, oY + ORO, oT }); }
        oSparks.RemoveAll(sp => oT - sp[2] >= 0.4);
    }
    static void OrbRunTo(double t)
    {
        if (oT < 0 || t < oT - 1) { oT = 0; oX = 3.0; oY = 2.5; oVX = 6.4; oVY = 3.3; oSparks.Clear(); }
        int guard = 0;
        while (oT + BDT <= t && guard++ < 2400) OrbStep();
        if (oT + BDT <= t) oT = t;
    }
    static void OrbKey(double x, double y, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0], core = cols.Count > 1 ? cols[1] : bg, ring = cols.Count > 2 ? cols[2] : core;
        double[] spark = cols.Count > 3 ? cols[3] : new double[] { 255, 170, 220 };
        double d = Math.Sqrt((x - oX) * (x - oX) + (y - oY) * (y - oY));
        Mix(bg, ring, Clamp01((ORO + 0.35 - d) / 0.7), c);
        Mix(c, core, Clamp01((ORC + 0.35 - d) / 0.7), c);
        foreach (var sp in oSparks)
        {
            double age = oT - sp[2], r = age * 8, dd = Math.Sqrt((x - sp[0]) * (x - sp[0]) + (y - sp[1]) * (y - sp[1]));
            double I = Math.Exp(-Math.Pow((dd - r) / 0.5, 2)) * Math.Pow(Math.Max(0, 1 - age / 0.4), 1.5);
            if (I > 0.01) Mix(c, spark, Clamp01(I), c);
        }
    }

    // =====================================================================================================
    //  NEW EFFECTS — paste the helper block inside `public static class AzFx` (e.g. right above `Render`),
    //  and the `case` blocks into the switch in Render. C# 5 / .NET Framework safe (Add-Type in PS 5.1).
    //  Uses only System, System.Collections.Generic, Math. Helper prefixes: Pw* (pendulum), Dr* (dragons), Ec* (ecg).
    // =====================================================================================================

    // ---- "pendulum" (摆浪): a pendulum wave of 8 two-key-wide bobs with comet tails. cols = bg, trail, head.
    // Bob c (keys 2c..2c+1) swings PWK+c times per PWG seconds, so the bobs drift in and out of phase:
    // one travelling wave -> two waves -> three ... -> zigzag at PWG/2 -> ... -> all aligned again at PWG.
    // Deterministic in t (no state), full cycle PWG = 20 s. Periods 1.25 s .. 0.87 s, peak 13..19 keys/s.
    const double PWG = 20.0, PWA = 2.6, PWTAU = 0.04; const int PWK = 16, PWNT = 4, PWNC = 8;
    static double PwBob(int col, double t) { double w = 2 * Math.PI * (PWK + col) / PWG; return 2.5 + PWA * Math.Sin(w * t); }
    static void PwCol(int col, double y, double t, out double head, out double trail)
    {
        double d0 = (y - PwBob(col, t)) / 0.55; head = Math.Exp(-d0 * d0); trail = 0;
        for (int j = 1; j <= PWNT; j++)
        {
            double d = (y - PwBob(col, t - j * PWTAU)) / 0.5;
            double v = Math.Exp(-d * d) * (1 - j / (PWNT + 1.5));
            if (v > trail) trail = v;
        }
    }
    static void PendulumKey(int k, double x, double y, double t, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0], main = cols.Count > 1 ? cols[1] : cols[0], hot = cols.Count > 2 ? cols[2] : main;
        double head, trail;
        if (Names[k] == "Space")
        {   // the bar spans key columns 4..9: average the three bobs it covers so it glows softly instead of popping
            head = 0; trail = 0;
            for (int i = 0; i < 6; i++) { double h, tr; PwCol((4 + i) / 2, y, t, out h, out tr); head += h / 6; trail += tr / 6; }
        }
        else
        {
            int col = (int)Math.Floor(x / 2); if (col < 0) col = 0; if (col > PWNC - 1) col = PWNC - 1;
            PwCol(col, y, t, out head, out trail);
        }
        Mix(bg, main, Clamp01(trail), c);
        Mix(c, hot, Clamp01(head), c);
    }

    // ---- "dragons" (双龙戏珠): two serpents with steering physics chase a wandering pearl.
    // cols = bg, body1, head1, body2, head2, pearl. Fixed 1/120 s steps (same pattern as balls), bodies are
    // drawn from each head's path history by arc length, so any frame rate gives the same motion.
    // Speeds 5.7..11.3 keys/s, minimum turning radius 1.2 keys, soft wall repulsion (never a hard stop).
    const int DRN = 2, DRH = 512, DRL = 14;
    const double DRDT = 1.0 / 120, DRSEG = 0.55, DRRMIN = 1.2, DRXMIN = 0.4, DRXMAX = 15.1, DRYMIN = 0.2, DRYMAX = 4.8;
    const double DRM = 2.6, DRMY = 1.9, DRWG = 3.5;   // wall margin x, margin y, steering gain
    static double drT = -1; static int drHp;
    static double[] drX = new double[DRN], drY = new double[DRN], drTh = new double[DRN], drV = new double[DRN];
    static double[][] drHx, drHy, drHl, drSx, drSy;
    static void DrPearl(double t, out double px, out double py)
    {   // the pearl wanders on a smooth bounded path (deterministic in t)
        px = 7.75 + 4.3 * Math.Sin(0.41 * t + 0.7) + 1.5 * Math.Sin(1.07 * t + 1.0);
        py = 2.5 + 1.3 * Math.Sin(0.67 * t + 2.0) + 0.5 * Math.Sin(1.51 * t);
    }
    static double DrWrap(double a) { while (a > Math.PI) a -= 2 * Math.PI; while (a < -Math.PI) a += 2 * Math.PI; return a; }
    static void DrInit()
    {
        drT = 0; drHp = 0;
        drX[0] = 3.0; drX[1] = 12.0; drY[0] = 1.0; drY[1] = 4.0; drTh[0] = 0.3; drTh[1] = Math.PI + 0.3;
        drHx = new double[DRN][]; drHy = new double[DRN][]; drHl = new double[DRN][]; drSx = new double[DRN][]; drSy = new double[DRN][];
        for (int i = 0; i < DRN; i++)
        {
            drHx[i] = new double[DRH]; drHy[i] = new double[DRH]; drHl[i] = new double[DRH]; drSx[i] = new double[DRL]; drSy[i] = new double[DRL];
            for (int j = 0; j < DRH; j++) { drHx[i][j] = drX[i]; drHy[i][j] = drY[i]; drHl[i][j] = 0; }
            drV[i] = 0;
        }
    }
    static void DrStep()
    {
        double t = drT; drT = t + DRDT;
        drHp = (drHp + 1) % DRH;
        for (int i = 0; i < DRN; i++)
        {
            double ph = i * 2.1;
            double v = 8.5 + 2.0 * Math.Sin(0.61 * t + ph) + 0.8 * Math.Sin(1.7 * t + 2 * ph);
            // wander: smooth pseudo-noise turn rate
            double ww = 2.6 * Math.Sin(1.13 * t + ph) + 1.7 * Math.Sin(2.71 * t + 1.3 + 2 * ph) + 1.1 * Math.Sin(0.37 * t + 2.2 + ph);
            // wall repulsion -> desired direction
            double x = drX[i], y = drY[i], th = drTh[i];
            double m = DRM;
            double fx = Math.Pow(Math.Max(0.0, (m - (x - DRXMIN)) / m), 2) - Math.Pow(Math.Max(0.0, (m - (DRXMAX - x)) / m), 2);
            double my = DRMY;
            double fy = Math.Pow(Math.Max(0.0, (my - (y - DRYMIN)) / my), 2) - Math.Pow(Math.Max(0.0, (my - (DRYMAX - y)) / my), 2);
            // the other dragon: weak attraction when far, repulsion when close
            int o = 1 - i;
            double dx = drX[o] - x, dy = drY[o] - y, d = Math.Sqrt(dx * dx + dy * dy) + 1e-6;
            double att = 0.0;
            if (d > 6.0) att = 0.35 * (d - 6.0) / 4.0;
            if (d < 1.6) att = -0.9 * (1.6 - d) / 1.6;
            fx += att * dx / d; fy += att * dy / d;
            // the pearl: pulled toward it when far, so the action stays around it
            double px, py; DrPearl(t, out px, out py);
            dx = px - x; dy = py - y; d = Math.Sqrt(dx * dx + dy * dy) + 1e-6;
            if (d > 3.2)
            {
                double pa = 0.55 * Math.Min(1.0, (d - 3.2) / 3.0);
                fx += pa * dx / d; fy += pa * dy / d;
            }
            double hx = Math.Cos(th), hy = Math.Sin(th);
            double dxd = hx + DRWG * fx, dyd = hy + DRWG * fy;
            double want = Math.Atan2(dyd, dxd);
            double wt = 7.0 * DrWrap(want - th);
            double w = ww + wt;
            double wmax = v / DRRMIN;
            if (w > wmax) w = wmax;
            if (w < -wmax) w = -wmax;
            th += w * DRDT;
            x += Math.Cos(th) * v * DRDT; y += Math.Sin(th) * v * DRDT;
            // hard clamp (safety net, should rarely act)
            if (x < DRXMIN - 0.8) x = DRXMIN - 0.8;
            if (x > DRXMAX + 0.8) x = DRXMAX + 0.8;
            if (y < DRYMIN - 0.6) y = DRYMIN - 0.6;
            if (y > DRYMAX + 0.6) y = DRYMAX + 0.6;
            drX[i] = x; drY[i] = y; drTh[i] = DrWrap(th); drV[i] = v;
            int prev = (drHp - 1 + DRH) % DRH;
            double pvx = drHx[i][prev], pvy = drHy[i][prev];
            drHx[i][drHp] = x; drHy[i][drHp] = y;
            drHl[i][drHp] = drHl[i][prev] + Math.Sqrt((x - pvx) * (x - pvx) + (y - pvy) * (y - pvy));
        }
    }
    static void DrBody()
    {   // segment positions by arc length back along the history
        for (int i = 0; i < DRN; i++)
        {
            double L0 = drHl[i][drHp]; int idx = drHp, back = 0;
            for (int j = 0; j < DRL; j++)
            {
                double target = L0 - j * DRSEG;
                while (back < DRH - 2 && drHl[i][idx] > target) { idx = (idx - 1 + DRH) % DRH; back++; }
                int nxt = (idx + 1) % DRH;
                double la = drHl[i][idx], lb = drHl[i][nxt];
                double f = (back == 0 || lb - la < 1e-9) ? 0.0 : Clamp01((target - la) / (lb - la));
                drSx[i][j] = drHx[i][idx] + (drHx[i][nxt] - drHx[i][idx]) * f;
                drSy[i][j] = drHy[i][idx] + (drHy[i][nxt] - drHy[i][idx]) * f;
            }
        }
    }
    static void DrRunTo(double t)
    {
        if (drT < 0 || t < drT - 1) DrInit();
        int guard = 0;
        while (drT + DRDT <= t && guard++ < 2400) DrStep();
        if (drT + DRDT <= t) drT = t; // after a long pause, skip ahead instead of replaying
        DrBody();
    }
    static void DrKey(double x, double y, double t, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0];
        c[0] = bg[0]; c[1] = bg[1]; c[2] = bg[2];
        for (int i = 0; i < DRN; i++)
        {
            double[] body = cols.Count > 1 + 2 * i ? cols[1 + 2 * i] : cols[1];
            double[] head = cols.Count > 2 + 2 * i ? cols[2 + 2 * i] : body;
            double ib = 0.0, ih = 0.0;
            for (int j = 0; j < DRL; j++)
            {
                double dx = x - drSx[i][j], dy = y - drSy[i][j], d2 = dx * dx + dy * dy;
                if (d2 > 4.0) continue;
                double sig = 0.66 - 0.24 * j / (DRL - 1);
                double w = 1.0 - 0.6 * j / (DRL - 1);
                double v = Math.Exp(-d2 / (sig * sig)) * w;
                if (j == 0) ih = v;
                else if (v > ib) ib = v;
            }
            Mix(c, body, Clamp01(ib), c);
            Mix(c, head, Clamp01(ih), c);
        }
        // pearl: one bright key with a gentle pulse (no halo: it would grey the red bodies)
        double px, py; DrPearl(t, out px, out py);
        double ddx = x - px, ddy = y - py, dd2 = ddx * ddx + ddy * ddy;
        if (dd2 < 2.5)
        {
            double[] pearl = cols.Count > 5 ? cols[5] : new double[] { 255, 255, 255 };
            double pulse = 0.82 + 0.18 * Math.Sin(5.0 * t);
            Mix(c, pearl, Clamp01((1.15 - Math.Sqrt(dd2)) / 0.55) * pulse, c);   // flat top: still bright between key centres
        }
    }


    // ---- "ecg" (心电): a heartbeat trace. The pen sits at the right edge column, the strip scrolls left at ECV keys/s,
    // every ECTB seconds a P-QRS-T complex enters and races across the board; the whole board pulses on each R peak.
    // cols = bg, trace, pen. Deterministic in t, no state. Period ECTB = 0.8 s (75 bpm), strip speed 10.5 keys/s.
    const double ECV = 10.5, ECTB = 0.8, ECXP = 15.5, ECY0 = 3.2, ECDX = 0.05;
    static double EcBump(double p, double a, double b, double h)
    {   // half-sine bump of height h between phases a..b (0 outside)
        if (p <= a || p >= b) return 0.0;
        return h * Math.Sin((p - a) / (b - a) * Math.PI);
    }
    static double EcWave(double tau)
    {   // trace row as a function of absolute time; rows grow downwards so spikes 'up' are negative
        double p = tau / ECTB - Math.Floor(tau / ECTB);
        double y = ECY0;
        y -= EcBump(p, 0.08, 0.22, 0.7);      // P
        y += EcBump(p, 0.27, 0.31, 0.5);      // Q
        y -= EcBump(p, 0.31, 0.40, 3.7);      // R  (up to row -0.5)
        y += EcBump(p, 0.40, 0.47, 2.4);      // S  (down to row 5.6)
        y -= EcBump(p, 0.54, 0.76, 1.2);      // T
        y += 0.22 * Math.Sin(tau * 17.0) + 0.12 * Math.Sin(tau * 39.0);   // baseline ripple so the flat part visibly scrolls
        return y;
    }
    static double EcSeg(double px, double py, double ax, double ay, double bx, double by)
    {   // squared distance from point to segment a-b
        double vx = bx - ax, vy = by - ay, wx = px - ax, wy = py - ay;
        double vv = vx * vx + vy * vy;
        double u = vv < 1e-12 ? 0.0 : Clamp01((wx * vx + wy * vy) / vv);
        double dx = wx - u * vx, dy = wy - u * vy;
        return dx * dx + dy * dy;
    }
    static void EcKey(double x, double y, double t, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0], main = cols.Count > 1 ? cols[1] : cols[0], hot = cols.Count > 2 ? cols[2] : main;
        // board pulse on every R peak (R is at beat phase 0.355)
        double pb = t / ECTB + 1 - 0.355; pb = pb - Math.Floor(pb);
        double flash = Math.Exp(-pb * ECTB / 0.13);
        Mix(bg, main, 0.22 * flash, c);
        // trace: polyline of the strip within +-0.8 keys of the key centre
        double best = 0.0;
        int n = (int)Math.Round(1.6 / ECDX);
        double xa = x - 0.8, ya = EcWave(t - (ECXP - xa) / ECV);
        for (int i = 0; i < n; i++)
        {
            double xb = xa + ECDX, yb = EcWave(t - (ECXP - xb) / ECV);
            double d2 = EcSeg(x, y, xa, ya, xb, yb);
            double xm = (xa + xb) / 2;
            double w = Math.Exp(-Math.Pow((xm - x) / 0.62, 4));          // the key only sees its own column
            double v = Math.Exp(-d2 / 0.27) * w;
            if (v > best) best = v;
            xa = xb; ya = yb;
        }
        double age = (ECXP - x) / ECV;                                   // seconds since this column was drawn
        double fade = 0.28 + 0.72 * Math.Exp(-age / 0.9);
        Mix(c, main, Clamp01(best * fade), c);
        // pen: hot dot where the fresh signal enters
        double ddx = x - ECXP, ddy = y - EcWave(t);
        double ih = Math.Exp(-(ddx * ddx + ddy * ddy) / 0.36);
        Mix(c, hot, Clamp01(ih), c);
    }

    
    // ---- "ecg" v2: the heartbeat reacts to typing. AzKeyRate gives a target level 0 (no input), 1 (typing), 2 (heavy typing);
    // the level I is smoothed and drives heart rate, strip speed, waveform shape and the board pulse.
    // Because speed and rate change over time, the strip is kept as a short history of (time, strip position, beat phase, level)
    // sampled every frame; a key looks up the history at its strip position and evaluates the wave at the interpolated beat phase,
    // so spikes stay sharp (sub-frame) even while the strip accelerates.
    static List<double> e2T = new List<double>(), e2S = new List<double>(), e2P = new List<double>(), e2I = new List<double>();
    static double e2Last = -1, e2Snow, e2Pnow, e2Inow, e2Vnow, e2PerNow;
    static double E2Lerp(double i, double a0, double a1, double a2) { return i <= 1 ? a0 + (a1 - a0) * Math.Max(0, i) : a1 + (a2 - a1) * Math.Min(1, i - 1); }
    static double E2Speed(double i) { return E2Lerp(i, 6.5, 10.5, 15.5); }          // strip speed, keys/s
    static double E2Period(double i) { return 60.0 / E2Lerp(i, 62, 100, 165); }     // seconds per beat
    static void E2Update(double t)
    {
        double target = AzKeyRate.Level();
        if (e2Last < 0 || t < e2Last || t - e2Last > 1.0)
        {
            e2T.Clear(); e2S.Clear(); e2P.Clear(); e2I.Clear();
            e2Inow = target; e2Snow = 0; e2Pnow = 0;
            double v0 = E2Speed(e2Inow), per0 = E2Period(e2Inow);
            e2T.Add(t - 8); e2S.Add(-v0 * 8); e2P.Add(-8 / per0); e2I.Add(e2Inow);
        }
        else
        {
            double dt = t - e2Last;
            double tau = target > e2Inow ? 0.45 : 1.3;                                  // speed up fast, calm down slowly
            e2Inow += (target - e2Inow) * (1 - Math.Exp(-dt / tau));
            e2Snow += E2Speed(e2Inow) * dt;
            e2Pnow += dt / E2Period(e2Inow);
        }
        e2Vnow = E2Speed(e2Inow); e2PerNow = E2Period(e2Inow);
        e2T.Add(t); e2S.Add(e2Snow); e2P.Add(e2Pnow); e2I.Add(e2Inow);
        int drop = 0;
        while (drop < e2T.Count - 2 && e2T[drop + 1] < t - 8) drop++;
        if (drop > 0) { e2T.RemoveRange(0, drop); e2S.RemoveRange(0, drop); e2P.RemoveRange(0, drop); e2I.RemoveRange(0, drop); }
        e2Last = t;
    }
    static void E2Lookup(double s, out double tm, out double ph, out double lv)
    {   // history sample at strip position s (linear interpolation between frames)
        int n = e2S.Count;
        if (s <= e2S[0]) { tm = e2T[0]; ph = e2P[0]; lv = e2I[0]; return; }
        if (s >= e2S[n - 1]) { tm = e2T[n - 1]; ph = e2P[n - 1]; lv = e2I[n - 1]; return; }
        int lo = 0, hi = n - 1;
        while (hi - lo > 1) { int m = (lo + hi) >> 1; if (e2S[m] <= s) lo = m; else hi = m; }
        double ds = e2S[hi] - e2S[lo], u = ds < 1e-9 ? 0 : (s - e2S[lo]) / ds;
        tm = e2T[lo] + (e2T[hi] - e2T[lo]) * u; ph = e2P[lo] + (e2P[hi] - e2P[lo]) * u; lv = e2I[lo] + (e2I[hi] - e2I[lo]) * u;
    }
    static double E2Bump(double p, double c, double w, double h) { return EcBump(p, c - w / 2, c + w / 2, h); }
    static double E2Wave(double ph, double lv, double tm)
    {   // trace row; level 0 = calm sinus, 1 = the original trace, 2 = racing: taller R, deeper S, sharper T, P fading into T, noisier
        double p = ph - Math.Floor(ph);
        double per = E2Period(lv);
        double k = Math.Sqrt(0.8 / per);                       // keep QRS readable when the beat gets short
        double y = ECY0;
        y -= E2Bump(p, 0.15, 0.14, E2Lerp(lv, 0.6, 0.7, 0.35));             // P
        y += E2Bump(p, 0.29, 0.04 * k, E2Lerp(lv, 0.35, 0.5, 0.8));         // Q
        y -= E2Bump(p, 0.355, 0.09 * k, E2Lerp(lv, 2.9, 3.7, 4.3));         // R
        y += E2Bump(p, 0.355 + 0.045 * k + 0.035 * k, 0.07 * k, E2Lerp(lv, 1.6, 2.4, 2.9));   // S
        y -= E2Bump(p, 0.65, E2Lerp(lv, 0.24, 0.22, 0.16), E2Lerp(lv, 0.9, 1.2, 1.5));        // T
        double rip = E2Lerp(lv, 0.16, 0.22, 0.34);
        y += rip * Math.Sin(tm * 17.0) + rip * 0.55 * Math.Sin(tm * 39.0) + E2Lerp(lv, 0, 0, 0.18) * Math.Sin(tm * 71.0);
        return y;
    }
    static void E2Key(double x, double y, double t, List<double[]> cols, double[] c)
    {
        double[] bg = cols[0], main = cols.Count > 1 ? cols[1] : cols[0], hot = cols.Count > 2 ? cols[2] : main;
        // board pulse on each R peak, stronger and snappier when racing
        double pb = e2Pnow - 0.355; pb = pb - Math.Floor(pb);
        double flash = Math.Exp(-pb * e2PerNow / E2Lerp(e2Inow, 0.16, 0.13, 0.10));
        Mix(bg, main, E2Lerp(e2Inow, 0.12, 0.22, 0.38) * flash, c);
        double best = 0.0, bestAge = 0.0;
        int n = (int)Math.Round(1.6 / ECDX);
        double xa = x - 0.8, tm, ph, lv;
        E2Lookup(e2Snow - (ECXP - xa), out tm, out ph, out lv);
        double ya = E2Wave(ph, lv, tm), ta = tm;
        for (int i = 0; i < n; i++)
        {
            double xb = xa + ECDX;
            E2Lookup(e2Snow - (ECXP - xb), out tm, out ph, out lv);
            double yb = E2Wave(ph, lv, tm);
            double d2 = EcSeg(x, y, xa, ya, xb, yb);
            double xm = (xa + xb) / 2;
            double w = Math.Exp(-Math.Pow((xm - x) / 0.62, 4));
            double v = Math.Exp(-d2 / 0.27) * w;
            if (v > best) { best = v; bestAge = t - (ta + tm) / 2; }
            xa = xb; ya = yb; ta = tm;
        }
        double fade = 0.28 + 0.72 * Math.Exp(-Math.Max(0, bestAge) / 0.9);
        Mix(c, main, Clamp01(best * fade), c);
        double ddx = x - ECXP, ddy = y - E2Wave(e2Pnow, e2Inow, t);
        double ih = Math.Exp(-(ddx * ddx + ddy * ddy) / E2Lerp(e2Inow, 0.30, 0.36, 0.50));
        Mix(c, hot, Clamp01(ih), c);
    }

    // ---- classic rainbow family (Aura-style, but rendered smoothly at 30 fps): full-saturation HSV spectrum
    // ---- official Gear Link "Rainbow" gradient presets as a smooth scrolling wave: cols[1..] are the gradient stops, cyclic
    static void GwColor(double u, List<double[]> cols, double[] o)
    {
        int k = cols.Count - 1;
        if (k < 1) { o[0] = cols[0][0]; o[1] = cols[0][1]; o[2] = cols[0][2]; return; }
        double p = (u - Math.Floor(u)) * k; int i = (int)p; if (i >= k) i = k - 1; double f = p - i;
        double[] a = cols[1 + i], b = cols[1 + (i + 1) % k];
        o[0] = a[0] + (b[0] - a[0]) * f; o[1] = a[1] + (b[1] - a[1]) * f; o[2] = a[2] + (b[2] - a[2]) * f;
    }
    static void RbHue(double h, double[] o)
    {
        h = (h - Math.Floor(h)) * 6.0; int i = (int)h; double f = h - i;
        double q = 255 * (1 - f), p = 255 * f;
        switch (i % 6)
        {
            case 0: o[0] = 255; o[1] = p; o[2] = 0; break;
            case 1: o[0] = q; o[1] = 255; o[2] = 0; break;
            case 2: o[0] = 0; o[1] = 255; o[2] = p; break;
            case 3: o[0] = 0; o[1] = q; o[2] = 255; break;
            case 4: o[0] = p; o[1] = 0; o[2] = 255; break;
            default: o[0] = 255; o[1] = 0; o[2] = q; break;
        }
    }

    // =====================================================================================================
    //  KALEIDOSCOPE (万花筒) — paste the helper block inside `public static class AzFx` (e.g. right above
    //  `Render`), and the `case` blocks into the switch in Render. C# 5 / .NET Framework safe (Add-Type in
    //  PS 5.1). Uses only System, System.Collections.Generic, Math and the existing AzFx helpers
    //  (Names, Hash, Mix, Clamp01). Helper prefix: Kl* / KL*.
    //
    //  Both effects look at the board through two crossed mirrors plus their diagonals (dihedral D4: 8 mirrored
    //  wedges of 45 degrees) centred on KLCX, KLCY. Rows are stretched by KLAY so the 16 x 6 board becomes a
    //  roughly square field: mirror lines are the horizontal and vertical axes through the centre and the two
    //  "diagonals" that run 2 keys across per row. Every key folds its position into one wedge and samples a
    //  moving scene there, so the picture is always exactly left-right and top-bottom symmetric.
    //  cols = bg, c1 .. cN (N = 3..5 recommended, any N >= 1 works). Colours are never blended with each other:
    //  each facet is one pure palette colour, and facets are separated by thin seams that fade to bg (like the
    //  lead lines of stained glass), so there are no muddy in-between tints. Deterministic in t, no state.
    // =====================================================================================================
    const double KLCX = 8.0, KLCY = 2.5, KLAY = 2.0;          // mirror centre (key units, rows) and row stretch
    static double KlWarp(double t) { return t + 0.5 * Math.Sin(0.9 * t); }     // eased surge: flow speed x0.55 .. x1.45 every 7 s, never stops
    static double KlSm(double v) { v = Clamp01(v); return v * v * (3 - 2 * v); }
    static void KlFold(double dx, double dy, out double r, out double a)
    {   // polar position folded into the first 45-degree wedge: a = 0 on the axes, PI/4 on the diagonals
        const double W = Math.PI / 4;
        r = Math.Sqrt(dx * dx + dy * dy);
        a = Math.Atan2(dy, dx); a = a - Math.Floor(a / (2 * W)) * 2 * W; if (a > W) a = 2 * W - a;
    }

    // ---- "kaleido" (万花筒): a blooming mandala. Colour bands are born at the centre and stream outward; the band
    // outline is a flower r * F(a) = const whose 4-petal and 8-petal harmonics swell and flip sign, so the nested
    // shapes morph  + flower -> diamond -> box -> X flower -> 8-point star ...  while a phase lag along the radius
    // makes the inner and outer shapes differ (a diamond inside a butterfly inside a box).
    // Band width KLL keys on average (2.0 .. 7.6 with the petals), flow KLV bands/s = 4.5 keys/s average
    // (2.5 .. 6.5 with the surge; 1.6 .. 15.5 at the petal extremes), one new band every 0.71 s on average.
    const double KLL = 3.2, KLV = 1.4, KLB4 = 0.42, KLB8 = 0.16, KLSEAM = 0.40;
    static void KlBloomKey(int k, double x, double y, double t, List<double[]> cols, double[] c)
    {
        int m = cols.Count - 1;
        if (m < 1) { c[0] = cols[0][0]; c[1] = cols[0][1]; c[2] = cols[0][2]; return; }
        double xs = Names[k] == "Space" ? KLCX : x, r, a;        // the space bar shows the colour on the vertical axis
        KlFold(xs - KLCX, (y - KLCY) * KLAY, out r, out a);
        double q = r / (1 + r / 6), dq = 1 / ((1 + r / 6) * (1 + r / 6));      // saturating radius for the phase lag
        double p4 = 0.5 * t - 1.2 * q, p8 = 0.37 * t + 1.0 - 0.8 * q;
        double b4 = KLB4 * Math.Sin(p4), b8 = KLB8 * Math.Sin(p8), c4 = Math.Cos(4 * a), c8 = Math.Cos(8 * a);
        double F = 1 + b4 * c4 + b8 * c8;                                       // 0.42 .. 1.58, always > 0
        double f = r * F / KLL - KLV * KlWarp(t);
        // seam: distance (keys) to the nearest band edge = phase distance / |grad f|
        double Fa = -4 * b4 * Math.Sin(4 * a) - 8 * b8 * Math.Sin(8 * a);
        double Fr = (-1.2 * KLB4 * Math.Cos(p4) * c4 - 0.8 * KLB8 * Math.Cos(p8) * c8) * dq;
        double gr = F + r * Fr, gn = Math.Sqrt(gr * gr + Fa * Fa);
        double fl = Math.Floor(f), fr = f - fl;
        double dist = Math.Min(fr, 1 - fr) * KLL / Math.Max(0.3, gn);
        int idx = (int)((fl % m + m) % m);
        Mix(cols[0], cols[1 + idx], KlSm(dist / KLSEAM), c);
    }

    // ---- "kaleido-glass" (万花筒·碎玻璃): the classic tumbling-chips view. The scene is an endless sheet of glass
    // shards (Voronoi cells of a jittered lattice, every seed wobbling on its own little orbit) that slides and
    // slowly turns under the mirrors, so shards split off the mirror lines, drift, and merge into their own
    // reflections. Sheet speed 5 keys/s average (2.6 .. 7.8 with the surge), the slide direction turns relative
    // to the mirrors once every ~22 s: bloom outward -> swirl -> collapse inward -> swirl.
    const double KLCELL = 4.0, KLEDGE = 0.75;
    static void KlGlass(double px, double py, double t, List<double[]> cols, double[] o)
    {
        int m = cols.Count - 1;
        double gx = px / KLCELL, gy = py / KLCELL; int ix = (int)Math.Floor(gx), iy = (int)Math.Floor(gy);
        double d1 = 1e9, d2 = 1e9; int c1 = 0;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                int cx = ix + i, cy = iy + j;
                double h1 = Hash(cx, cy), h2 = Hash(cx + 911, cy - 357);
                double sx = cx + 0.5 + 0.24 * Math.Sin(t * (0.6 + 0.6 * h2) + h1 * 6.2832);
                double sy = cy + 0.5 + 0.24 * Math.Cos(t * (0.6 + 0.6 * h1) + h2 * 6.2832);
                double ex = (gx - sx) * KLCELL, ey = (gy - sy) * KLCELL, d = Math.Sqrt(ex * ex + ey * ey);
                if (d < d1) { d2 = d1; d1 = d; c1 = m == 2 ? cx + cy : cx + 2 * cy; } else if (d < d2) d2 = d;
            }
        c1 = (c1 % m + m) % m;                                   // lattice colouring: neighbouring shards differ
        Mix(cols[0], cols[1 + c1], KlSm((d2 - d1) / KLEDGE), o);
    }
    static void KlGlassKey(int k, double x, double y, double t, List<double[]> cols, double[] c)
    {
        if (cols.Count < 2) { c[0] = cols[0][0]; c[1] = cols[0][1]; c[2] = cols[0][2]; return; }
        double s = KlWarp(t), ph = -0.14 * s, cs = Math.Cos(ph), sn = Math.Sin(ph);
        double ox = 36 * Math.Cos(0.14 * s) + 0.35 * s, oy = 36 * Math.Sin(0.14 * s);      // sheet offset: big circle + slow drift (never repeats)
        double xs = Names[k] == "Space" ? KLCX : x, r, a;
        KlFold(xs - KLCX, (y - KLCY) * KLAY, out r, out a);
        double u = r * Math.Cos(a), v = r * Math.Sin(a);
        KlGlass(u * cs - v * sn + ox, u * sn + v * cs + oy, t, cols, c);
    }

    // ===================== case blocks for the switch (effect) in Render =====================

    // =====================================================================================================
    //  KALEIDOSCOPE VI (万花筒 VI · 乱花) — v1's stained glass, turned. Paste the helper block inside
    //  `public static class AzFx` (e.g. right above `Render`) and the `case` block into the switch in Render.
    //  Independent of the earlier kaleido*.cs files (own helpers, prefix K6*).
    //  C# 5 / .NET Framework safe; uses only System, System.Collections.Generic, Math and AzFx's Names, Hash,
    //  Mix, Clamp01.
    //
    //  This one is an actual kaleidoscope: an object cell full of glass chips that turns behind fixed mirrors.
    //    - Mirrors: the same eight-way mirror as v1 (cross + diagonals through the board centre, rows stretched
    //      by K6AY). Every key folds into one 45-degree wedge and looks at the object cell there.
    //    - Object cell: K6N chips. Each chip is born near the centre, drifts outward (diffusion) while the whole
    //      cell turns (rotation), and dies at the rim; then it is reborn with a new colour, angle and spin. Births
    //      go round 7 spokes in turn, so the chips lie on a loose spiral and neighbours get different colours.
    //      The picture is the Voronoi mosaic of the live chips, one pure palette colour per chip, dark lead
    //      between them: the look of v1's kaleido-glass.
    //    - Because the cell turns behind fixed mirrors, shards are carried sideways across each wedge: they split
    //      off one mirror line, cross, and are squeezed flat against the next one until they vanish into their own
    //      reflection. Chips near the centre turn faster than those at the rim and each has its own spin and pace, so they overtake and
    //      shear past each other (disorder).
    //    - Sparks: K6M small bright fragments that flash into existence anywhere outside the centre and are gone
    //      within about a second.
    //  cols = bg (the lead), chip colours ..., and optionally white (or any colour with almost no saturation) as
    //  the LAST entry: that one is used for the sparks only. Without it the sparks use the chip colours.
    //  The chip and spark positions are worked out once per frame (when key 0 is rendered) from t alone, so the
    //  effect is deterministic in t and keeps no history.
    // =====================================================================================================
    const double K6CX = 8.0, K6CY = 2.5, K6AY = 2.0;       // mirror centre, row stretch (as v1)
    const int K6N = 42, K6M = 10;                          // chips, sparks
    const double K6RMAX = 10.4;                            // radius (keys) at which a chip dies; the corners are at 9.4
    const double K6OMEGA = 0.48;                           // the cell turns at this many rad/s on average (13 s per turn; x0.55 .. x1.45 with the surge)
    const double K6SPIN = 0.22;                            // each chip adds its own spin of up to +- half of this (rad/s)
    const double K6SHEAR = 0.6;                            // chips turn up to this much faster than the cell near the centre and as much slower at the rim
    const double K6LIFE = 9.5;                             // seconds a chip takes from the centre to the rim; one chip is born every K6LIFE / K6N s
    const double K6POW = 0.45, K6PVAR = 0.15;               // radius = K6RMAX * age ^ (K6POW .. K6POW + K6PVAR): quick out of the centre, slower at the rim, each chip at its own pace
    const double K6PEN = 4.5;                              // how strongly a chip is held back while it is being born / dying (keys)
    const double K6EDGE = 0.5;                             // lead width (keys)
    const double K6SR = 1.25;                              // largest spark radius (keys)
    static double k6T = double.NaN;
    static double[] k6X = new double[K6N], k6Y = new double[K6N], k6P = new double[K6N]; static int[] k6C = new int[K6N];
    static double[] k6SX = new double[K6M], k6SY = new double[K6M], k6SRad = new double[K6M]; static int[] k6SC = new int[K6M];
    static double K6Sm(double v) { v = Clamp01(v); return v * v * (3 - 2 * v); }
    static double K6Turn(double t) { return K6OMEGA * (t + 0.9 * Math.Sin(0.5 * t)); }      // angle of the object cell: eased surge, never stops or reverses
    static void K6Update(double t, int m)
    {   // where every chip and spark is at time t
        k6T = t; double turn = K6Turn(t);
        const int S = 7;                                     // spokes the births go round in turn; 7 gave the best colour mix for 4 and 5 chip colours
        for (int i = 0; i < K6N; i++)
        {
            double life = K6LIFE, u = t / life + (i + 0.5) / K6N, gf = Math.Floor(u), a = u - gf; int g = (int)gf;      // births are evenly spaced, in the order i
            double h1 = Hash(i * 131 + 7, g), h2 = Hash(i * 57 + 3, g + 1000), h3 = Hash(i * 29 + 11, g + 2000), h4 = Hash(i * 17 + 5, g + 3000);
            double r = K6RMAX * Math.Pow(a, K6POW + K6PVAR * h4) + 0.45 * Math.Sin(1.7 * t + 6.2832 * h3);
            long b = (long)g * K6N + i;                                                         // birth number
            double th = 6.2832 * (((b % S + S) % S) + 0.6 * (h1 - 0.5)) / S + turn + (K6SPIN * (h2 - 0.5) + K6OMEGA * K6SHEAR * (1 - a)) * a * life;
            k6X[i] = r * Math.Cos(th); k6Y[i] = r * Math.Sin(th);
            k6P[i] = K6PEN * (1 - K6Sm(a / 0.18)) + K6PEN * K6Sm((a - 0.8) / 0.2) + 1.0 * (h3 - 0.5);     // + : smaller shard, - : bigger shard
            k6C[i] = m < 1 ? 0 : (int)((b % m + m) % m);                                         // colours in birth order
        }
        for (int j = 0; j < K6M; j++)
        {
            double life = 0.7 + 0.7 * Hash(j, 333), u = t / life + Hash(j, 555), gf = Math.Floor(u), a = u - gf; int g = (int)gf;
            double h1 = Hash(j * 71 + 13, g), h2 = Hash(j * 37 + 19, g + 500), h3 = Hash(j * 23 + 29, g + 900);
            double r = 3.5 + 7.0 * h2, th = 6.2832 * h1 + turn;
            k6SX[j] = r * Math.Cos(th); k6SY[j] = r * Math.Sin(th);
            k6SRad[j] = K6SR * (0.6 + 0.4 * h3) * Math.Sin(Math.PI * a);
            k6SC[j] = m < 1 ? 0 : (int)(h3 * 977) % m;
        }
    }
    static void K6Key(int k, double x, double y, double t, List<double[]> cols, double[] c)
    {
        int K = cols.Count - 1;
        if (K < 1) { c[0] = cols[0][0]; c[1] = cols[0][1]; c[2] = cols[0][2]; return; }
        double[] last = cols[K];
        bool spk = K >= 2 && Math.Max(last[0], Math.Max(last[1], last[2])) - Math.Min(last[0], Math.Min(last[1], last[2])) < 26;   // last entry = spark colour
        int m = spk ? K - 1 : K;
        if (k == 0 || t != k6T) K6Update(t, m);
        // fold the key into the first wedge
        double dx = (Names[k] == "Space" ? K6CX : x) - K6CX, dy = (y - K6CY) * K6AY, r = Math.Sqrt(dx * dx + dy * dy), a = Math.Atan2(dy, dx);
        const double W = Math.PI / 4; a = a - Math.Floor(a / (2 * W)) * 2 * W; if (a > W) a = 2 * W - a;
        double px = r * Math.Cos(a), py = r * Math.Sin(a);
        // nearest and second nearest chip (distance + the chip's hold-back)
        double d1 = 1e9, d2 = 1e9; int c1 = 0;
        for (int i = 0; i < K6N; i++)
        {
            double ex = px - k6X[i], ey = py - k6Y[i], d = Math.Sqrt(ex * ex + ey * ey) + k6P[i];
            if (d < d1) { d2 = d1; d1 = d; c1 = k6C[i]; } else if (d < d2) d2 = d;
        }
        Mix(cols[0], cols[1 + c1], K6Sm((d2 - d1) / K6EDGE), c);
        // sparks: a small bright fragment with a dark outline, on top
        for (int j = 0; j < K6M; j++)
        {
            double rad = k6SRad[j]; if (rad < 0.05) continue;
            double ex = px - k6SX[j], ey = py - k6SY[j], d = Math.Sqrt(ex * ex + ey * ey);
            if (d > rad + 0.35) continue;
            Mix(c, cols[0], K6Sm((rad + 0.35 - d) / 0.35), c);
            Mix(c, spk ? last : cols[1 + k6SC[j]], K6Sm((rad - d) / 0.45), c);
        }
    }

    // ===================== case blocks for the switch (effect) in Render =====================
    // effect = galaxy | flow | breathe | rain | pulse | fire ; colors = palette ; speed multiplier
    // Fixed umbra at the left golden section of the 16-unit layout.
    static void EclipseTide(int k, double x, double y, double t, List<double[]> p, double[] c)
    {
        double a = Math.PI * .25 * t;
        double dx = x - 16 * 0.38196601125;
        double dy = y - 2.5;
        double r = Math.Sqrt(dx*dx + dy*dy);
        double theta = Math.Atan2(dy, dx);
        double spin = theta - 8*a;
        double rim = r - 2.15 - .32*Math.Sin(3*theta - 10*a) - .25*Math.Cos(6*a);
        double heat = .5 + .5*Math.Cos(spin + .55*rim);
        double wave = x*.83 + 6*a + 1.6*Math.Sin(.84*y + 3*a) + .36*r;
        double crest = .5 + .5*Math.Cos(wave);
        Mix(p[0], p[1], .08 + .86*crest*crest, c);
        double foam = crest*crest*crest*crest * (.62 + .38*Math.Sin(y*1.5 - 7*a + x));
        Mix(c, p[2], foam, c);
        // An outward pulse breaks into gold flecks across the blue wake.
        double q = 13*(Frac((r-2)/13 - t/2 + .25) - .5);
        double spray = .5 + .5*Math.Sin(11*a + Hash(k,42)*6.28);
        Mix(c, p[4], Math.Exp(-1.25*q*q)*(.23+.77*spray*spray)*Clamp01((15-r)/5), c);
        for (int i=0; i<3; i++) c[i] *= Clamp01(.55 + rim);
        Mix(c, p[3], Math.Exp(-.88*rim*rim)*(.7+.3*heat), c);
        Mix(c, p[4], Math.Exp(-2.25*rim*rim)*(.26+.74*heat), c);
        Mix(c, p[5], Math.Exp(-2*rim*rim)*Math.Pow(heat, 9), c);
    }


    // Fixed facades above two opposing lanes. All clocks repeat after 8 s.
    static void PlazaKey(int k, double x, double y, double t, List<double[]> p, double[] c)
    {
        double u = t/8;
        double a = 2*Math.PI*u;
        double d = Math.Abs(x-8);
        if (y < 4 && d < 1.12)
        {
            // Vertical sign at the vanishing point, bulbs chasing down its edge.
            double bulb = .5+.5*Math.Cos(2.05*y-9*a+(x<8 ? 0 : 1.2));
            Mix(p[6], p[4], .19+.81*bulb, c);
            Mix(c, p[5], Math.Pow(bulb, 5), c);
        }
        else if (y < 3)
        {
            int panel = x<3.6 ? 0 : x<8 ? 1 : x<12.6 ? 2 : 3;
            double local = x<8 ? x : 16-x;
            double pos = panel==0 || panel==3 ? local : local-3.6;
            double clock = 4*u+panel*.71;
            double wipe = panel%2==0 ? y : pos;
            double z = clock - .095*wipe;
            int ad = ((int)Math.Floor(z)+panel+4)%4;
            int hue = ad==0 ? 1 : ad==1 ? 3 : ad==2 ? 2 : 1;
            double band = .5+.5*Math.Cos(1.35*pos + (ad==3 ? -1.6 : .86)*y + (panel%2==0 ? 6 : -7)*a);
            double level = .32+.68*band;
            if (panel==0 || panel==3) level *= .32+.68*Hash(k,31);
            Mix(p[0],p[hue],level,c);
            double edge = Frac(z);
            Mix(c,p[5],.85*Math.Exp(-260*edge*edge),c);
        }
        else if (y==3)
        {
            double crowd = .5+.5*Math.Sin(5*a+6.28*Hash(k,7));
            Mix(p[0],p[x<8 ? 3 : 2],.09+.44*crowd*crowd,c);
            double flash = Frac(3*u+Hash(k,54));
            Mix(c,p[5],Math.Exp(-380*flash*flash),c);
        }
        else
        {
            // Wet street, amber taxis going right and red tail lights going left.
            double lane = y==4 ? x : 16-x;
            double gap = y==4 ? 10 : 8;
            double q = gap*(Frac((lane-2)/gap-(y==4 ? 7 : 9)*u+.5)-.5);
            double wet = .5+.5*Math.Cos(.96*x+4*a+y);
            Mix(p[0],p[x<8 ? 1 : 2],.06+.29*wet,c);
            double tail = q<0 ? Math.Exp(q*.57) : Math.Exp(-3*q*q);
            Mix(c,p[y==4 ? 4 : 6],Math.Min(1,1.6*tail),c);
            if (y==4) Mix(c,p[5],Math.Exp(-3*(q-.5)*(q-.5)),c);
        }
    }

    // Integrate speed so changes in typing rate never teleport the traffic.
    static readonly int[] SkyRoof = { 2,1,2,3,1,2,1,0,0,1,2,3,2,1,2,3 };
    static double skyLast = -1, skyDrive, skyMiles;
    static void SkyUpdate(double t)
    {
        double target = AzKeyRate.Level()*.5;
        double dt = t-skyLast;
        if (skyLast<0 || dt<0 || dt>1)
        {
            skyDrive=target;
            skyMiles=t*(5+10*target);
        }
        else
        {
            skyDrive += (target-skyDrive)*(1-Math.Exp(-dt/(target>skyDrive ? .22 : 1.1)));
            skyMiles += dt*(5+10*skyDrive);
        }
        skyLast=t;
    }
    static void SkyKey(double x, double y, List<double[]> p, double[] c)
    {
        double light;
        if (y>=4)
        {
            double lane = y==4 ? x : 16-x;
            double gap = y==4 ? 10 : 8;
            double q = gap*(Frac((lane-skyMiles)/gap+.5)-.5);
            double car = Math.Exp(q<0 ? q*.83 : -3*q*q);
            light = .035 + (y==4 ? 1.1 : .58)*car;
        }
        else
        {
            int col = (int)x;
            int roof = SkyRoof[col];
            if (y<roof) light=0;
            else
            {
                // A light climbs each facade as the traffic passes its base.
                double floor = 3-y;
                double q = 10*(Frac((skyMiles-x-floor*.91)/10+.5)-.5);
                double sweep = Math.Exp(-q*q*.53);
                double rise = Clamp01(4.6*skyDrive-floor+.12);
                double crown = y==roof ? .22 : .045;
                light = crown + .32*rise + sweep*(.19+.81*rise);
                if (roof==0) light += .13+.25*rise;
            }
        }
        Mix(p[0],p[1],Clamp01(light),c);
    }

    // A mirrored pair of wings. The tips lag the roots on each stroke.
    static double jadeLast = -1, jadeOpen, jadePhase;
    static void JadeUpdate(double t)
    {
        double target = .5*AzKeyRate.Level();
        double dt = t-jadeLast;
        if (jadeLast<0 || dt<0 || dt>1)
        {
            jadeOpen=target;
            jadePhase=t*(.58+.84*target);
        }
        else
        {
            jadeOpen += (target-jadeOpen)*(1-Math.Exp(-dt/(target>jadeOpen ? .17 : 1.05)));
            jadePhase += dt*(.58+.84*jadeOpen);
        }
        jadeLast=t;
    }
    static void JadeKey(double x, double y, List<double[]> p, double[] c)
    {
        double d = Math.Abs(x-7.5);
        double span = 4.65+2.9*jadeOpen;
        double u = d/span;
        double a = 2*Math.PI*(jadePhase-.23*u);
        double stroke = Math.Sin(a);
        double tip = Clamp01((span+.55-d)*1.3);
        double ridge = 3.3-2.45*Math.Sin(1.62*u)+u*(1.15+.36*jadeOpen)*(1+stroke);
        double v = y-ridge;
        double edge = Math.Exp(-2.35*v*v);
        double shine = .5+.5*Math.Cos(2*Math.PI*(2*jadePhase-1.15*u));
        double plume = .5+.5*Math.Cos(2.85*d+1.25*v-.68*stroke);
        double feathers = Math.Exp(-.94*(v-1.25)*(v-1.25))*(.15+.64*plume);
        double light = tip*(edge*(.58+.58*shine)+feathers*(.55+.45*jadeOpen));
        double root = Math.Exp(-1.6*d*d-.73*(y-3.25)*(y-3.25));
        Mix(p[0],p[1],Clamp01(light+root),c);
    }

    // ==================================================================================================
    //  TOUCH SET (指尖系列): four effects that know WHICH key was pressed, and keep playing by themselves when idle.
    //  Hits come from AzKeyRate (key index only, kept in a 64-slot ring in memory, never written anywhere).
    // ==================================================================================================
    public static readonly int[] HitKey = new int[64];
    public static volatile int HitSeq = 0;
    public static void Hit(int k) { if (k >= 0 && k < N) { HitKey[HitSeq % 64] = k; HitSeq = HitSeq + 1; } }
    //JS-BEGIN
    // The space bar has one LED under its switch, so it is a weak dot, not a bar: it never carries the picture alone, always
    // burns at full level, and what it triggers is centred on the row above it.
    const int SPACE = 74;
    static double TxHY(int k) { return k == SPACE ? 4.1 : Row[k]; }
    // Landmarks (地标键): keys an effect may never recolour, so the hands keep their bearings (the un-inkable walls of a
    // paint map). F and J are the bump keys, Esc and Enter the corners, then the whole function edge on the right:
    // Up, Ins, Del, PgUp, PgDn, Left, Down, Right.
    const int LMN = 12;
    static readonly double[] TxLM = { 47, 50, 0, 55, 69, 27, 42, 56, 70, 78, 79, 80 };
    static double[] txM = new double[N];                         // 1 = landmark; filled by TxSetup
    static double TxMark(int k) { return txM[k]; }
    // real key centres: the F row has gaps (Esc | F1-4 | F5-8 | F9-12), which the engine's X table does not have
    static readonly double[] TxF = { 0.5, 2, 3, 4, 5, 6.25, 7.25, 8.25, 9.25, 10.5, 11.5, 12.5, 13.5 };
    static double[] TX = new double[N]; static bool txInit = false;
    static void TxSetup() { txInit = true; for (int k = 0; k < N; k++) { TX[k] = k < 13 ? TxF[k] : X[k]; for (int i = 0; i < LMN; i++) if (TxLM[i] == k) txM[k] = 1; } }
    static int TxI(double v) { return (int)Math.Floor(v); }
    static double txSeed = 20261222;
    static double TxRnd() { txSeed = (txSeed * 16807) % 2147483647; return txSeed / 2147483647; }

    // ---------------------------------------------------------------- inkwar (墨战): A, A wet, B, B wet, wall
    // Two painters hunt for the other side's ground; every key belongs to one side. A key press throws a splat of the
    // opposite colour at that key, so it always shows. Landmark keys are walls: they take no ink and shade what is behind them.
    const int IKS = 12;
    static double[] ikX = new double[2], ikY = new double[2], ikH = new double[2], ikNext = new double[2];
    static double[] ikOwn = new double[N], ikWet = new double[N];
    static double[] ikSX = new double[IKS], ikSY = new double[IKS], ikST = new double[IKS], ikSW = new double[IKS], ikSR = new double[IKS], ikSP = new double[IKS];
    static int ikSN = 0, ikSeq = 0;
    static double ikT = -1;
    static void IkSplat(double x, double y, double who, double r)
    {
        int i = ikSN % IKS; ikSN = ikSN + 1;
        ikSX[i] = x; ikSY[i] = y; ikSW[i] = who; ikSR[i] = r; ikST[i] = ikT; ikSP[i] = TxRnd() * 6.283;
    }
    static void IkPaint(int k, double who) { if (TxMark(k) < 1 && ikOwn[k] != who) { ikOwn[k] = who; ikWet[k] = ikT; } }
    static bool IkShade(double sx, double sy, int k)
    {   // is a wall standing between the splat and key k?
        double vx = TX[k] - sx, vy = Row[k] - sy, len = vx * vx + vy * vy;
        if (len < 1.3) return false;
        for (int i = 0; i < LMN; i++)
        {
            int m = TxI(TxLM[i]);
            double wx = TX[m] - sx, wy = Row[m] - sy, u = (wx * vx + wy * vy) / len;
            if (m == k || u < 0.12 || u > 0.92) continue;
            double ex = wx - u * vx, ey = wy - u * vy;
            if (ex * ex + ey * ey < 0.2) return true;
        }
        return false;
    }
    static double IkScore(double x, double y, double who)
    {
        double s = 0;
        if (x < 0.6 || x > 15.4 || y < -0.1 || y > 5.1) s = -9;
        for (int k = 0; k < N; k++)
        {
            double dx = TX[k] - x, dy = Row[k] - y;
            double d = dx * dx + dy * dy;
            if (d < 2.6 && txM[k] < 1 && ikOwn[k] != who) s += 1;      // walls are no prey
        }
        return s;
    }
    static void IkStep(double dt)
    {
        ikT += dt;
        for (int i = 0; i < 2; i++)
        {
            double best = -99, turn = 0;
            for (int j = -3; j <= 3; j++)
            {
                double h = ikH[i] + j * 0.42;
                double s = IkScore(ikX[i] + 1.6 * Math.Cos(h), ikY[i] + 1.6 * Math.Sin(h), i) + 0.7 * IkScore(ikX[i] + 3.4 * Math.Cos(h), ikY[i] + 3.4 * Math.Sin(h), i) - 0.25 * Math.Abs(j);
                if (s > best) { best = s; turn = j; }
            }
            double w = turn * 3.4; if (w > 7) w = 7; if (w < -7) w = -7;
            ikH[i] += w * dt;
            ikX[i] += 8.5 * dt * Math.Cos(ikH[i]); ikY[i] += 8.5 * dt * Math.Sin(ikH[i]);
            if (ikX[i] < 0.3) { ikX[i] = 0.3; ikH[i] = Math.PI - ikH[i]; }
            if (ikX[i] > 15.7) { ikX[i] = 15.7; ikH[i] = Math.PI - ikH[i]; }
            if (ikY[i] < 0) { ikY[i] = 0; ikH[i] = -ikH[i]; }
            if (ikY[i] > 5) { ikY[i] = 5; ikH[i] = -ikH[i]; }
            for (int k = 0; k < N; k++)
            {
                double dx = TX[k] - ikX[i], dy = Row[k] - ikY[i];
                if (dx * dx + dy * dy < 1.15) IkPaint(k, i);
            }
            if (ikT > ikNext[i])
            {   // throw a blob ahead, onto the other side's ground
                ikNext[i] = ikT + 0.9 + 0.9 * TxRnd();
                double bx = 0, by = 0, bs = -99;
                for (int j = 0; j < 6; j++)
                {
                    double qx = 1 + 14 * TxRnd(), qy = 5 * TxRnd();
                    double s = IkScore(qx, qy, i);
                    if (s > bs) { bs = s; bx = qx; by = qy; }
                }
                IkSplat(bx, by, i, 1.7 + 0.7 * TxRnd());
            }
        }
        for (int i = 0; i < IKS; i++)
        {
            double age = ikT - ikST[i];
            if (age < 0 || age > 0.4 || ikSR[i] <= 0) continue;
            double r = ikSR[i] * (1 - Math.Exp(-13 * age));
            for (int k = 0; k < N; k++)
            {
                double dx = TX[k] - ikSX[i], dy = Row[k] - ikSY[i];
                double d = Math.Sqrt(dx * dx + dy * dy);
                double an = Math.Atan2(dy, dx);
                if (d > ikSR[i] * 1.5 || IkShade(ikSX[i], ikSY[i], k)) continue;
                if (d < 0.3 || d < r * (1 + 0.3 * Math.Sin(3 * an + ikSP[i]) + 0.16 * Math.Sin(5 * an - 2 * ikSP[i]))) IkPaint(k, ikSW[i]);
            }
        }
    }
    static void IkUpdate(double t)
    {
        AzKeyRate.Level();                                       // keeps the key watcher running
        if (!txInit) TxSetup();
        if (ikT < 0 || t < ikT - 1 || t > ikT + 1)
        {
            ikT = t; ikSeq = HitSeq;
            for (int k = 0; k < N; k++) { ikOwn[k] = TX[k] + 0.9 * Math.Sin(2.2 * Row[k]) < 8 ? 0 : 1; ikWet[k] = t - 9; }
            for (int i = 0; i < IKS; i++) { ikSR[i] = 0; ikST[i] = t - 9; }
            ikX[0] = 3; ikY[0] = 4; ikH[0] = -0.4; ikX[1] = 13; ikY[1] = 1; ikH[1] = 2.7;
            ikNext[0] = t + 0.5; ikNext[1] = t + 1;
        }
        if (HitSeq - ikSeq > 8) ikSeq = HitSeq - 8;
        while (ikSeq < HitSeq)
        {
            int k = HitKey[ikSeq % 64]; ikSeq = ikSeq + 1;
            double who = 1 - ikOwn[k];
            if (TxMark(k) > 0) { ikOwn[k] = who; ikWet[k] = ikT; }       // a wall key alternates between the two teams
            IkSplat(TX[k], TxHY(k), who, k == SPACE ? 3.1 : 2.4);
        }
        while (ikT + 1.0 / 60 <= t) IkStep(1.0 / 60);
    }
    static void IkKey(int k, double t, List<double[]> p, double[] c)
    {
        int w = ikOwn[k] > 0.5 ? 2 : 0;
        if (TxMark(k) > 0) { Mix(p[4], p[w], Math.Exp(-7 * (t - ikWet[k])), c); return; }    // steady; blinks only when pressed
        double x = TX[k], y = Row[k];
        double sheen = 0.5 + 0.5 * Math.Sin(0.75 * x + (w > 0 ? -1.1 : 1.1) * y - 4.2 * t);
        double lum = 0.4 + 0.6 * sheen;
        for (int j = 0; j < 3; j++) c[j] = p[w][j] * lum;
        double wet = Math.Exp(-5 * (t - ikWet[k]));
        Mix(c, p[w + 1], Clamp01(1.1 * wet), c);
        double dx = x - ikX[w > 0 ? 1 : 0], dy = y - ikY[w > 0 ? 1 : 0];
        Mix(c, p[w + 1], Math.Exp(-1.5 * (dx * dx + dy * dy)), c);
    }

    // ---------------------------------------------------------------- hive (蜂巢换色): ground, cell colour 1, 2, 3, flash, landmark
    // The staggered rows are a hex lattice: solid 7-key cells in three colours, no two neighbours alike. A hit sends a
    // wave from its cell outwards; every cell it reaches flashes and turns to the next colour, so neighbours still differ. Landmark keys never turn.
    const int HVW = 10;
    static double[] hvCX = new double[N], hvCY = new double[N], hvD = new double[N], hvC = new double[N];
    static double[] hvHit = new double[N];
    static double[] hvWX = new double[HVW], hvWY = new double[HVW], hvWT = new double[HVW];
    static int hvWN = 0, hvSeq = 0; static double hvT = -1, hvAuto = 0; static bool hvInit = false;
    static void HvSetup()
    {
        hvInit = true;
        for (int k = 0; k < N; k++)
        {
            double best = 1e9;
            for (int i = -2; i < 9; i++) for (int j = -4; j < 5; j++)
            {
                double cx = 1.5 + 2.5 * i + 0.5 * j, cy = 1 + 1.0 * i + 3.0 * j;
                double dx = TX[k] - cx, dy = Row[k] - cy;
                double d = dx * dx + 1.15 * dy * dy;
                if (d < best) { best = d; hvCX[k] = cx; hvCY[k] = cy; hvD[k] = Math.Sqrt(d); hvC[k] = (i - j + 30) % 3; }
            }
        }
    }
    static void HvWave(double x, double y, double t)
    {
        int i = hvWN % HVW; hvWN = hvWN + 1;
        hvWX[i] = x; hvWY[i] = y; hvWT[i] = t;
    }
    static void HvUpdate(double t)
    {
        AzKeyRate.Level();
        if (!txInit) TxSetup();
        if (!hvInit) HvSetup();
        if (hvT < 0 || t < hvT - 1 || t > hvT + 1)
        {
            for (int i = 0; i < HVW; i++) hvWT[i] = t - 99;
            for (int k = 0; k < N; k++) hvHit[k] = t - 99;
            hvSeq = HitSeq; hvAuto = t + 0.4; hvWN = 0;
        }
        hvT = t;
        if (HitSeq - hvSeq > 1) hvSeq = HitSeq - 1;
        while (hvSeq < HitSeq)
        {
            int k = HitKey[hvSeq % 64]; hvSeq = hvSeq + 1; hvHit[k] = t;
            if (hvWN == 0 || t - hvWT[(hvWN + HVW - 1) % HVW] > 0.34) { HvWave(hvCX[k], hvCY[k], t); hvAuto = t + 1.9; }
        }
        if (t > hvAuto) { int k = TxI(TxRnd() * N) % N; HvWave(hvCX[k], hvCY[k], t); hvAuto = t + 1.25; }
    }
    static void HvKey(int k, double t, List<double[]> p, double[] c)
    {
        if (TxMark(k) > 0) { Mix(p[5], p[1], Math.Exp(-7 * (t - hvHit[k])), c); return; }
        double turns = hvWN, flash = 0;
        for (int i = 0; i < HVW; i++)
        {
            double dx = hvCX[k] - hvWX[i], dy = hvCY[k] - hvWY[i];
            double age = t - hvWT[i] - Math.Sqrt(dx * dx + dy * dy) / 12 - 0.045 * hvD[k];
            if (age < 0) turns -= 1;
            else if (age < 1) { double f = Math.Exp(-9 * age); if (f > flash) flash = f; }
        }
        double q = hvC[k] + turns;
        int a = 1 + TxI(q - 3 * Math.Floor(q / 3) + 0.01);
        double run = 0.5 + 0.5 * Math.Sin(0.95 * hvCX[k] + 1.3 * hvCY[k] - 5.2 * t);     // a swell that lights whole cells in turn
        double lum = hvD[k] < 0.8 ? 1 : 0.4 + 0.6 * run;
        Mix(p[0], p[a], lum, c);
        double own = Math.Exp(-8 * (t - hvHit[k]));
        if (own > flash) flash = own;
        Mix(c, p[4], 0.85 * flash, c);
    }

    // ---------------------------------------------------------------- slash (一闪): light, cut, edge
    // Owner's idea: the board burns in one full colour. A key press opens a black cut through that key, from the key outwards:
    // level, or on one shallow slant to either side, at random and never the same twice running. The board is wide and low, so
    // every cut is a long stroke across it, with the same speed and weight; steep cuts look short and foreign.
    // The cut runs right through the board and stands open, whole, then snaps shut at once; after a beat of stillness a
    // black ring leaves the same key and crosses the board slowly. Fast blade, slow wave: the contrast makes the cut.
    // Fast typing makes every cut and ring thinner, so the board stays lit and each stroke still has light to cut.
    // One colour and black only, so that nothing competes with the cut. The white edge is one key wide and only on the blade.
    const int SLN = 32;
    const double SLV = 72, SLSHUT = 0.44, SLWAIT = 0.6, SLRING = 12, SLANT = 0.4;     // blade keys/s, press-to-shut, press-to-ring, ring keys/s, slope
    static double[] slX = new double[SLN], slY = new double[SLN], slT = new double[SLN], slB = new double[SLN], slW = new double[SLN], slR = new double[SLN];
    static double[] slC = new double[SLN], slS = new double[SLN], slHalf = new double[N];      // direction of each cut; half key widths
    static int slN = 0, slSeq = 0, slKind = 0; static double slTm = -1, slLastRing = -9;
    static double SlLength(double x, double y, double slope)
    {   // columns that a line through (x, y) spends on the board
        double a = (-0.5 - y) / slope, b = (5.5 - y) / slope;
        return Math.Min(16 - x, Math.Max(a, b)) - Math.Max(-x, Math.Min(a, b));
    }
    static void SlUpdate(double t)
    {
        AzKeyRate.Level();
        if (!txInit) TxSetup();
        if (slTm < 0 || t < slTm - 1 || t > slTm + 1)
        {
            for (int i = 0; i < SLN; i++) slT[i] = t - 99;
            slSeq = HitSeq; slLastRing = t - 9;
            double left = 0;
            for (int k = 0; k < N; k++)
            {   // key widths follow from the centres, because the keys of a row touch
                if (k > 0 && Row[k] != Row[k - 1]) left = 0;
                slHalf[k] = X[k] - left; left = X[k] + slHalf[k];
            }
        }
        slTm = t;
        if (HitSeq - slSeq > 6) slSeq = HitSeq - 6;
        while (slSeq < HitSeq)
        {
            int k = HitKey[slSeq % 64]; slSeq = slSeq + 1;
            double gap = t - slT[(slN + SLN - 1) % SLN];
            int i = slN % SLN; slN = slN + 1;
            slX[i] = TX[k]; slY[i] = Row[k]; slT[i] = t;
            slW[i] = Clamp01((gap - 0.12) / 0.45);               // 1 = a single stroke, 0 = a flurry
            slB[i] = k == SPACE ? 1 : 0;                         // space: the heavy blow, a wider cut
            slKind = (slKind + 1 + TxI(1.999 * TxRnd())) % 3;    // 0 level, 1 falling, 2 rising
            double slope = slKind == 0 ? 0 : slKind == 1 ? SLANT : -SLANT;
            if (slKind > 0)
            {   // too close to a corner for a long stroke: slant the other way, or cut level
                if (SlLength(slX[i], slY[i], slope) < 9) { slope = -slope; slKind = 3 - slKind; }
                if (SlLength(slX[i], slY[i], slope) < 9) { slope = 0; slKind = 0; }
            }
            double ang = Math.Atan(slope);
            slC[i] = Math.Cos(ang); slS[i] = Math.Sin(ang);
            slR[i] = 0;                                          // in a flurry only every few cuts send a ring
            if (t - slLastRing > 0.3 || slB[i] > 0) { slR[i] = 1; slLastRing = t; }
        }
    }
    static void SlKey(int k, double t, List<double[]> p, double[] c)
    {
        double dark = 0, edge = 0;
        for (int i = 0; i < SLN; i++)
        {
            double age = t - slT[i];
            if (age < 0 || age > 2.4) continue;
            double dx = TX[k] - slX[i], dy = Row[k] - slY[i];
            double off = Math.Abs(dy * slC[i] - dx * slS[i]), run = Math.Abs(dx * slC[i] + dy * slS[i]);     // from the cut line, along it
            double half = Math.Min(slHalf[k], 1.1);
            double reach = (half * Math.Abs(slS[i]) + 0.5 * Math.Abs(slC[i])) * (1 - 0.5 * Math.Abs(slC[i] * slS[i]));    // does the line cross this key?
            if (off < reach + 0.9 * slB[i])
            {   // first: the cut
                double pass = run / SLV;
                double a = age - pass;                           // time since the blade passed this key
                double shut = pass + 0.1;                        // flurry: closes right behind the blade
                if (SLSHUT > shut) shut += slW[i] * (SLSHUT - shut);     // single stroke: the whole cut at the same instant
                if (a >= 0 && age < shut)
                {
                    dark = 1;
                    if (a < 0.034 && off < reach) edge = 1;
                }
            }
            double r = (age - SLWAIT) * SLRING;                  // then: the ring
            if (r > 0 && slR[i] > 0)
            {
                double w = 0.7 + 0.9 * slW[i] + 0.4 * slB[i];
                double q = r - Math.Sqrt(dx * dx + 1.5 * dy * dy);
                double d = Clamp01(q * 1.6 + 0.5) * Clamp01((2 * w - q) * 1.4);
                if (d > dark) dark = d;
            }
        }
        Mix(p[0], p[1], dark, c);
        Mix(c, p[2], edge, c);
    }

    // ---------------------------------------------------------------- score (落键谱): ground, left, right, slide, hot, line
    // A rhythm-game chart: 5 wide lanes, solid blocks and long slides fall to the judgement row (Z row); a hit fires the
    // whole lane. Typing makes the song faster, and every key you press fires its own lane.
    // Here the landmark is the judgement row itself: a steady line in its own colour that nothing repaints for long.
    const int SCN = 32;
    static double[] scA = new double[SCN], scZ = new double[SCN], scP = new double[SCN], scL = new double[SCN], scK = new double[SCN], scH = new double[SCN];
    static double[] scFT = new double[5], scFK = new double[5];
    static int scNn = 0, scSeq = 0, scPat = 0, scLeft = 0; static double scT = -1, scS = 0, scGen = 0, scDrive = 0, scLane = 2, scDirn = 1;
    static void ScNote(double a, double z, double pos, double len, double kind)
    {
        int i = scNn % SCN; scNn = scNn + 1;
        scA[i] = a; scZ[i] = z; scP[i] = pos; scL[i] = len; scK[i] = kind; scH[i] = 0;
    }
    static double ScLaneAt(int i, double q)
    {
        double u = Clamp01((q - scP[i]) / scL[i]);
        return scA[i] + (scZ[i] - scA[i]) * (0.5 - 0.5 * Math.Cos(Math.PI * u));
    }
    static void ScChart()
    {
        if (scLeft <= 0) { scPat = TxI(4 * TxRnd()) % 4; scLeft = scPat == 3 ? 1 : 5 + TxI(4 * TxRnd()); scDirn = TxRnd() < 0.5 ? -1 : 1; }
        scLeft = scLeft - 1;
        if (scPat == 3)
        {
            double a = TxRnd() < 0.5 ? 0 : 4;
            ScNote(a, 4 - a, scGen, 6, 3); ScNote(4 - a, a, scGen + 7, 6, 3);
            scGen += 14.5; return;
        }
        if (scPat == 0)
        {
            scLane += scDirn; if (scLane > 4) { scLane = 3; scDirn = -1; } if (scLane < 0) { scLane = 1; scDirn = 1; }
            ScNote(scLane, scLane, scGen, 0, scLane < 2 ? 1 : scLane > 2 ? 2 : 1 + scLeft % 2); scGen += 2; return;
        }
        if (scPat == 1)
        {
            double a = scLeft % 2 == 0 ? TxI(2 * TxRnd()) : 3 + TxI(2 * TxRnd());
            ScNote(a, a, scGen, 0, a < 2 ? 1 : 2); scGen += 2; return;
        }
        double q = TxI(2 * TxRnd());
        ScNote(q, q, scGen, 0, 1); ScNote(4 - q, 4 - q, scGen, 0, 2); scGen += 2.6;
    }
    static void ScFire(double lane, double kind, double t) { int i = TxI(lane + 0.5); scFT[i] = t; scFK[i] = kind; }
    static void ScUpdate(double t, double level)
    {
        if (!txInit) TxSetup();
        double dt = t - scT;
        if (scT < 0 || dt < -1 || dt > 1)
        {
            dt = 0; scSeq = HitSeq; scS = 0; scGen = 1; scNn = 0; scLeft = 0; scDrive = level * 0.5;
            for (int i = 0; i < SCN; i++) { scP[i] = -99; scL[i] = 0; scH[i] = 1; scK[i] = 1; }
            for (int i = 0; i < 5; i++) { scFT[i] = t - 99; scFK[i] = 1; }
        }
        if (dt < 0) dt = 0;
        scT = t;
        double target = level * 0.5;
        scDrive += (target - scDrive) * (1 - Math.Exp(-dt / (target > scDrive ? 0.25 : 1.2)));
        scS += dt * (8 + 4 * scDrive);
        while (scGen < scS + 7) ScChart();
        if (HitSeq - scSeq > 8) scSeq = HitSeq - 8;
        while (scSeq < HitSeq) { int k = HitKey[scSeq % 64]; scSeq = scSeq + 1; ScFire(Clamp01(TX[k] / 16.01) * 5 - 0.5, 4, t); }
        for (int i = 0; i < SCN; i++)
            if (scH[i] == 0 && scP[i] <= scS) { scH[i] = 1; if (scL[i] <= 0) ScFire(scA[i], scK[i], t); }
    }
    static void ScKey(int k, double t, List<double[]> p, double[] c)
    {
        double y = Row[k], lane = TX[k] / 3.2 - 0.5;
        int ln = TxI(lane + 0.5); if (ln > 4) ln = 4;
        double beat = 0.5 + 0.5 * Math.Cos(6.2832 * (scS + y - 4) / 4);
        for (int j = 0; j < 3; j++) c[j] = p[0][j] * (0.45 + 0.55 * beat) * (y > 4 ? 1 : 0.8);
        if (y == 4) Mix(p[5], p[5], 0, c);
        double age = t - scFT[ln];
        int fk = TxI(scFK[ln] + 0.5);
        if (age >= 0 && age < 1)
        {   // the lane lights from the judgement row upwards
            double up = Clamp01(1.4 + 34 * age - (4 - y));
            Mix(c, p[fk], up * Math.Exp(-5 * age), c);
            if (y >= 4) Mix(c, p[4], Math.Exp(-9 * age), c);
            if (y == 4) Mix(c, p[5], 1 - Math.Exp(-9 * age), c);
        }
        double q = scS + 4 - y;
        if (y < 5) for (int i = 0; i < SCN; i++)
        {
            double off = q - scP[i];
            if (off < -0.9 || off > scL[i] + 0.9) continue;
            int kd = TxI(scK[i] + 0.5);
            if (scL[i] > 0)
            {
                double on = Clamp01(1.6 + 1.6 * off) * Clamp01(1.6 + 1.6 * (scL[i] - off));
                double dx = Math.Abs(lane - ScLaneAt(i, q));
                double w = Clamp01(2.4 - 3.2 * dx) * on;
                Mix(c, p[kd], w, c);
                if (y == 4) Mix(c, p[4], 0.8 * w, c);
            }
            else if (scH[i] == 0 && ln == TxI(scA[i] + 0.5)) Mix(c, p[kd], Clamp01(1.5 - 1.5 * Math.Abs(off)), c);
        }
        else for (int i = 0; i < SCN; i++)
        {
            if (scL[i] <= 0 || scS < scP[i] || scS > scP[i] + scL[i]) continue;
            double dx = Math.Abs(lane - ScLaneAt(i, scS));
            Mix(c, p[4], 0.6 * Clamp01(1.8 - 2.4 * dx), c);
        }
    }

    // ---------------------------------------------------------------- daylight boost (白天增强), applied to a finished frame
    // Black opaque caps let little light out: whatever is meant to be bright goes to full, faint grounds stay as they are, muddy half-lit
    // mixtures lose their grey. Bright colours keep their hue. The space LED is always taken to full level.
    static double TxBoost(double r, double g, double b, int ch, int k)
    {
        double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
        if (mx < 1) return 0;
        double m = Clamp01((mx / 255 - 0.06) / 0.62);
        double grey = 0.6 * mn * (1 - m);
        double v = (ch == 0 ? r : ch == 1 ? g : b) - grey;
        double lv = Math.Pow(m, 0.8);
        if (lv < mx / 255) lv = mx / 255;                        // never darker than the effect itself
        if (k == SPACE && mx > 40) lv = 1;
        return 255 * lv * v / (mx - grey);
    }
    //JS-END
    // Kintsugi: flowing glaze, two seams from a touch to the nearest gold studs.
    // Store only arrival times on the ceramic, never a history of presses.
    static readonly double[] kilnAt = new double[N];
    static double kilnLast = -1, kilnAuto;
    static int kilnSeq, kilnTurn;
    static void KilnCrack(int src, double t)
    {
        double x = TX[src], y = TxHY(src);
        int first = -1;
        for (int arm = 0; arm < 2; arm++)
        {
            int end = -1;
            double best = 1000;
            for (int i = 0; i < LMN; i++)
            {
                int m = (int)TxLM[i];
                if (m == src || m == first) continue;
                double dx = TX[m]-x, dy = Row[m]-y;
                double cost = dx*dx + dy*dy;
                // Prefer a fork over two seams on top of one another.
                if (first >= 0 && dx*(TX[first]-x)+dy*(Row[first]-y)>0) cost += 26;
                if (cost < best) { best = cost; end = m; }
            }
            first = end;
            double vx = TX[end]-x, vy = Row[end]-y;
            double len = Math.Sqrt(vx*vx+vy*vy);
            for (int k = 0; k < N; k++)
            {
                double dx = TX[k]-x, dy = Row[k]-y;
                double along = (dx*vx+dy*vy)/len;
                if (along < -.6 || along > len+.6) continue;
                double bend = .78*Math.Sin(Math.PI*Clamp01(along/len))*Math.Sin(1.55*along+arm*3);
                if (Math.Abs((dx*vy-dy*vx)/len-bend) > .84) continue;
                double at = t+Math.Max(0,along)/12;
                // A later fork cannot postpone an incoming spark.
                if (kilnAt[k] <= t || at < kilnAt[k]) kilnAt[k] = at;
            }
        }
        kilnAt[src] = t;
    }
    static void KilnUpdate(double t)
    {
        if (!txInit) TxSetup();
        AzKeyRate.Level();
        int seq = HitSeq;
        if (kilnLast < 0 || t < kilnLast || t-kilnLast > 1)
        {
            for (int k = 0; k < N; k++) kilnAt[k] = t-10;
            kilnSeq = seq; kilnTurn = 0;
            KilnCrack(20, t-.38);
            kilnAuto = t+.55;
        }
        kilnLast = t;
        kilnSeq = Math.Max(kilnSeq,seq-4);
        while (kilnSeq < seq)
        {
            KilnCrack(HitKey[kilnSeq++ % 64],t);
            kilnAuto = t+1.15;
        }
        if (t >= kilnAuto)
        {
            kilnTurn = (kilnTurn+1)%N;
            KilnCrack((20+kilnTurn*31)%N,t);
            kilnAuto = t+.92;
        }
    }
    static void KilnKey(int k, double t, List<double[]> p, double[] c)
    {
        if (TxMark(k)>0) { Mix(p[3],p[3],0,c); return; }
        double x = TX[k], y = Row[k];
        double wash = Math.Sin(.81*x - 3.4*t + 1.3*Math.Sin(y*1.12+1.8*t))
                    + .62*Math.Cos(.54*x + 1.45*y + 2.7*t);
        Mix(p[0],p[1],Clamp01(wash+.92),c);
        Mix(c,p[2],Clamp01((wash-.28)*1.45),c);
        double age = t-kilnAt[k];
        if (age < 0 || age > 1.05) return;
        Mix(c,p[3],Clamp01((1.05-age)*2.5),c);
        Mix(c,p[4],Clamp01(1-age/.19),c);
    }

    // Koi: a jointed body follows a steering head at 120 Hz. The newest
    // touch lures the fish, older drops leave short rings on the water.
    const int PondJoints = 8;
    static readonly double[] pondX = new double[PondJoints], pondY = new double[PondJoints];
    static readonly double[] pondRX = new double[3], pondRY = new double[3], pondRT = new double[3];
    static double pondLast = -1, pondUntil, pondAimX, pondAimY, pondAngle, pondBeat;
    static int pondSeq, pondSlot;
    static void PondStep(double t)
    {
        const double dt = 1.0/120;
        double x = pondX[0], y = pondY[0];
        bool chase = t < pondUntil;
        double gx = chase ? pondAimX : 8 + 6.65*Math.Sin(1.08*t);
        double gy = chase ? pondAimY : 2.4 + 1.86*Math.Sin(2.16*t+.42);
        double dx = gx-x, dy = gy-y;
        if (chase && dx*dx+dy*dy < .45) pondUntil = t;
        double delta = Math.Atan2(dy,dx)-pondAngle;
        delta = Math.Atan2(Math.Sin(delta),Math.Cos(delta));
        double turn = (chase ? 10 : 6)*dt;
        pondAngle += Math.Max(-turn,Math.Min(turn,delta));
        double stride = (chase ? 12 : 6.4)*dt;
        pondBeat += stride*2.25;
        double a = pondAngle+.23*Math.Sin(pondBeat);
        pondX[0] = Math.Max(.5,Math.Min(15.5,x+stride*Math.Cos(a)));
        pondY[0] = Math.Max(.2,Math.Min(4.85,y+stride*Math.Sin(a)));
        for (int i=1; i<PondJoints; i++)
        {
            dx = pondX[i]-pondX[i-1]; dy = pondY[i]-pondY[i-1];
            double angle = Math.Atan2(dy,dx)+.006*i*Math.Sin(pondBeat-i*.77);
            pondX[i] = pondX[i-1]+.62*Math.Cos(angle);
            pondY[i] = pondY[i-1]+.62*Math.Sin(angle);
        }
    }
    static void PondUpdate(double t)
    {
        if (!txInit) TxSetup();
        AzKeyRate.Level();
        int seq = HitSeq;
        if (pondLast < 0 || t < pondLast || t-pondLast > 1)
        {
            pondLast = t; pondSeq = seq; pondSlot = 0; pondUntil = t;
            pondBeat = 0; pondAngle = 0;
            for (int i=0; i<PondJoints; i++) { pondX[i] = 8-.62*i; pondY[i] = 2.2; }
            for (int i=0; i<3; i++) pondRT[i] = t-10;
        }
        pondSeq = Math.Max(pondSeq,seq-3);
        while (pondSeq < seq)
        {
            int key = HitKey[pondSeq++ % 64];
            pondRX[pondSlot] = pondAimX = TX[key];
            pondRY[pondSlot] = pondAimY = TxHY(key);
            pondRT[pondSlot] = t; pondSlot = (pondSlot+1)%3;
            pondUntil = t+1.68;
        }
        while (pondLast+1.0/120 <= t) { pondLast += 1.0/120; PondStep(pondLast); }
    }
    static void PondKey(int k, double t, List<double[]> p, double[] c)
    {
        // Five stationary lily pads open a hole in the ripples.
        if (TxMark(k)>0) { Mix(p[5],p[5],0,c); return; }
        double x = TX[k], y = Row[k];
        double wave = .5+.5*Math.Sin(.96*x+3.7*t+1.6*Math.Cos(y*1.2-2*t));
        Mix(p[0],p[1],wave*wave,c);
        for (int i=0; i<3; i++)
        {
            double age = t-pondRT[i];
            if (age<0 || age>.88) continue;
            double dx = x-pondRX[i], dy = y-pondRY[i];
            double gap = Math.Sqrt(dx*dx+dy*dy)-age*7.6;
            Mix(c,p[2],Clamp01((.88-age)*1.7)*Math.Exp(-1.5*gap*gap),c);
        }
        double best = 0;
        int joint = 0;
        for (int i=0; i<PondJoints; i++)
        {
            double dx = x-pondX[i], dy = y-pondY[i];
            double width = i<4 ? 1.23 : (i<6 ? .79 : 1.05);
            double weight = Clamp01((width+.44-Math.Sqrt(dx*dx+dy*dy))*1.7);
            if (weight>best) { best = weight; joint = i; }
        }
        Mix(c,joint==0 || joint==3 || joint==7 ? p[4] : p[3],best,c);
    }

    // ==================================================================================================
    //  ANTIGRAVITY SET (反重力精选 — by Antigravity): two crisp, discrete-stepped, landmark-free effects
    //  tuned for black shine-through PBT caps in a Desert Gold case:
    //    - clockwork (精密齿轮): 5 interlocking mechanical gears with escapement tick-tock & winding overdrive
    //    - tetris    (霓虹方块): 16x6 horizontal-gravity neon Tetris with hard-drop & golden column blasts
    //  Helper prefixes: AgC* (clockwork), AgT* (tetris).
    // ==================================================================================================

    // ---------------------------------------------------------------- clockwork (精密齿轮 — 破框微距机芯):
    // cols = dialPlate, mainGold, gearCyan, gearAccent, rubyJewel
    static double agcT = -1, agcPhase = 0, agcTension = 0.28, agcOver = 0, agcTorqueT = -9;
    static int agcSeq = 0, agcTorqueG = 0;
    static double[] agcSpark = new double[N];
    static readonly double[] AgCGX = {  1.6,   7.4,  11.3,  18.2 };
    static readonly double[] AgCGY = {  6.6,  -2.2,   3.8,   1.2 };
    static readonly double[] AgCGR = {  5.85,  4.95,  2.55,  5.05 };
    static readonly double[] AgCGT = { 14.0,  12.0,   6.0,  12.0 };
    static readonly double[] AgCGS = {  0.75, -0.89,  1.72, -0.87 };
    static readonly int[]    AgCGC = {  1,     2,     3,     1 };
    static void AgCUpdate(double t)
    {
        AzKeyRate.Level();
        if (!txInit) TxSetup();
        if (agcT < 0 || t < agcT - 1 || t > agcT + 1)
        {
            agcT = t; agcSeq = HitSeq; agcPhase = 2.2; agcTension = 0.36; agcOver = 0; agcTorqueT = t - 9;
            for (int k = 0; k < N; k++) agcSpark[k] = t - 99;
        }
        double dt = Math.Max(0, Math.Min(0.2, t - agcT));
        agcT = t;
        if (HitSeq - agcSeq > 8) agcSeq = HitSeq - 8;
        while (agcSeq < HitSeq)
        {
            int k = HitKey[agcSeq % 64]; agcSeq = agcSeq + 1;
            agcSpark[k] = t;
            double kx = TX[k], ky = TxHY(k), bd = 1e9;
            for (int g = 0; g < 4; g++)
            {
                double dx = kx - AgCGX[g], dy = ky - AgCGY[g];
                double d = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - AgCGR[g] * 0.78);
                if (d < bd) { bd = d; agcTorqueG = g; }
            }
            agcTorqueT = t;
            if (agcOver <= 0)
            {
                agcTension = Clamp01(agcTension + (k == SPACE ? 0.22 : 0.13));
                if (agcTension >= 0.99) agcOver = 2.4;
            }
        }
        if (agcOver > 0)
        {
            agcOver -= dt;
            agcTension = Clamp01(agcOver / 2.4);
            agcPhase -= dt * 13.5;
        }
        else
        {
            double rate = 2.8 + 4.4 * agcTension;
            agcPhase += dt * rate;
            agcTension = Math.Max(0.20, agcTension - dt * 0.08);
        }
    }
    static double AgCTickAngle(double phase)
    {
        double fl = Math.Floor(phase), fr = phase - fl;
        double snap = Clamp01(fr / 0.22);
        snap = snap * snap * (3.0 - 2.0 * snap);
        return (fl + snap) * (Math.PI / 6.0);
    }
    static void AgCKey(int k, double t, List<double[]> p, double[] c)
    {
        double x = TX[k], y = Row[k];
        c[0] = p[0][0]; c[1] = p[0][1]; c[2] = p[0][2];

        bool over = agcOver > 0;
        double baseA = over ? (agcPhase * 0.55) : AgCTickAngle(agcPhase);

        int bestG = -1; double bestEdgeDist = 999; double bestR = 999; double bestA = 0;
        for (int g = 0; g < 4; g++)
        {
            double dx = x - AgCGX[g], dy = (y - AgCGY[g]) * 1.12;
            double r = Math.Sqrt(dx * dx + dy * dy);
            double rad = AgCGR[g];
            if (r > rad + 0.32) continue;
            double ed = r / rad;
            if (ed < bestEdgeDist)
            {
                bestEdgeDist = ed; bestG = g; bestR = r;
                bestA = Math.Atan2(dy, dx) - baseA * AgCGS[g] + g * 0.45;
            }
        }
        if (bestG >= 0)
        {
            double rad = AgCGR[bestG];
            double rn = bestR / rad;
            double teeth = Math.Cos(AgCGT[bestG] * bestA);
            double spokes = Math.Cos((bestG == 2 ? 3.0 : 6.0) * bestA);
            bool isPivot = rn < (bestG == 2 ? 0.34 : 0.22);
            double rimIn = bestG == 2 ? 0.48 : 0.60;
            double rimOut = bestG == 2 ? 0.78 : 0.82;
            bool isRim = rn >= rimIn && rn <= rimOut;
            bool isTooth = rn > (rimOut - 0.04) && rn <= 1.04 && teeth > 0.02;
            bool isSpoke = rn >= (bestG == 2 ? 0.30 : 0.22) && rn < (rimIn + 0.04) && spokes > 0.32;
            if (isPivot)
            {
                double[] jc = over ? p[1] : p[4];
                c[0] = jc[0]; c[1] = jc[1]; c[2] = jc[2];
            }
            else if (isTooth || isRim || isSpoke)
            {
                int cs = over ? (1 + ((bestG + 1) % 3)) : AgCGC[bestG];
                double[] gc = p[cs];
                double br = isTooth ? 1.0 : (isRim ? 0.92 : 0.80);
                Mix(c, gc, br, c);
                double delay = Math.Abs(bestG - agcTorqueG) * 0.075;
                double ta = t - agcTorqueT - delay;
                if (ta >= 0 && ta < 0.22) Mix(c, p[4], Clamp01(1.0 - ta / 0.22) * 0.85, c);
            }
        }

        double sp = Math.Exp(-9.0 * (t - agcSpark[k]));
        if (sp > 0.03) Mix(c, p[4], Clamp01(sp), c);
    }

    // ---------------------------------------------------------------- tetris (霓虹方块):
    // cols = bg, c1, c2, c3, c4, c5, c6 (7 colours)
    static int[,] agtBoard = new int[16, 6];
    static int agtType = 0, agtRot = 0, agtCol = 13, agtRow = 2, agtColor = 1;
    static int agtClearCol = -1, agtSeq = 0;
    static double agtClearT = -9, agtT = -1, agtNextStep = 0;
    static readonly int[,,] AgTShapes = {
        { {0,0},{1,0},{2,0},{3,0} },
        { {0,0},{1,0},{0,1},{1,1} },
        { {0,0},{1,0},{2,0},{1,1} },
        { {0,0},{1,0},{2,0},{0,1} },
        { {0,0},{1,0},{2,0},{2,1} },
        { {1,0},{2,0},{0,1},{1,1} },
        { {0,0},{1,0},{1,1},{2,1} }
    };
    static void AgTPieceCell(int type, int rot, int idx, out int ox, out int oy)
    {
        int x = AgTShapes[type, idx, 0], y = AgTShapes[type, idx, 1];
        for (int r = 0; r < (rot & 3); r++) { int nx = -y; int ny = x; x = nx; y = ny; }
        ox = x; oy = y;
    }
    static bool AgTFits(int type, int rot, int cx, int cy)
    {
        for (int i = 0; i < 4; i++)
        {
            int ox, oy; AgTPieceCell(type, rot, i, out ox, out oy);
            int gx = cx + ox, gy = cy + oy;
            if (gx < 0 || gy < 0 || gy >= 6) return false;
            if (gx < 16 && agtBoard[gx, gy] != 0) return false;
        }
        return true;
    }
    static void AgTSpawn()
    {
        agtType = TxI(TxRnd() * 7) % 7;
        agtColor = 1 + (TxI(TxRnd() * 6) % 6);
        int bestRot = 0, bestRow = 2, bestScore = -9999;
        for (int rot = 0; rot < 4; rot++)
        {
            for (int ry = 0; ry < 6; ry++)
            {
                if (!AgTFits(agtType, rot, 14, ry)) continue;
                int lx = 14;
                while (AgTFits(agtType, rot, lx - 1, ry)) lx--;
                int score = -lx * 10;
                for (int i = 0; i < 4; i++)
                {
                    int ox, oy; AgTPieceCell(agtType, rot, i, out ox, out oy);
                    int gx = lx + ox, gy = ry + oy;
                    if (gx == 0 || (gx > 0 && gx < 16 && agtBoard[gx - 1, gy] != 0)) score += 6;
                }
                score += TxI(TxRnd() * 5);
                if (score > bestScore) { bestScore = score; bestRot = rot; bestRow = ry; }
            }
        }
        agtRot = bestRot; agtRow = bestRow; agtCol = 14;
        if (!AgTFits(agtType, agtRot, agtCol, agtRow))
        {
            for (int x = 0; x < 16; x++) for (int y = 0; y < 6; y++) agtBoard[x, y] = 0;
            agtClearCol = 2; agtClearT = agtT;
        }
    }
    static void AgTLock(double t)
    {
        for (int i = 0; i < 4; i++)
        {
            int ox, oy; AgTPieceCell(agtType, agtRot, i, out ox, out oy);
            int gx = agtCol + ox, gy = agtRow + oy;
            if (gx >= 0 && gx < 16 && gy >= 0 && gy < 6) agtBoard[gx, gy] = agtColor;
        }
        for (int x = 0; x < 14; x++)
        {
            int cnt = 0;
            for (int y = 0; y < 6; y++) if (agtBoard[x, y] != 0) cnt++;
            if (cnt >= 5)
            {
                agtClearCol = x; agtClearT = t;
                for (int sx = x; sx < 15; sx++) for (int y = 0; y < 6; y++) agtBoard[sx, y] = agtBoard[sx + 1, y];
                for (int y = 0; y < 6; y++) agtBoard[15, y] = 0;
                break;
            }
        }
        AgTSpawn();
    }
    static void AgTUpdate(double t)
    {
        AzKeyRate.Level();
        if (!txInit) TxSetup();
        if (agtT < 0 || t < agtT - 1 || t > agtT + 1)
        {
            agtT = t; agtSeq = HitSeq; agtClearCol = -1; agtClearT = t - 9;
            for (int x = 0; x < 16; x++) for (int y = 0; y < 6; y++) agtBoard[x, y] = 0;
            int[] seedC = { 1, 2, 3, 4, 5, 6 };
            for (int x = 0; x < 5; x++)
                for (int y = 0; y < 6; y++)
                    if ((x + y) % 5 != 0) agtBoard[x, y] = seedC[(x * 2 + y / 2) % 6];
            AgTSpawn(); agtCol = 10;
            agtNextStep = t + 0.12;
        }
        agtT = t;
        if (HitSeq - agtSeq > 4) agtSeq = HitSeq - 4;
        while (agtSeq < HitSeq)
        {
            int k = HitKey[agtSeq % 64]; agtSeq = agtSeq + 1;
            if (k == SPACE)
            {
                agtClearCol = 0; agtClearT = t;
                for (int sx = 0; sx < 15; sx++) for (int y = 0; y < 6; y++) agtBoard[sx, y] = agtBoard[sx + 1, y];
                for (int y = 0; y < 6; y++) agtBoard[15, y] = 0;
            }
            else
            {
                while (AgTFits(agtType, agtRot, agtCol - 1, agtRow)) agtCol--;
                AgTLock(t);
                agtNextStep = t + 0.13;
            }
        }
        int guard = 0;
        while (t >= agtNextStep && guard++ < 8)
        {
            agtNextStep += 0.12;
            if (AgTFits(agtType, agtRot, agtCol - 1, agtRow)) agtCol--;
            else AgTLock(t);
        }
    }
    static void AgTKey(int k, double t, List<double[]> p, double[] c)
    {
        int gx = Math.Max(0, Math.Min(15, (int)Math.Floor(TX[k])));
        int gy = Row[k];
        int val = agtBoard[gx, gy];
        for (int i = 0; i < 4; i++)
        {
            int ox, oy; AgTPieceCell(agtType, agtRot, i, out ox, out oy);
            if (agtCol + ox == gx && agtRow + oy == gy) { val = agtColor; break; }
        }
        if (val > 0)
        {
            double[] pc = p[1 + ((val - 1) % (p.Count - 1))];
            c[0] = pc[0]; c[1] = pc[1]; c[2] = pc[2];
        }
        else { c[0] = p[0][0]; c[1] = p[0][1]; c[2] = p[0][2]; }
        double ca = t - agtClearT;
        if (agtClearCol >= 0 && ca >= 0 && ca < 0.36 && Math.Abs(gx - agtClearCol) <= 1)
        {
            double fl = Clamp01(1.0 - ca / 0.36);
            Mix(c, p[2], fl, c);
        }
    }

    // ---------------------------------------------------------------- vault (金库重栓 — 瑞士银行机械密码重栓):
    // cols = chamberBlue, mainGold, bronzeGroove, rubyBolt, cyanPin
    const double AgVMX = 12.18, AgVMW = 0.50, AgVP = 9.0, AgVGW = 1.48, AgVSTEP = 0.115;
    static double agvT = -1, agvNextDial = 0, agvIdleAt = 0, agvBoltY = 0.15;
    static double agvModeT = 0, agvShockT = -9, agvLastSlam = -9;
    static int agvSeq = 0, agvMode = 0, agvCycle = 0, agvDecoy = 0;
    static readonly int[] agvFrom = new int[3], agvTo = new int[3];
    static readonly double[] agvStepT = { -9, -9, -9 }, agvLatchT = { -9, -9, -9 };
    static readonly bool[] agvLatched = new bool[3];
    static readonly double[] agvHitT = new double[N];

    static int AgVMod9(int s) { int m = s % 9; return m < 0 ? m + 9 : m; }
    static int AgVNearestAligned(int s)
    {
        int m = AgVMod9(s);
        return m <= 4 ? (s - m) : (s + (9 - m));
    }
    static double AgVPos(int b, double t)
    {
        double u = (t - agvStepT[b]) / AgVSTEP;
        double pos;
        if (u <= 0) pos = agvFrom[b];
        else if (u >= 1.0) pos = agvTo[b];
        else
        {
            double s;
            if (u < 0.68)
            {
                double q = u / 0.68;
                s = 1.10 * (1.0 - (1.0 - q) * (1.0 - q));
            }
            else
            {
                double q = (u - 0.68) / 0.32;
                s = 1.0 + 0.10 * (1.0 - q * q * (3.0 - 2.0 * q));
            }
            pos = agvFrom[b] + (agvTo[b] - agvFrom[b]) * s;
        }
        double sa = t - agvShockT;
        if (sa >= 0 && sa < 0.22)
        {
            double dir = (b == 1) ? -1.0 : 1.0;
            pos += dir * 0.36 * Math.Exp(-17.0 * sa) * Math.Sin(50.0 * sa);
        }
        return pos;
    }
    static void AgVStepBolt(int b, int delta, double t)
    {
        int cur = (t - agvStepT[b] < AgVSTEP * 0.65) ? agvTo[b] : (int)Math.Round(AgVPos(b, t));
        agvFrom[b] = cur;
        agvTo[b] = cur + delta;
        agvStepT[b] = t;
    }
    static void AgVScramble(double t)
    {
        agvCycle++;
        int s0 = (agvCycle % 2 == 0) ? 3 : -3;
        int s1 = (agvCycle % 2 == 0) ? -4 : 4;
        int s2 = (agvCycle % 3 == 0) ? -4 : 4;
        int[] kicks = { s0, s1, s2 };
        for (int b = 0; b < 3; b++)
        {
            int aligned = AgVNearestAligned(agvTo[b]);
            agvFrom[b] = aligned;
            agvTo[b] = aligned + kicks[b];
            agvStepT[b] = t;
            agvLatched[b] = false;
        }
    }
    static void AgVUpdate(double t)
    {
        AzKeyRate.Level();
        if (!txInit) TxSetup();
        if (agvT < 0 || t < agvT - 1.0 || t > agvT + 1.0)
        {
            agvT = t; agvSeq = HitSeq;
            agvFrom[0] = 0; agvTo[0] = 0; agvLatched[0] = true; agvLatchT[0] = t - 1.0;
            agvFrom[1] = 0; agvTo[1] = 0; agvLatched[1] = true; agvLatchT[1] = t - 0.5;
            agvFrom[2] = 2; agvTo[2] = 2; agvLatched[2] = false; agvLatchT[2] = t - 9.0;
            for (int b = 0; b < 3; b++) agvStepT[b] = t - 9.0;
            for (int k = 0; k < N; k++) agvHitT[k] = t - 99.0;
            agvBoltY = 3.35; agvMode = 0; agvModeT = 0; agvShockT = t - 9.0; agvLastSlam = t - 9.0;
            agvNextDial = t + 0.24; agvIdleAt = t; agvCycle = 0; agvDecoy = 0;
        }
        double dt = Math.Max(0.0, Math.Min(0.15, t - agvT));
        agvT = t;

        if (HitSeq - agvSeq > 8) agvSeq = HitSeq - 8;
        while (agvSeq < HitSeq)
        {
            int k = HitKey[agvSeq % 64]; agvSeq = agvSeq + 1;
            if (k < 0 || k >= N) continue;
            agvHitT[k] = t;
            agvIdleAt = t + 1.35;
            if (k == SPACE || k == 55)
            {
                if (t - agvLastSlam > 0.42)
                {
                    for (int b = 0; b < 3; b++)
                    {
                        agvFrom[b] = (int)Math.Round(AgVPos(b, t));
                        agvTo[b] = AgVNearestAligned(agvTo[b]);
                        agvStepT[b] = t - 0.03;
                    }
                    agvMode = 0;
                }
            }
            else
            {
                int b = Row[k] / 2;
                if (b < 0) b = 0; if (b > 2) b = 2;
                if (agvMode != 0)
                {
                    agvMode = 0;
                    double capY = b == 0 ? 0.15 : (b == 1 ? 1.35 : 3.35);
                    if (agvBoltY > capY) agvBoltY = capY;
                }
                if (t - agvStepT[b] >= 0.065)
                {
                    int dir = (k == 26) ? -1 : (TX[k] < 7.5 ? -1 : 1);
                    AgVStepBolt(b, dir, t);
                    double capY = b == 0 ? 0.15 : (b == 1 ? 1.35 : 3.35);
                    if (agvBoltY > capY) agvBoltY = capY;
                }
            }
        }

        if (agvMode == 0)
        {
            if (t >= agvIdleAt && t >= agvNextDial)
            {
                agvNextDial = t + 0.25;
                int targetB = -1;
                for (int b = 0; b < 3; b++)
                {
                    if (AgVMod9(agvTo[b]) != 0) { targetB = b; break; }
                }
                if (targetB >= 0)
                {
                    agvDecoy++;
                    if (targetB < 2 && (agvDecoy % 4 == 2) && AgVMod9(agvTo[2]) != 0)
                    {
                        int m2 = AgVMod9(agvTo[2]);
                        AgVStepBolt(2, m2 <= 4 ? -1 : 1, t);
                    }
                    else
                    {
                        int m = AgVMod9(agvTo[targetB]);
                        int step = m <= 4 ? -1 : 1;
                        AgVStepBolt(targetB, step, t);
                    }
                }
            }

            bool ok0 = (AgVMod9(agvTo[0]) == 0) && (t - agvStepT[0] >= 0.085);
            bool ok1 = ok0 && (AgVMod9(agvTo[1]) == 0) && (t - agvStepT[1] >= 0.085);
            bool ok2 = ok1 && (AgVMod9(agvTo[2]) == 0) && (t - agvStepT[2] >= 0.085);

            bool[] oks = { ok0, ok1, ok2 };
            for (int b = 0; b < 3; b++)
            {
                if (oks[b] && !agvLatched[b]) { agvLatched[b] = true; agvLatchT[b] = t; }
                else if (!oks[b]) agvLatched[b] = false;
            }

            if (ok2)
            {
                agvMode = 1;
                agvModeT = 0;
                agvLastSlam = t;
            }
            else
            {
                double wantY = !ok0 ? 0.15 : (!ok1 ? 1.35 : 3.35);
                if (agvBoltY < wantY) agvBoltY = Math.Min(wantY, agvBoltY + dt * 26.0);
                else if (agvBoltY > wantY) agvBoltY = Math.Max(wantY, agvBoltY - dt * 32.0);
            }
        }
        else if (agvMode == 1)
        {
            double prevT = agvModeT;
            agvModeT += dt;
            if (agvBoltY < 5.35)
            {
                agvBoltY = Math.Min(5.35, agvBoltY + dt * 52.0);
                if (agvBoltY >= 5.35 && prevT < 0.25) agvShockT = t;
            }
            else if (prevT == 0)
            {
                agvShockT = t;
            }
            if (agvModeT >= 0.96)
            {
                agvMode = 2;
                agvModeT = 0;
            }
        }
        else
        {
            agvModeT += dt;
            agvBoltY = Math.Max(0.15, 5.35 - (agvModeT / 0.17) * 5.20);
            if (agvModeT >= 0.19)
            {
                agvBoltY = 0.15;
                AgVScramble(t);
                agvMode = 0;
                agvNextDial = t + 0.34;
            }
        }
    }
    static void AgVKey(int k, double t, List<double[]> p, double[] c)
    {
        double x = TX[k];
        int row = Row[k];
        int b = row / 2; if (b > 2) b = 2;
        int sub = row % 2;

        double rib = 0.80 + 0.20 * Math.Cos(Math.PI * x);
        double bgScale = (k == SPACE) ? 0.54 : rib;
        c[0] = p[0][0] * bgScale;
        c[1] = p[0][1] * bgScale;
        c[2] = p[0][2] * bgScale;

        double pos = AgVPos(b, t);
        double rel = (x - AgVMX) - pos;
        double q = rel - AgVP * Math.Floor((rel + 0.5 * AgVP) / AgVP);
        double aq = Math.Abs(q);

        if (aq >= AgVGW)
        {
            double jawDist = aq - AgVGW;
            bool isShearPin = agvLatched[b] && (agvMode == 0) && (sub == 0) && (q < -AgVGW) && (jawDist < 1.05) && (x > 9.4) && (x < 10.68);
            if (isShearPin)
            {
                c[0] = p[4][0]; c[1] = p[4][1]; c[2] = p[4][2];
            }
            else if (jawDist < 1.05)
            {
                c[0] = p[1][0]; c[1] = p[1][1]; c[2] = p[1][2];
            }
            else if (sub == 0)
            {
                double tooth = Math.Cos(Math.PI * rel);
                double crest = Clamp01(0.5 + 2.2 * tooth);
                Mix(p[2], p[1], 0.25 + 0.75 * crest, c);
                double clickAge = t - agvStepT[b];
                if (clickAge >= 0 && clickAge < 0.085 && crest > 0.6)
                {
                    Mix(c, p[1], 1.0, c);
                }
            }
            else
            {
                Mix(p[2], p[1], 0.36, c);
            }
        }
        else
        {
            double recess = (k == SPACE) ? 0.50 : 0.72;
            c[0] = p[0][0] * recess;
            c[1] = p[0][1] * recess;
            c[2] = p[0][2] * recess;
        }

        if (Math.Abs(x - AgVMX) <= AgVMW)
        {
            double fill = Clamp01((agvBoltY + 0.42 - row) / 0.50);
            if (fill > 0.05)
            {
                double[] boltCol = p[3];
                c[0] = p[0][0] * 0.4; c[1] = p[0][1] * 0.4; c[2] = p[0][2] * 0.4;
                Mix(c, boltCol, fill, c);
                double sa = t - agvShockT;
                if (sa >= 0 && sa < 0.16)
                {
                    Mix(c, p[2], Clamp01(1.0 - sa / 0.16) * 0.45, c);
                }
            }
        }

        double ha = t - agvHitT[k];
        if (ha >= 0 && ha < 0.15)
        {
            if (ha < 0.055) { c[0] = p[4][0]; c[1] = p[4][1]; c[2] = p[4][2]; }
            else Mix(c, p[1], Clamp01(1.0 - (ha - 0.055) / 0.095), c);
        }
    }

    // ---------------------------------------------------------------- horizon (苍穹地平仪 — 战机飞控姿态陀螺仪):
    // cols = skyBlue, horizonGold, diveCopper, rubyWing, climbCyan
    const double AgHCX = 6.75, AgHCY = 3.0;
    static double aghT = -1, aghRollFrom = 0, aghRollTo = 0, aghPitchFrom = 0, aghPitchTo = 0;
    static double aghMoveT = -9, aghMoveDur = 0.18, aghNextStep = 0, aghIdleAt = 0;
    static double aghBarrelT = -9, aghBarrelBase = 0, aghLockFlash = -9;
    static int aghSeq = 0, aghStepIdx = 0;
    static readonly double[] aghHitT = new double[N];

    static readonly double[,] AgHPlan = {
        { -0.38,  0.00, 0.80 },
        { -0.22,  1.00, 0.72 },
        {  0.40,  0.00, 0.82 },
        {  0.00, -1.00, 0.68 },
        {  0.00,  1.00, 0.72 },
        {  9.99,  0.00, 1.10 }
    };

    static double AgHServo(double u)
    {
        if (u <= 0) return 0;
        if (u >= 1.0) return 1.0;
        if (u < 0.66)
        {
            double q = u / 0.66;
            return 1.11 * (1.0 - (1.0 - q) * (1.0 - q));
        }
        double r = (u - 0.66) / 0.34;
        return 1.0 + 0.11 * (1.0 - r * r * (3.0 - 2.0 * r));
    }
    static void AgHAttitude(double t, out double roll, out double pitch)
    {
        double u = (t - aghMoveT) / Math.Max(0.05, aghMoveDur);
        double s = AgHServo(u);
        roll = aghRollFrom + (aghRollTo - aghRollFrom) * s;
        pitch = aghPitchFrom + (aghPitchTo - aghPitchFrom) * s;

        double ba = t - aghBarrelT;
        if (ba >= 0 && ba < 0.56)
        {
            double bu = ba / 0.56;
            double ease = bu < 0.5 ? (2.0 * bu * bu) : (1.0 - Math.Pow(-2.0 * bu + 2.0, 2.0) / 2.0);
            roll = aghBarrelBase * (1.0 - ease) + 2.0 * Math.PI * ease;
            pitch *= (1.0 - ease);
        }
    }
    static void AgHCommand(double newRoll, double newPitch, double dur, double t)
    {
        double curR, curP;
        AgHAttitude(t, out curR, out curP);
        while (curR > Math.PI) curR -= 2.0 * Math.PI;
        while (curR < -Math.PI) curR += 2.0 * Math.PI;
        aghRollFrom = curR; aghPitchFrom = curP;
        aghRollTo = newRoll; aghPitchTo = newPitch;
        aghMoveT = t; aghMoveDur = dur;
    }
    static void AgHUpdate(double t)
    {
        AzKeyRate.Level();
        if (!txInit) TxSetup();
        if (aghT < 0 || t < aghT - 1.0 || t > aghT + 1.0)
        {
            aghT = t; aghSeq = HitSeq;
            aghRollFrom = -0.38; aghRollTo = -0.38;
            aghPitchFrom = 0.0; aghPitchTo = 0.0;
            aghMoveT = t - 1.0; aghMoveDur = 0.18;
            aghBarrelT = t - 9.0; aghLockFlash = t - 9.0;
            aghStepIdx = 0; aghNextStep = t + 0.55; aghIdleAt = t;
            for (int k = 0; k < N; k++) aghHitT[k] = t - 99.0;
        }
        aghT = t;

        if (HitSeq - aghSeq > 8) aghSeq = HitSeq - 8;
        while (aghSeq < HitSeq)
        {
            int k = HitKey[aghSeq % 64]; aghSeq = aghSeq + 1;
            if (k < 0 || k >= N) continue;
            aghHitT[k] = t;
            aghIdleAt = t + 1.45;

            if (k == SPACE || k == 55)
            {
                if (t - aghBarrelT > 0.62)
                {
                    double curR, curP;
                    AgHAttitude(t, out curR, out curP);
                    while (curR > Math.PI) curR -= 2.0 * Math.PI;
                    while (curR < -Math.PI) curR += 2.0 * Math.PI;
                    aghBarrelBase = curR;
                    aghBarrelT = t;
                    aghRollFrom = 0; aghRollTo = 0;
                    aghPitchFrom = 0; aghPitchTo = 0;
                    aghMoveT = t; aghMoveDur = 0.56;
                    aghLockFlash = t + 0.52;
                }
            }
            else if (t - aghBarrelT > 0.50)
            {
                double kx = TX[k];
                int ky = Row[k];
                double bankKick = (kx < AgHCX) ? -0.21 : 0.21;
                double nextR = Math.Max(-0.68, Math.Min(0.68, aghRollTo * 0.72 + bankKick));
                double pitchGoal = (ky <= 1) ? -1.0 : (ky >= 4 ? 1.0 : 0.0);
                double nextP = Math.Max(-1.30, Math.Min(1.30, aghPitchTo * 0.55 + pitchGoal * 0.55));
                AgHCommand(nextR, nextP, 0.11, t);
            }
        }

        if (t >= aghIdleAt && t >= aghNextStep && (t - aghBarrelT > 0.60))
        {
            aghStepIdx = (aghStepIdx + 1) % 6;
            double rCmd = AgHPlan[aghStepIdx, 0];
            double pCmd = AgHPlan[aghStepIdx, 1];
            double hold = AgHPlan[aghStepIdx, 2];
            if (rCmd > 9.0)
            {
                double curR, curP;
                AgHAttitude(t, out curR, out curP);
                while (curR > Math.PI) curR -= 2.0 * Math.PI;
                while (curR < -Math.PI) curR += 2.0 * Math.PI;
                aghBarrelBase = curR;
                aghBarrelT = t;
                aghRollFrom = 0; aghRollTo = 0;
                aghPitchFrom = 0; aghPitchTo = 0;
                aghMoveT = t; aghMoveDur = 0.56;
                aghLockFlash = t + 0.52;
            }
            else
            {
                AgHCommand(rCmd, pCmd, 0.19, t);
                aghLockFlash = t + 0.15;
            }
            aghNextStep = t + hold;
        }
    }
    static void AgHKey(int k, double t, List<double[]> p, double[] c)
    {
        double x = TX[k], y = Row[k];
        double roll, pitch;
        AgHAttitude(t, out roll, out pitch);

        double cs = Math.Cos(roll), sn = Math.Sin(roll);
        double dx = x - AgHCX, dy = y - AgHCY;
        double along = dx * cs + dy * sn;
        double s = (-dx * sn + dy * cs) + pitch;
        double absS = Math.Abs(s);

        bool isWing = (k == 46 || k == 47 || k == 50 || k == 51);
        bool nearWing = (k == 45 || k == 48 || k == 49 || k == 52);

        if (absS <= 0.53)
        {
            c[0] = p[1][0]; c[1] = p[1][1]; c[2] = p[1][2];
        }
        else if (s < -0.53)
        {
            double skyDepth = Clamp01((-s - 0.53) / 3.8);
            double bevel = (absS < 0.88) ? 0.52 : (0.85 + 0.35 * (1.0 - skyDepth));
            c[0] = Math.Min(255, p[0][0] * bevel);
            c[1] = Math.Min(255, p[0][1] * bevel);
            c[2] = Math.Min(255, p[0][2] * bevel);

            double aAlong = Math.Abs(along);
            bool inCorridor = !nearWing && (aAlong >= 1.35 && aAlong <= 4.75);
            if (inCorridor && (Math.Abs(s + 2.0) < 0.44 || Math.Abs(s + 4.0) < 0.44))
            {
                c[0] = p[4][0]; c[1] = p[4][1]; c[2] = p[4][2];
            }
        }
        else
        {
            double bevel = (absS < 0.88) ? 0.08 : 0.14;
            c[0] = p[2][0] * bevel;
            c[1] = p[2][1] * bevel * 0.45;
            c[2] = 4;

            double aAlong = Math.Abs(along);
            bool isDiveBar = !nearWing && (aAlong >= 1.35 && aAlong <= 4.75) && (Math.Abs(s - 2.0) < 0.44 || Math.Abs(s - 4.0) < 0.44);
            if (isDiveBar)
            {
                c[0] = p[2][0]; c[1] = p[2][1]; c[2] = p[2][2];
            }
        }

        if (isWing)
        {
            c[0] = p[3][0]; c[1] = p[3][1]; c[2] = p[3][2];
        }

        double ha = t - aghHitT[k];
        if (ha >= 0 && ha < 0.13)
        {
            if (ha < 0.05) { c[0] = p[4][0]; c[1] = p[4][1]; c[2] = p[4][2]; }
            else { c[0] = p[1][0]; c[1] = p[1][1]; c[2] = p[1][2]; }
        }

        if (k == SPACE)
        {
            double mx = Math.Max(c[0], Math.Max(c[1], c[2]));
            if (mx < 95)
            {
                c[0] = Math.Min(36, c[0]);
                c[1] = Math.Min(12, c[1]);
                c[2] = Math.Min(36, c[2]);
            }
        }
    }

    public static void Boost(byte[] rgb)
    {
        for (int k = 0; k < N; k++)
        {
            double r = rgb[k * 3], g = rgb[k * 3 + 1], b = rgb[k * 3 + 2];
            for (int i = 0; i < 3; i++) rgb[k * 3 + i] = (byte)Math.Max(0, Math.Min(255, TxBoost(r, g, b, i, k)));
        }
    }

    public static void Render(string effect, double t, List<double[]> cols, byte[] outRgb, double[] state)
    {
        double[] c = new double[3]; double[] tmp = new double[3];
        double[] c0 = cols[0]; double[] c1 = cols.Count > 1 ? cols[1] : cols[0]; double[] c2 = cols.Count > 2 ? cols[2] : c1;
        for (int k = 0; k < N; k++)
        {
            double x = X[k], y = Row[k];
            switch (effect)
            {
                case "kintsugi":
                    if (k == 0) KilnUpdate(t);
                    if (cols.Count >= 5) KilnKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "koi":
                    if (k == 0) PondUpdate(t);
                    if (cols.Count >= 6) PondKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "inkwar":
                    if (k == 0) IkUpdate(t);
                    if (cols.Count >= 5) IkKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "hive":
                    if (k == 0) HvUpdate(t);
                    if (cols.Count >= 6) HvKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "slash":
                    if (k == 0) SlUpdate(t);
                    if (cols.Count >= 3) SlKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "score":
                    if (k == 0) ScUpdate(t, AzKeyRate.Level());
                    if (cols.Count >= 6) ScKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "eclipse-tide":
                    if (cols.Count >= 6) EclipseTide(k, x, y, t, cols, c);
                    else Mix(c0, c1, 0, c);
                    break;
                case "neon-plaza":
                    if (cols.Count >= 7) PlazaKey(k, x, y, t, cols, c);
                    else Mix(c0, c1, 0, c);
                    break;
                case "gold-skyline":
                    if (k == 0) SkyUpdate(t);
                    if (cols.Count >= 2) SkyKey(x, y, cols, c);
                    else Mix(c0, c1, 0, c);
                    break;
                case "jade-wings":
                    if (k == 0) JadeUpdate(t);
                    if (cols.Count >= 2) JadeKey(x, y, cols, c);
                    else Mix(c0, c1, 0, c);
                    break;
                case "clockwork":
                    if (k == 0) AgCUpdate(t);
                    if (cols.Count >= 5) AgCKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "tetris":
                    if (k == 0) AgTUpdate(t);
                    if (cols.Count >= 7) AgTKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "vault":
                    if (k == 0) AgVUpdate(t);
                    if (cols.Count >= 5) AgVKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "horizon":
                    if (k == 0) AgHUpdate(t);
                    if (cols.Count >= 5) AgHKey(k, t, cols, c); else Mix(c0, c1, 0, c);
                    break;
                case "galaxy":
                {   // background c0, slow shimmer band of c1, twinkling stars of c2
                    double band = 0.5 + 0.5 * Math.Sin(x * 0.45 - y * 0.6 - t * 0.9);
                    Mix(c0, c1, 0.35 * band * band, c);
                    int slot = (int)Math.Floor(t * 0.7 + Hash(k, 7) * 10);
                    double r = Hash(k, slot);
                    if (r > 0.72)
                    {
                        double ph = Frac(t * 0.7 + Hash(k, 7) * 10);
                        double tw = Math.Sin(ph * Math.PI); tw = tw * tw;
                        Mix(c, c2, tw, c);
                    }
                    break;
                }
                case "flow":
                {   // palette gradient flowing diagonally
                    Pal(cols, x / 16.0 + y * 0.05 - t * 0.12, c);
                    break;
                }
                case "breathe":
                {   // two-tone breathing with left->right phase offset
                    double b = 0.5 + 0.5 * Math.Sin(t * 1.6 - x * 0.18);
                    Mix(c0, c1, b, c);
                    break;
                }
                case "rain":
                {   // falling drops per column on background c0, head c2 tail c1
                    int col = (int)Math.Floor(x);
                    double sp = 2.2 + 2.5 * Hash(col, 3);
                    double head = Frac(t * sp / 8.0 + Hash(col, 11)) * 8.0 - 1.0;
                    double d = head - y;
                    c[0] = c0[0]; c[1] = c0[1]; c[2] = c0[2];
                    if (d >= 0 && d < 3) { Mix(c1, c0, d / 3.0, tmp); c[0] = tmp[0]; c[1] = tmp[1]; c[2] = tmp[2]; if (d < 0.6) Mix(c, c2, 1 - d / 0.6, c); }
                    break;
                }
                case "pulse":
                {   // rings expanding from the keyboard centre
                    double dx = x - 7.5, dy = (y - 2.8) * 1.3;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    double ring = Frac(dist / 6.0 - t * 0.5);
                    double w = Math.Exp(-Math.Pow((ring - 0.15) / 0.09, 2));
                    Pal(cols.Count > 2 ? cols.GetRange(1, cols.Count - 1) : cols, dist / 9.0 - t * 0.1, tmp);
                    Mix(c0, tmp, Clamp01(w), c);
                    break;
                }
                case "fire":
                {   // heat rising from the bottom rows: c0 dark, c1 mid, c2 hot
                    double n = Hash((int)Math.Floor(x * 2), (int)Math.Floor(t * 8)) * 0.5 + Hash((int)Math.Floor(x * 2), (int)Math.Floor(t * 8) + 1) * 0.5;
                    double h = Clamp01((y / 5.0) * 1.15 - 0.25 + 0.35 * (n - 0.5) + 0.12 * Math.Sin(t * 3 + x));
                    if (h < 0.5) Mix(c0, c1, h * 2, c); else Mix(c1, c2, (h - 0.5) * 2, c);
                    break;
                }
                case "wheel":
                {
                    if (k == 0) WheelState(t, out wS, out wV, out wFlash);
                    WheelKey(x, y, cols, c);
                    break;
                }
                case "orb":
                {
                    if (k == 0) OrbRunTo(t);
                    OrbKey(x, y, cols, c);
                    break;
                }
                case "balls":
                {
                    if (k == 0) BallsRunTo(t);
                    BallsKey(x, y, cols, c);
                    break;
                }
                case "glitch":
                {   // big-pixel starry night, 1x1..5x5 "stars", hard glitch flicker: cols = bg, main, accent, spark
                    double[] bg = c0, main = c1, acc = c2, spark = cols.Count > 3 ? cols[3] : c2;
                    int g = (int)Math.Floor(t * 15);
                    if (k == 0) GlitchStars(t);
                    int bs = (int)Math.Floor(t / 5.3); double db = t - (bs * 5.3 + Hash(bs, 77) * 3.5);
                    if (db >= 0 && db < 0.22)
                    {
                        double rn = Hash(k, g);
                        double[] nc = rn > 0.85 ? spark : rn > 0.5 ? main : rn > 0.3 ? acc : bg;
                        c[0] = nc[0]; c[1] = nc[1]; c[2] = nc[2]; break;
                    }
                    if (db >= 0.22 && db < 0.34) { c[0] = 0; c[1] = 0; c[2] = 0; break; }
                    int tk = (int)Math.Floor(t * 4); int yi = (int)y; double shift = 0; bool tear = false;
                    if (Hash(yi * 5, tk) > 0.86) { shift = Hash(yi, tk + 9) > 0.5 ? 2 : -2; tear = true; }
                    double xs = x + shift, best = 0; double[] col = main;
                    for (int i = 0; i < NStars; i++)
                    {
                        if (!(gsX[i] <= xs && xs < gsX[i] + gsW[i] && gsY[i] <= y && y < gsY[i] + gsH[i])) continue;
                        double ph = gsPh[i], r2 = gsR[i], env; double[] cc = r2 < 0.62 ? main : r2 < 0.9 ? acc : spark;
                        if (ph < 0.04) { env = 1; cc = spark; }
                        else if (ph < 0.55) env = 0.85;
                        else if (ph < 0.75) env = Math.Round((1 - (ph - 0.55) / 0.2) * 3) / 3 * 0.85;
                        else continue;
                        if (Hash(i * 7 + 3, g) > 0.82) env *= 0.15;
                        if (env > best) { best = env; col = cc; }
                    }
                    if (Hash(k + 40, g) > 0.992) { best = 1; col = spark; }
                    double sc = Frac(t * 0.35) * 8 - 1;
                    if (Math.Abs(y - sc) < 0.5) Mix(bg, main, 0.12, tmp); else { tmp[0] = bg[0]; tmp[1] = bg[1]; tmp[2] = bg[2]; }
                    Mix(tmp, col, best, c);
                    if (tear) Mix(c, acc, 0.35, c);
                    break;
                }
                case "audio":
                {   // sound wave: centre column = now, older levels scroll outward; left half = L channel, right half = R
                    if (k == 0) AudioTick(t);
                    double dxc = x - 8.0; int back = (int)Math.Floor(Math.Abs(dxc) * 1.6);
                    double lv = dxc < 0 ? Hist(histL, back) : Hist(histR, back);
                    lv = Math.Pow(Clamp01(lv * 1.25), 0.7);
                    double hgt = (5.0 - y) / 5.0;                 // 0 bottom row .. 1 top row
                    double lit = Clamp01((lv - hgt) * 4 + 0.5);
                    Pal(cols.Count > 2 ? cols.GetRange(1, cols.Count - 1) : cols, hgt * 0.9 + 0.02, tmp);
                    Mix(c0, tmp, lit, c);
                    break;
                }

                case "pendulum":
                {
                    PendulumKey(k, x, y, t, cols, c);
                    break;
                }
                case "dragons":
                {
                    if (k == 0) DrRunTo(t);
                    DrKey(x, y, t, cols, c);
                    break;
                }
                case "ecg":
                {
                    if (k == 0) E2Update(t);
                    E2Key(x, y, t, cols, c);
                    break;
                }
                    case "gradwave":
                {   // Gear Link gradient preset scrolling left -> right like the rainbow wave (~4 keys/s, one gradient across the board)
                    GwColor(t * 0.25 - x / 16.0, cols, c);
                    break;
                }
                    case "rainbow":
                {   // classic rainbow wave: one full spectrum across the board, scrolling left -> right (~4 keys/s)
                    RbHue(t * 0.25 - x / 16.0, c);
                    break;
                }
                case "rainbow-diag":
                {   // diagonal rainbow wave
                    RbHue(t * 0.25 - (x + y * 1.3) / 20.0, c);
                    break;
                }
                case "rainbow-ring":
                {   // rainbow rings expanding from the centre
                    double dx = x - 7.5, dy = (y - 2.5) * 1.1;
                    RbHue(t * 0.3 - Math.Sqrt(dx * dx + dy * dy) / 9.0, c);
                    break;
                }
                case "rainbow-spin":
                {   // rainbow wheel rotating around the centre
                    double dx = x - 7.5, dy = (y - 2.5) * 1.6;
                    RbHue(Math.Atan2(dy, dx) / (2 * Math.PI) + t * 0.22, c);
                    break;
                }
                case "colorcycle":
                {   // the whole board glides through the spectrum together (12.5 s per lap)
                    RbHue(t * 0.08, c);
                    break;
                }
                case "kaleido":
                {
                    KlBloomKey(k, x, y, t, cols, c);
                    break;
                }
                case "kaleido-glass":
                {
                    KlGlassKey(k, x, y, t, cols, c);
                    break;
                }
                case "kaleido6":
                {
                    K6Key(k, x, y, t, cols, c);
                    break;
                }
                default:
                    c[0] = c0[0]; c[1] = c0[1]; c[2] = c0[2]; break;
            }
            outRgb[k * 3] = (byte)Math.Max(0, Math.Min(255, c[0]));
            outRgb[k * 3 + 1] = (byte)Math.Max(0, Math.Min(255, c[1]));
            outRgb[k * 3 + 2] = (byte)Math.Max(0, Math.Min(255, c[2]));
        }
    }

    // run animation until stopFile exists or seconds elapse (<=0 = forever)
    public static string Run(string effect, List<double[]> cols, double speed, double seconds, int fps, string stopFile)
    {
        using (var d = Open())
        {
            byte[] rgb = new byte[N * 3];
            d.Drain();
            var sw = Stopwatch.StartNew();
            int frames = 0, fails = 0;
            int frameMs = 1000 / Math.Max(1, fps);
            while (true)
            {
                double t = sw.Elapsed.TotalSeconds * speed;
                Render(effect, t, cols, rgb, null);
                if (!SendFrame(d, rgb)) { fails++; if (fails > 50) return "too many failures"; Thread.Sleep(200); continue; }
                frames++;
                if (seconds > 0 && sw.Elapsed.TotalSeconds >= seconds) break;
                if (stopFile != null && (frames % 10 == 0) && File.Exists(stopFile)) break;
                int wait = frameMs - (int)(sw.ElapsedMilliseconds % frameMs);
                Thread.Sleep(Math.Max(1, wait));
            }
            return string.Format("frames={0} secs={1:F1} fps={2:F1} fails={3}", frames, sw.Elapsed.TotalSeconds, frames / sw.Elapsed.TotalSeconds, fails);
        }
    }
}

// Windows Core Audio peak meter (default render device). Read-only loudness, no audio data captured.
public static class AzAudio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { int EnumAudioEndpoints(int f, int m, out IntPtr d); int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice dev); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation { int GetPeakValue(out float p); int GetMeteringChannelCount(out int c); int GetChannelsPeakValues(int n, [Out, MarshalAs(UnmanagedType.LPArray)] float[] v); }

    static IAudioMeterInformation meter; static DateTime lastInit = DateTime.MinValue;
    static void Init()
    {
        lastInit = DateTime.Now;
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            IMMDevice dev; en.GetDefaultAudioEndpoint(0, 1, out dev);
            Guid iid = typeof(IAudioMeterInformation).GUID; object o;
            dev.Activate(ref iid, 23, IntPtr.Zero, out o);
            meter = (IAudioMeterInformation)o;
        }
        catch (Exception e) { meter = null; LastError = e.Message; }
    }
    public static string LastError = "";
    public static bool Ok { get { return meter != null; } }
    // returns {left, right} peak 0..1
    public static float[] Peaks()
    {
        float[] r = new float[2];
        if (meter == null && (DateTime.Now - lastInit).TotalSeconds > 5) Init();
        if (meter == null) return r;
        try
        {
            int n; meter.GetMeteringChannelCount(out n);
            if (n >= 2) { float[] v = new float[n]; meter.GetChannelsPeakValues(n, v); r[0] = v[0]; r[1] = v[1]; }
            else { float p; meter.GetPeakValue(out p); r[0] = p; r[1] = p; }
        }
        catch { meter = null; }
        return r;
    }
}

public static class AzWin
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static string ForegroundProcess()
    {
        try
        {
            uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            using (var p = Process.GetProcessById((int)pid)) return p.ProcessName;
        }
        catch { return ""; }
    }
}

public class AzScene
{
    public string Name = "";
    public string Effect = "galaxy";
    public List<double[]> Cols = new List<double[]>();
    public double Speed = 1.0;
    public int Bright = 100;
    public bool Boost = true;         // daylight boost for animated effects; "boost": false in the design opts out
    public byte[] StaticRgb;          // non-null = static per-key frame
    public string[] Match = new string[0];
}

public static class AzDirector
{
    static volatile bool flashReq;
    public static void RequestFlash() { flashReq = true; }
    public static double[] FlashColor = { 255, 110, 0 }, FlashHot = { 255, 226, 170 };

    // lighthouse (灯塔): spotlight-dims the current effect, an orange tower rises in the middle, the lamp on the
    // F row ignites, and a light cone (+1 deg above horizontal down to -30 deg) sweeps left/right twice:
    // bright orange main beam along the top, pale-yellow fill below it; ~5.8 s
    public static double[] FlashYellow = { 255, 240, 160 };
    static void Overlay(double age, byte[] o)
    {
        const double T = 5.8, lx = 7.5, MaxAng = 30, Sweep = 2.4;
        if (age < 0 || age > T) return;
        double fade = age < 5.3 ? 1 : 1 - (age - 5.3) / 0.5;
        double dim = 1 - 0.8 * Math.Min(1, age / 0.2) * fade;
        double sw = (age > 0.45 && age < 0.45 + 2 * Sweep) ? Math.Sin((age - 0.45) / Sweep * 2 * Math.PI) : 0;
        int side = sw >= 0 ? 1 : -1; double reach = 9.5 * Math.Abs(sw);
        for (int k = 0; k < AzFx.N; k++)
        {
            double x = AzFx.X[k], y = AzFx.Row[k];
            double I = 0, hot = 0, yel = 0;
            if (y >= 1)
            {
                double hw = 0.6 + 0.22 * (y - 1);
                double rise = Math.Max(0, Math.Min(1, (age / 0.35) * 5 - (5 - y)));
                if (Math.Abs(x - lx) <= hw) I = Math.Max(I, rise);
                if (AzFx.Names[k] == "Space") I = Math.Max(I, rise * 0.55);
            }
            if (y == 0 && Math.Abs(x - lx) < 0.6) { double ign = Math.Max(0, Math.Min(1, (age - 0.35) / 0.1)); I = Math.Max(I, ign); hot = Math.Max(hot, ign); }
            if (age > 0.45 && reach > 0.3)
            {
                double dx = (x - lx) * side, dy = y;
                if (dx > 0.4)
                {
                    double ang = Math.Atan2(dy, dx) * 180 / Math.PI, along = Math.Sqrt(dx * dx + dy * dy);
                    if (ang >= -1 && ang <= MaxAng && dx <= reach + 0.8)
                    {
                        double reachf = Math.Max(0, Math.Min(1, (reach + 0.8 - dx) / 1.2));
                        if (ang <= 12)
                        {
                            double b = (y == 0 ? 1.0 : 0.8) * reachf;
                            I = Math.Max(I, b); hot = Math.Max(hot, 0.55 * b * Math.Max(0, 1 - along / 12));
                        }
                        else
                        {
                            double f = (0.55 + 0.45 * Math.Pow(Math.Max(0, 1 - (ang - 12) / (MaxAng - 12)), 0.5)) * Math.Max(0, Math.Min(1, 1.15 - along / 14)) * reachf;
                            if (f > I * 0.6) yel = Math.Max(yel, f);
                            I = Math.Max(I, f);
                        }
                    }
                }
            }
            if (age > 0.35 && age < 0.9) I = Math.Max(I, 0.28 * Math.Exp(-(age - 0.35) * 6));
            I = Math.Min(1, I) * fade; hot = Math.Min(1, hot) * fade; yel = Math.Min(1, yel) * fade;
            bool useYellow = yel > 0 && yel >= I * 0.99;
            for (int ch = 0; ch < 3; ch++)
            {
                double fc = useYellow ? FlashYellow[ch] : FlashColor[ch] + (FlashHot[ch] - FlashColor[ch]) * hot;
                double b = o[k * 3 + ch] * dim;
                o[k * 3 + ch] = (byte)Math.Max(0, Math.Min(255, b + (fc - b) * I));
            }
        }
    }

    // scenes[0] is the default; others win when the foreground process name contains one of Match (case-insensitive)
    static AzHid TryOpen()
    {
        try
        {
            var d = AzFx.Open(); d.Drain();
            d.Xfer(AzFx.Aura(15, 0, 100, new int[3], new int[3], new int[3], 0)); // direct mode
            return d;
        }
        catch { return null; }
    }

    // Live switching: the tray (or azfx.ps1) drops switch.txt and the running worker fades to that design within a moment, instead of
    // two new PowerShell processes being started. One "key=value" per line; see switch-lib.ps1. anim.live = pid of a worker that can do it.
    static AzScene ReadSwitch(string file, ref int frameMs)
    {
        string[] lines;
        try { lines = File.ReadAllLines(file); } catch { return null; }          // still being written: next round
        try { File.Delete(file); } catch { }
        var s = new AzScene(); bool ok = false;
        foreach (var line in lines)
        {
            int e = line.IndexOf('='); if (e <= 0) continue;
            string k = line.Substring(0, e), v = line.Substring(e + 1);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            try
            {
                if (k == "name") s.Name = v;
                else if (k == "effect") { s.Effect = v; ok = v.Length > 0; }
                else if (k == "speed") s.Speed = double.Parse(v, inv);
                else if (k == "bright") s.Bright = int.Parse(v, inv);
                else if (k == "boost") s.Boost = v != "0";
                else if (k == "fps") frameMs = 1000 / Math.Max(1, int.Parse(v, inv));
                else if (k == "colors")
                    foreach (var h in v.Split(','))
                        s.Cols.Add(new double[] { Convert.ToInt32(h.Substring(1, 2), 16), Convert.ToInt32(h.Substring(3, 2), 16), Convert.ToInt32(h.Substring(5, 2), 16) });
            }
            catch { return null; }
        }
        return ok && s.Cols.Count > 0 ? s : null;
    }

    public static double RotateSec = 90;
    public static string Run(List<AzScene> scenes, int fps, string stopFile, string stateFile)
    {
        var pool = new List<int>();
        for (int i = 0; i < scenes.Count; i++) if (scenes[i].Match.Length == 0) pool.Add(i);
        if (pool.Count == 0) pool.Add(0);
        AzHid d = TryOpen();
        byte[] a = new byte[AzFx.N * 3], b = new byte[AzFx.N * 3], o = new byte[AzFx.N * 3];
        var sw = Stopwatch.StartNew();
        int cur = 0, prev = 0; double fadeStart = -10; double nextCheck = 0; long frames = 0; int fails = 0, reconnects = 0;
        int frameMs = 1000 / Math.Max(1, fps); string lastFg = null;
        double flashAt = -100; int flashes = 0;
        string dir = stopFile == null ? null : Path.GetDirectoryName(stopFile);
        string trigger = dir == null ? null : Path.Combine(dir, "flash.trigger");
        string switchFile = dir != null && scenes.Count == 1 && scenes[0].Match.Length == 0 && scenes[0].StaticRgb == null ? Path.Combine(dir, "switch.txt") : null;
        string liveFile = switchFile == null ? null : Path.Combine(dir, "anim.live"); double nextSwitch = 0;
        try
        {
            if (switchFile != null)
            {
                try { File.Delete(switchFile); File.WriteAllText(liveFile, Process.GetCurrentProcess().Id.ToString()); } catch { }
            }
            while (true)
            {
                double now = sw.Elapsed.TotalSeconds;
                if (now >= nextCheck)
                {
                    nextCheck = now + 0.5;
                    string fg = AzWin.ForegroundProcess();
                    int want = -1;
                    for (int i = 0; i < scenes.Count && want < 0; i++)
                        foreach (var m in scenes[i].Match)
                            if (m.Length > 0 && fg.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) { want = i; break; }
                    if (want < 0) want = pool[(int)(now / RotateSec) % pool.Count];
                    if (fg.Length > 0 && want != cur) { prev = cur; cur = want; fadeStart = now; }
                    if (stateFile != null && (fg != lastFg || frames % 600 == 0 || now - flashAt < 0.6))
                    {
                        lastFg = fg;
                        try { File.WriteAllText(stateFile, scenes[cur].Name + "|" + fg + "|" + DateTime.Now.ToString("s") + "|" + (d != null ? "connected" : "waiting") + "|reconnects=" + reconnects + "|flashes=" + flashes); } catch { }
                    }
                    if (stopFile != null && File.Exists(stopFile)) break;
                    if (trigger != null && File.Exists(trigger)) { try { File.Delete(trigger); } catch { } flashReq = true; }
                }
                if (switchFile != null && now >= nextSwitch)
                {
                    nextSwitch = now + 0.05;
                    var next = File.Exists(switchFile) ? ReadSwitch(switchFile, ref frameMs) : null;
                    if (next != null)
                    {
                        var old = scenes[cur];
                        scenes.Clear(); scenes.Add(next); scenes.Add(old);
                        pool.Clear(); pool.Add(0); cur = 0; prev = 1; fadeStart = now - 0.3; lastFg = null; nextCheck = now;
                        try { File.WriteAllText(Path.Combine(dir, "anim.current"), next.Name, System.Text.Encoding.UTF8); } catch { }
                    }
                }
                if (flashReq) { flashReq = false; flashAt = now; flashes++; }
                if (d == null)
                {
                    Thread.Sleep(2000);
                    d = TryOpen(); if (d != null) reconnects++;
                    continue;
                }
                Frame(scenes[cur], now, a);
                double f = (now - fadeStart) / 0.8;
                if (f < 1)
                {
                    Frame(scenes[prev], now, b);
                    double e = f * f * (3 - 2 * f);
                    for (int i = 0; i < o.Length; i++) o[i] = (byte)(b[i] + (a[i] - b[i]) * e);
                }
                else Buffer.BlockCopy(a, 0, o, 0, o.Length);
                Overlay(now - flashAt, o);
                bool ok;
                try { ok = AzFx.SendFrame(d, o); } catch { ok = false; }
                if (!ok)
                {
                    fails++;
                    if (fails >= 5) { try { d.Dispose(); } catch { } d = null; fails = 0; }
                    Thread.Sleep(100);
                    continue;
                }
                fails = 0; frames++;
                int wait = frameMs - (int)(sw.ElapsedMilliseconds % frameMs);
                Thread.Sleep(Math.Max(1, wait));
            }
        }
        finally
        {
            if (d != null) d.Dispose();
            if (liveFile != null) try { File.Delete(liveFile); } catch { }
        }
        return string.Format("frames={0} secs={1:F1} reconnects={2} flashes={3}", frames, sw.Elapsed.TotalSeconds, reconnects, flashes);
    }

    static void Frame(AzScene s, double now, byte[] rgb)
    {
        if (s.StaticRgb != null) Buffer.BlockCopy(s.StaticRgb, 0, rgb, 0, rgb.Length);
        else { AzFx.Render(s.Effect, now * s.Speed, s.Cols, rgb, null); if (s.Boost) AzFx.Boost(rgb); }
        if (s.Bright < 100) for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)(rgb[i] * s.Bright / 100);
    }
}

// Watches Windows toast pop-ups via UI Automation; flashes when a toast mentions Claude.
// Only a hit counter is kept; toast text is never stored or logged.
public static class AzToast
{
    public static string Match = "Claude";
    public static volatile int Hits;
    public static string Status = "off";
    static bool started;
    public static void Start()
    {
        if (started) return; started = true;
        var th = new Thread(() =>
        {
            try
            {
                Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement, TreeScope.Subtree, OnOpen);
                Status = "on";
            }
            catch (Exception e) { Status = "error:" + e.GetType().Name; }
        });
        th.IsBackground = true; th.SetApartmentState(ApartmentState.MTA); th.Start();
    }
    static void OnOpen(object sender, AutomationEventArgs e)
    {
        try
        {
            var el = sender as AutomationElement; if (el == null) return;
            string cls = el.Current.ClassName ?? "", name = el.Current.Name ?? "";
            bool toast = cls.IndexOf("CoreWindow", StringComparison.OrdinalIgnoreCase) >= 0
                      || name.IndexOf("otification", StringComparison.OrdinalIgnoreCase) >= 0
                      || name.IndexOf("通知") >= 0;
            if (!toast) return;
            var sb = new StringBuilder(name);
            foreach (AutomationElement c in el.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                try { sb.Append(' ').Append(c.Current.Name); } catch { }
            }
            if (sb.ToString().IndexOf(Match, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Hits++; Status = "on hits=" + Hits;
                AzDirector.RequestFlash();
            }
        }
        catch { }
    }
}

// Custom OLED animation upload (protocol as used by ASUS Gear Link CustomAnimation_RGB):
//   61 01 00 00 <total packets u32>        begin
//   61 02 <remaining index u32> <58 bytes> data, index counts down to 0; device acks every 20 packets
//   61 03                                  show the custom animation
public static class AzOled
{
    const int Chunk = 58;
    public const int W = 184, H = 97;

    // Encode any image / animated GIF into the screen format: cover-crop to 184x97, rotate 90 deg clockwise, RGB565 LE.
    // Header: still image 01 00 E8 03; animation [frames u16][delay ms u16 each] (0 -> 62 ms, as ASUS does)
    public static string Encode(string imagePath, string outPath, int maxFrames)
    {
        using (var img = System.Drawing.Image.FromFile(imagePath))
        {
            var dim = new System.Drawing.Imaging.FrameDimension(img.FrameDimensionsList[0]);
            int frames = 1;
            try { frames = img.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time); } catch { frames = 1; }
            if (frames < 1) frames = 1;
            int[] delays = new int[frames];
            try
            {
                var pi = img.GetPropertyItem(0x5100);
                for (int i = 0; i < frames; i++) delays[i] = BitConverter.ToInt32(pi.Value, i * 4) * 10;
            }
            catch { for (int i = 0; i < frames; i++) delays[i] = 100; }
            int step = 1;
            if (maxFrames > 0 && frames > maxFrames) step = (frames + maxFrames - 1) / maxFrames;   // drop frames evenly, merge their time
            var outFrames = new List<byte[]>(); var outDelays = new List<int>();
            for (int i = 0; i < frames; i += step)
            {
                if (frames > 1) img.SelectActiveFrame(System.Drawing.Imaging.FrameDimension.Time, i);
                int d = 0; for (int j = i; j < Math.Min(frames, i + step); j++) d += delays[j] <= 0 ? 100 : delays[j];
                outDelays.Add(Math.Min(65535, d));
                using (var bmp = new System.Drawing.Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.Clear(System.Drawing.Color.Black);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        double sc = Math.Max((double)W / img.Width, (double)H / img.Height);
                        int dw = (int)Math.Ceiling(img.Width * sc), dh = (int)Math.Ceiling(img.Height * sc);
                        g.DrawImage(img, (W - dw) / 2, (H - dh) / 2, dw, dh);
                    }
                    bmp.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipNone);
                    var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
                    var bd = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    byte[] raw = new byte[bd.Stride * bmp.Height];
                    Marshal.Copy(bd.Scan0, raw, 0, raw.Length);
                    bmp.UnlockBits(bd);
                    byte[] px = new byte[bmp.Width * bmp.Height * 2];
                    int o = 0;
                    for (int y = 0; y < bmp.Height; y++)
                        for (int x = 0; x < bmp.Width; x++)
                        {
                            int p = y * bd.Stride + x * 3;            // BGR
                            int b = raw[p], gg = raw[p + 1], r = raw[p + 2];
                            int v = ((r >> 3) << 11) | ((gg >> 2) << 5) | (b >> 3);
                            px[o++] = (byte)v; px[o++] = (byte)(v >> 8);
                        }
                    outFrames.Add(px);
                }
            }
            using (var fs = new FileStream(outPath, FileMode.Create))
            {
                if (outFrames.Count == 1) fs.Write(new byte[] { 1, 0, 0xE8, 3 }, 0, 4);
                else
                {
                    fs.WriteByte((byte)outFrames.Count); fs.WriteByte((byte)(outFrames.Count >> 8));
                    foreach (int d in outDelays) { int dd = d == 0 ? 62 : d; fs.WriteByte((byte)dd); fs.WriteByte((byte)(dd >> 8)); }
                }
                foreach (var f in outFrames) fs.Write(f, 0, f.Length);
            }
            return string.Format("{0} frame(s) from {1}, {2:N0} bytes", outFrames.Count, frames, new FileInfo(outPath).Length);
        }
    }
    static byte[] WaitAck(AzHid d, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            byte[] r = d.ReadOne(Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds));
            if (r == null) return null;
            if (r.Length > 8 && r[1] == 0x61) return r;
        }
        return null;
    }
    public static string Upload(string path, bool show)
    {
        byte[] data = File.ReadAllBytes(path);
        int n = (data.Length + Chunk - 1) / Chunk;
        var log = new StringBuilder();
        using (var d = AzFx.Open())
        {
            d.TimeoutMs = 1500; d.Drain();
            byte[] begin = { 0, 0x61, 0x01, 0, 0, (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24) };
            d.WriteRaw(begin);
            byte[] r = WaitAck(d, 1500);
            log.AppendLine("begin n=" + n + " ack=" + AzHid.ToHex(r, 12));
            if (r == null) return log.Append("FAILED: no ack for begin").ToString();
            var sw = Stopwatch.StartNew();
            int resends = 0;
            for (int i = 0; i < n; i++)
            {
                if (i > 0 && i % 20 == 0)
                {
                    r = WaitAck(d, 2000);
                    if (r == null) return log.Append("FAILED: no ack at packet " + i).ToString();
                    if (r[7] == 0xFF && r[8] == 0xAA)
                    {
                        int idx = r[3] | (r[4] << 8) | (r[5] << 16) | (r[6] << 24);  // device wants this remaining-index next
                        int resume = n - 1 - idx;
                        log.AppendLine("device asked resend from remaining=" + idx + " (packet " + resume + ")");
                        if (++resends > 20) return log.Append("FAILED: too many resends").ToString();
                        i = resume;
                    }
                    else if (r[7] != 0 || r[8] != 0) return log.Append("FAILED: bad ack " + AzHid.ToHex(r, 12)).ToString();
                }
                int rem = n - 1 - i;
                byte[] p = new byte[7 + Chunk];
                p[1] = 0x61; p[2] = 0x02; p[3] = (byte)rem; p[4] = (byte)(rem >> 8); p[5] = (byte)(rem >> 16); p[6] = (byte)(rem >> 24);
                Array.Copy(data, i * Chunk, p, 7, Math.Min(Chunk, data.Length - i * Chunk));
                d.WriteRaw(p);
            }
            r = WaitAck(d, 3000);
            log.AppendLine(string.Format("sent {0} packets in {1:F1}s, final ack={2}", n, sw.Elapsed.TotalSeconds, AzHid.ToHex(r, 12)));
            if (show)
            {
                d.WriteRaw(new byte[] { 0, 0x61, 0x03, 0, 0 });
                log.AppendLine("show ack=" + AzHid.ToHex(WaitAck(d, 1500), 12));
            }
        }
        return log.ToString();
    }
}

// Typing intensity for reactive effects. A background thread polls key states every 8 ms and counts key presses
// (rising edges) system-wide. Only press timestamps are kept, never which key was pressed. Mouse buttons are ignored.
public static class AzKeyRate
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    public static double ForceLevel = -1;          // test hook: >= 0 overrides the measured level
    static Thread th;
    static readonly object gate = new object();
    static readonly Queue<long> presses = new Queue<long>();
    static readonly Stopwatch sw = Stopwatch.StartNew();
    static long heldSince = -1;                    // press time of the oldest key still held down (modifiers excluded), -1 if none
    public const int HoldMs = 400;                 // a key held this long (auto-repeat territory) counts as full speed
    // virtual key -> key index on this ANSI board (-1 = not on it). Only the index goes to the effects; nothing is stored.
    static readonly int[] Vk = { 0x1B,0x70,0x71,0x72,0x73,0x74,0x75,0x76,0x77,0x78,0x79,0x7A,0x7B,
        0xC0,0x31,0x32,0x33,0x34,0x35,0x36,0x37,0x38,0x39,0x30,0xBD,0xBB,0x08,0x2D,
        0x09,0x51,0x57,0x45,0x52,0x54,0x59,0x55,0x49,0x4F,0x50,0xDB,0xDD,0xDC,0x2E,
        0x14,0x41,0x53,0x44,0x46,0x47,0x48,0x4A,0x4B,0x4C,0xBA,0xDE,0x0D,0x21,
        0xA0,0x5A,0x58,0x43,0x56,0x42,0x4E,0x4D,0xBC,0xBE,0xBF,0xA1,0x26,0x22,
        0xA2,0x5B,0xA4,0x20,0xA5,0,0xA3,0x25,0x28,0x27 };
    static int KeyOf(int vk) { return Array.IndexOf(Vk, vk); }
    static void Start()
    {
        if (th != null) return;
        th = new Thread(Loop); th.IsBackground = true; th.Name = "AzKeyRate"; th.Start();
    }
    static void Loop()
    {
        bool[] prev = new bool[256];
        long[] since = new long[256];
        while (true)
        {
            long now = sw.ElapsedMilliseconds, oldest = -1;
            for (int vk = 8; vk < 255; vk++)
            {
                if (vk == 0x10 || vk == 0x11 || vk == 0x12) continue;          // generic Shift/Ctrl/Alt duplicate the L/R codes
                bool down;
                try { down = (GetAsyncKeyState(vk) & 0x8000) != 0; } catch { return; }
                if (down && !prev[vk]) { since[vk] = now; lock (gate) { presses.Enqueue(now); } AzFx.Hit(KeyOf(vk)); }
                prev[vk] = down;
                bool modifier = (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C || vk == 0x14;   // Shift/Ctrl/Alt/Win/Caps
                if (down && !modifier && (oldest < 0 || since[vk] < oldest)) oldest = since[vk];
            }
            Interlocked.Exchange(ref heldSince, oldest);
            Thread.Sleep(8);
        }
    }
    // presses per second over the last 1.5 s
    public static double Rate()
    {
        Start();
        long now = sw.ElapsedMilliseconds;
        lock (gate)
        {
            while (presses.Count > 0 && presses.Peek() < now - 1500) presses.Dequeue();
            return presses.Count / 1.5;
        }
    }
    // 0 = no input in the last 1.5 s, 1 = typing, 2 = heavy typing (>= ~4.7 presses/s, roughly 55+ wpm) or a key held >= 0.4 s
    public static double Level()
    {
        if (ForceLevel >= 0) return ForceLevel;
        double r = Rate();
        long h = Interlocked.Read(ref heldSince);
        if (h >= 0 && sw.ElapsedMilliseconds - h >= HoldMs) return 2;        // holding Delete/Backspace/arrows = full speed
        if (r <= 0) return 0;
        return r >= 4.7 ? 2 : 1;
    }
}
