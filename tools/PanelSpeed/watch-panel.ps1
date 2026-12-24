# Watches the open Parent panel from outside and times each click on its menu. Keeps numbers only, never a picture.
param([string]$Name = 'FocusGuard.Tray', [int]$Wait = 1800, [int]$For = 90, [string]$Out = "$env:TEMP\panel-times.txt")
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class Watch {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] public struct Info { public int Size, W, H; public short Planes, Bits; public int Comp, Img, Xp, Yp, Used, Imp; }
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder t, int n);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool GetCursorPos(out P p);
  [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
  [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr d);
  [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr d, ref Info i, uint u, out IntPtr bits, IntPtr s, uint o);
  [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr d, IntPtr o);
  [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint op);
  static IntPtr Find(string name) {
    IntPtr found = IntPtr.Zero; var ids = new HashSet<int>();
    foreach (var p in Process.GetProcessesByName(name)) ids.Add(p.Id);
    EnumWindows(delegate(IntPtr h, IntPtr l) {
      int id; GetWindowThreadProcessId(h, out id);
      if (!ids.Contains(id) || !IsWindowVisible(h)) return true;
      var t = new StringBuilder(200); GetWindowTextW(h, t, 200);
      if (t.ToString().StartsWith("FocusGuard") && t.ToString().EndsWith("Parent")) { found = h; return false; }
      return true; }, IntPtr.Zero);
    return found; }
  class Click { public double At, First = -1, Last = -1, Cpu, Cpu0, All, All0; public int Y; public List<string> Steps = new List<string>(); }
  static double AllCpu() { double s = 0; foreach (var p in Process.GetProcesses()) { try { s += p.TotalProcessorTime.TotalMilliseconds; } catch { } } return s; }
  public static string Run(string name, int wait, int length) {
    SetProcessDPIAware();
    var o = new StringBuilder(); var c = Stopwatch.StartNew(); IntPtr h;
    while ((h = Find(name)) == IntPtr.Zero) { if (c.Elapsed.TotalSeconds > wait) return "the panel was not opened"; Thread.Sleep(300); }
    int pid; GetWindowThreadProcessId(h, out pid); var proc = Process.GetProcessById(pid);
    R r; GetWindowRect(h, out r); int w = r.Rt - r.L, ht = r.B - r.T, menu = 205;
    o.AppendLine("window " + w + "x" + ht);
    IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bits; var info = new Info(); info.Size = 40; info.W = w; info.H = -ht; info.Planes = 1; info.Bits = 32;
    SelectObject(dc, CreateDIBSection(screen, ref info, 0, out bits, IntPtr.Zero, 0));
    int[] a = new int[w * ht], b = new int[w * ht];
    var blocks = new List<double[]>(); bool stop = false; c.Restart();
    var probe = new Thread(delegate() { while (!stop) { double t = c.Elapsed.TotalMilliseconds; IntPtr x; SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 0, 20000, out x); double d = c.Elapsed.TotalMilliseconds - t; if (d > 40) lock (blocks) blocks.Add(new double[] { t, d }); Thread.Sleep(5); } }); probe.IsBackground = true; probe.Start();
    var clicks = new List<Click>(); Click now = null; bool down = false, have = false; int frames = 0; double slowest = 0;
    while (c.Elapsed.TotalSeconds < length && IsWindowVisible(h)) {
      double t = c.Elapsed.TotalMilliseconds; R q; GetWindowRect(h, out q);
      if (q.Rt - q.L != w || q.B - q.T != ht) { have = false; Thread.Sleep(50); continue; } // resized: wait for it to be put back
      bool d = (GetAsyncKeyState(1) & 0x8000) != 0; P m; GetCursorPos(out m);
      if (d && !down && m.X >= q.L && m.X < q.L + menu && m.Y >= q.T && m.Y < q.B) { proc.Refresh(); if (now != null) now.Cpu = proc.TotalProcessorTime.TotalMilliseconds - now.Cpu0; now = new Click(); now.At = t; now.Y = m.Y - q.T; now.Cpu0 = proc.TotalProcessorTime.TotalMilliseconds; clicks.Add(now); }
      down = d;
      BitBlt(dc, 0, 0, w, ht, screen, q.L, q.T, 0x00CC0020); Marshal.Copy(bits, a, 0, a.Length);
      if (have) { int n = 0, of = 0; for (int y = 40; y < ht - 4; y += 2) for (int x = menu; x < w - 4; x += 2) { of++; if (a[y * w + x] != b[y * w + x]) n++; }
        double pct = 100.0 * n / of; if (pct > 0.05 && now != null) { double s = c.Elapsed.TotalMilliseconds - now.At; if (now.First < 0) now.First = s; if (pct > 0.3) now.Last = s; if (now.Steps.Count < 14) now.Steps.Add((int)s + "ms:" + pct.ToString("0.0") + "%"); } }
      var z = a; a = b; b = z; have = true; frames++; double took = c.Elapsed.TotalMilliseconds - t; if (took > slowest) slowest = took; if (took < 15) Thread.Sleep((int)(15 - took)); }
    stop = true; proc.Refresh(); if (now != null) try { now.Cpu = proc.TotalProcessorTime.TotalMilliseconds - now.Cpu0; } catch { }
    o.AppendLine("looks " + frames + " in " + (int)c.Elapsed.TotalSeconds + " s, slowest look " + (int)slowest + " ms");
    for (int i = 0; i < clicks.Count; i++) { var k = clicks[i]; double end = i + 1 < clicks.Count ? clicks[i + 1].At : c.Elapsed.TotalMilliseconds; string held = ""; lock (blocks) foreach (var x in blocks) if (x[0] + x[1] > k.At && x[0] < end) held += (int)(x[0] - k.At) + "+" + (int)x[1] + " ";
      o.AppendLine("click " + (i + 1) + " at height " + k.Y + ", next after " + (int)(end - k.At) + " ms: first change " + (int)k.First + " ms, last big change " + (int)k.Last + " ms, tray processor " + (int)k.Cpu + " ms, held up [" + held.Trim() + "], steps " + string.Join(" ", k.Steps.ToArray())); }
    return o.ToString(); } }
'@
[Watch]::Run($Name, $Wait, $For) | Tee-Object -FilePath $Out
