// CleanWinBar - Windows 10
//  1) centraliza botao Iniciar + icones da barra de tarefas em TODOS os monitores
//  2) faz o menu Iniciar abrir centralizado no monitor onde foi aberto
// Codigo original (sem relacao com o Start11). Nao instala nada e nao injeta DLL no Explorer.
// Unica alteracao persistente (opcional): o tema claro do sistema para deixar Iniciar/relogio pretos;
// o valor original e guardado e restaurado ao sair.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Automation;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;


// UI Automation com referencia direta (compilado com UIAutomationClient/UIAutomationTypes/WindowsBase)
static class Uia
{
    public static string Error = "";
    public static bool Failed { get { return false; } }
    public static string Describe() { return "direto (compilado com UIAutomationClient)"; }

    public static object FromHandle(IntPtr h) { return AutomationElement.FromHandle(h); }

    public static List<object> Children(object el)
    {
        var l = new List<object>();
        if (el == null) return l;
        foreach (AutomationElement c in ((AutomationElement)el).FindAll(TreeScope.Children, Condition.TrueCondition)) l.Add(c);
        return l;
    }

    public static IDisposable Cache()
    {
        var cr = new CacheRequest();
        cr.Add(AutomationElement.BoundingRectangleProperty);
        cr.Add(AutomationElement.IsOffscreenProperty);
        cr.Add(AutomationElement.NameProperty);
        return cr.Activate();
    }

    public static void Rect(object el, bool cached, out double l, out double t, out double r, out double b, out bool empty)
    {
        var e = (AutomationElement)el;
        var rc = cached ? e.Cached.BoundingRectangle : e.Current.BoundingRectangle;
        l = rc.Left; t = rc.Top; r = rc.Right; b = rc.Bottom; empty = rc.IsEmpty;
    }

    public static bool Offscreen(object el) { return ((AutomationElement)el).Cached.IsOffscreen; }
}

static class Program
{
    // ---------- Win32 ----------
    delegate bool EnumProc(IntPtr h, IntPtr lp);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint tid, uint time);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rc, IntPtr rgn, uint flags);
    [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref WCAD data);
    [DllImport("user32.dll")] static extern int GetWindowCompositionAttribute(IntPtr h, ref WCAD data);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out RECT r);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int hgt);
    [StructLayout(LayoutKind.Sequential)] struct ACCENTPOLICY { public int State, Flags; public uint Color; public int Anim; }
    [StructLayout(LayoutKind.Sequential)] struct WCAD { public int Attr; public IntPtr Data; public int Size; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr w, string l, uint flags, uint timeout, out UIntPtr res);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);

    const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOCOPYBITS = 0x100;
    const uint RDW_INVALIDATE = 0x1, RDW_ALLCHILDREN = 0x80;

    // ---------- estado ----------
    static volatile bool running = true;
    static volatile bool centerBars = true;
    static volatile bool centerStart = true;
    static volatile bool recording = false;
    static int evCount = 0;
    static readonly List<string> evlog = new List<string>();
    static readonly HashSet<string> evseen = new HashSet<string>();
    static volatile bool genericMode = true;            // acha o menu pela posicao (canto da tela), qualquer programa
    static volatile bool clearBar = true;               // barra de tarefas 100% transparente (so os icones)
    static volatile bool blackIcons = true;             // Iniciar/relogio pretos (tema claro do sistema)
    static int burstUntilTick;                          // apos eventos do menu Iniciar, reaplica a transparencia rapidamente por uns segundos
    static volatile bool floatGap = true;               // menu "flutuante": pequeno vao entre o menu e a barra de tarefas
    const int FLOAT_GAP = 12;                           // tamanho do vao (px)
    static volatile bool roundStart = true;             // cantos arredondados no menu Iniciar
    const int CORNER = 8;                               // raio dos cantos (px)
    static readonly object gate = new object();
    static readonly Dictionary<IntPtr, POINT> wants = new Dictionary<IntPtr, POINT>();   // onde cada peca da barra deve ficar (re-aplicado rapido)
    class Pin
    {
        public Rectangle B, WA;
        public bool Shift;                 // janela do tamanho da tela: desloca a janela inteira para centralizar o conteudo
        public DateTime Seen = DateTime.Now;
        public bool Measured, Measuring, WasHidden;
        public string Key;                 // identifica o monitor (cada tela tem a sua medida)
        public int RelL, RelT, CW, CH;     // retangulo do menu DENTRO da janela
        public string RegionKey;           // regiao arredondada ja aplicada (null = nenhuma)
        public int RegionFails, LastRegionTick;
    }
    static readonly HashSet<IntPtr> regioned = new HashSet<IntPtr>();   // janelas com regiao arredondada (para limpar ao sair)
    static readonly Dictionary<string, int[]> mcache = new Dictionary<string, int[]>();   // medida do menu por monitor
    static string MonKey(Rectangle b) { return b.Left + "," + b.Top + "," + b.Width + "," + b.Height; }

    static void SaveMon(string key, int[] v)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(OURKEY + @"\Menu\" + key))
            {
                k.SetValue("RelL", v[0], RegistryValueKind.DWord); k.SetValue("RelT", v[1], RegistryValueKind.DWord);
                k.SetValue("CW", v[2], RegistryValueKind.DWord); k.SetValue("CH", v[3], RegistryValueKind.DWord);
            }
        }
        catch { }
    }

    static void LoadMon()
    {
        try
        {
            using (var m = Registry.CurrentUser.OpenSubKey(OURKEY + @"\Menu"))
            {
                if (m == null) return;
                foreach (string name in m.GetSubKeyNames())
                    using (var k = m.OpenSubKey(name))
                    {
                        if (k == null) continue;
                        var v = new int[] { (int)k.GetValue("RelL", 0), (int)k.GetValue("RelT", 0), (int)k.GetValue("CW", 0), (int)k.GetValue("CH", 0) };
                        if (v[2] < 200 || v[3] < 200) continue;
                        lock (gate)
                        {
                            mcache[name] = v;
                            cacheRelL = v[0]; cacheRelT = v[1]; cacheCW = v[2]; cacheCH = v[3]; cacheValid = true;
                        }
                    }
            }
        }
        catch { }
    }

    static bool cacheValid;                // ultima medicao do menu (reaproveitada nas proximas aberturas)
    static int cacheRelL, cacheRelT, cacheCW, cacheCH;
    static readonly Dictionary<IntPtr, Pin> pins = new Dictionary<IntPtr, Pin>();   // menus que estamos "segurando" no centro
    static readonly HashSet<IntPtr> adopted = new HashSet<IntPtr>();
    static readonly int ownPid = Process.GetCurrentProcess().Id;
    static WinEventProc hookProc;                       // mantem o delegate vivo
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CleanWinBar_diagnostico.txt");

    static readonly Dictionary<uint, int> pidCache = new Dictionary<uint, int>();
    static DateTime pidCacheStamp = DateTime.Now;

    // ---------- helpers ----------
    static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    static IntPtr FindDescendant(IntPtr root, string cls)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(root, delegate (IntPtr h, IntPtr lp)
        {
            if (ClassOf(h) == cls) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static List<IntPtr> DirectChildren(IntPtr p)
    {
        var l = new List<IntPtr>();
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(p, h, null, null)) != IntPtr.Zero) l.Add(h);
        return l;
    }

    static List<IntPtr> AllTaskbars()
    {
        var l = new List<IntPtr>();
        IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        if (h != IntPtr.Zero) l.Add(h);
        h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) l.Add(h);
        return l;
    }

    static IntPtr TopChildContaining(IntPtr tray, IntPtr d)
    {
        IntPtr c = d;
        while (c != IntPtr.Zero)
        {
            IntPtr p = GetParent(c);
            if (p == tray) return c;
            c = p;
        }
        return IntPtr.Zero;
    }

    static POINT RelPos(IntPtr child)
    {
        RECT r; GetWindowRect(child, out r);
        var p = new POINT { X = r.L, Y = r.T };
        ScreenToClient(GetParent(child), ref p);
        return p;
    }

    static void SetRel(IntPtr child, int x, int y)
    {
        // NOCOPYBITS: nao copia pixels antigos para a nova posicao (evita restos/artefatos visuais)
        SetWindowPos(child, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOCOPYBITS);
        RedrawWindow(child, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);
        IntPtr p = GetParent(child);
        if (p != IntPtr.Zero) RedrawWindow(p, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE);
    }

    // ---------- barra de tarefas ----------
    // center=true: centraliza; center=false: devolve ao layout normal (Iniciar a esquerda, icones logo apos)
    // Nao guarda nenhuma "posicao original": calcula tudo a partir do estado atual, entao e seguro
    // mesmo que outro programa (Start11, TaskbarX...) tenha mexido na barra antes.
    const int GAP = 3;                                     // espaco normal entre o Iniciar e os icones
    static void LayoutOne(IntPtr tray, bool center)
    {
        RECT tr; GetWindowRect(tray, out tr);
        int tw = tr.R - tr.L, th = tr.B - tr.T;
        if (tw <= 0 || th > tw) return;                   // ignora barra vertical

        IntPtr list = FindDescendant(tray, "MSTaskListWClass");
        if (list == IntPtr.Zero) return;
        IntPtr top = TopChildContaining(tray, list);
        if (top == IntPtr.Zero) return;

        RECT topR; GetWindowRect(top, out topR);
        double rightLimit = topR.R;
        IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify != IntPtr.Zero)
        {
            RECT nr; GetWindowRect(notify, out nr);
            if (nr.L > topR.L && nr.L < rightLimit) rightLimit = nr.L;
        }
        POINT origin = new POINT(); ClientToScreen(tray, ref origin);

        // grupo da esquerda (Iniciar, pesquisa, visao de tarefas), da esquerda para a direita
        var cl = new List<IntPtr>();
        var widths = new Dictionary<IntPtr, int>();
        var lefts = new Dictionary<IntPtr, int>();
        foreach (IntPtr c in DirectChildren(tray))
        {
            if (c == top || c == notify || !IsWindowVisible(c)) continue;
            RECT cr; GetWindowRect(c, out cr);
            int cw = cr.R - cr.L;
            if (cw <= 0 || cw > tw / 3 || cr.R > rightLimit + 2) continue;
            cl.Add(c); widths[c] = cw; lefts[c] = cr.L;
        }
        cl.Sort(delegate (IntPtr p, IntPtr q) { return lefts[p].CompareTo(lefts[q]); });
        int clusterW = 0;
        foreach (IntPtr c in cl) clusterW += widths[c];

        double x0;
        double iconsW = 0, pad = 3;
        bool hasIcons = false;
        RECT lr; GetWindowRect(list, out lr);

        if (center)
        {
            double minL = double.MaxValue, maxR = double.MinValue;
            foreach (object e in Uia.Children(Uia.FromHandle(list)))
            {
                double bl, bt, br, bb; bool empty;
                Uia.Rect(e, false, out bl, out bt, out br, out bb, out empty);
                if (empty || br - bl <= 0) continue;
                if (bl < minL) minL = bl;
                if (br > maxR) maxR = br;
            }
            hasIcons = minL != double.MaxValue;
            if (!hasIcons && Uia.Failed) return;                       // sem UI Automation nao da para centralizar: nao mexe na barra
            if (hasIcons)
            {
                iconsW = maxR - minL;
                pad = minL - lr.L;
                if (pad < 0 || pad > 20) pad = 3;
            }
            double groupW = clusterW + (hasIcons ? GAP + iconsW : 0);
            if (groupW <= 0) return;
            x0 = tr.L + (tw - groupW) / 2.0;
            double minT = tr.L, maxT = rightLimit - groupW;
            if (maxT < minT) x0 = minT;                    // nao cabe: nao empurra nada
            else x0 = Math.Max(minT, Math.Min(maxT, x0));
        }
        else x0 = tr.L;

        // coloca o grupo da esquerda, um colado no outro
        double x = x0;
        foreach (IntPtr c in cl)
        {
            POINT cur = RelPos(c);
            int want = (int)Math.Round(x - origin.X);
            lock (gate) { if (center) wants[c] = new POINT { X = want, Y = cur.Y }; else wants.Remove(c); }
            if (Math.Abs(cur.X - want) > 1) SetRel(c, want, cur.Y);
            x += widths[c];
        }

        // coloca os icones logo depois
        POINT listNow = RelPos(list);
        if (center)
        {
            if (!hasIcons) return;
            double wantScreenLeft = x0 + clusterW + GAP - pad;
            POINT po = new POINT(); ClientToScreen(GetParent(list), ref po);
            int wantRel = (int)Math.Round(wantScreenLeft - po.X);
            lock (gate) { wants[list] = new POINT { X = wantRel, Y = listNow.Y }; }
            if (Math.Abs(listNow.X - wantRel) > 1) SetRel(list, wantRel, listNow.Y);
        }
        else
        {
            lock (gate) { wants.Remove(list); }
            if (Math.Abs(listNow.X) > 1) SetRel(list, 0, listNow.Y);
        }
    }

    static void RestoreAll()
    {
        lock (gate) { wants.Clear(); }
        ClearRegions();
        foreach (var t in AllTaskbars()) { try { MakeClear(t, false); } catch { } }
        foreach (var t in AllTaskbars()) { try { LayoutOne(t, false); } catch { } }
    }

    // ---------- menu Iniciar ----------
    static string ProcName(uint pid)
    {
        try { return Process.GetProcessById((int)pid).ProcessName; } catch { return ""; }
    }

    // 0 = nao e menu Iniciar; 1 = menu nativo do Windows; 2 = menu do Start11
    static int StartKind(IntPtr h)
    {
        if (GetAncestor(h, 2) != h) return 0;               // so janelas de nivel superior
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == 0) return 0;
        lock (gate)
        {
            if ((DateTime.Now - pidCacheStamp).TotalSeconds > 30) { pidCache.Clear(); pidCacheStamp = DateTime.Now; }
            int v;
            if (pidCache.TryGetValue(pid, out v)) return v;
            string n = ProcName(pid);
            v = n.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ? 1
              : n.StartsWith("Start11", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            pidCache[pid] = v;
            return v;
        }
    }

    static void EnsureStart(IntPtr h, int kind)
    {
        if (!IsWindowVisible(h)) return;
        int cloaked; DwmGetWindowAttribute(h, 14, out cloaked, 4);
        if (cloaked != 0) return;
        if (kind == 2 && (GetWindowLong(h, -16) & 0x00C00000) == 0x00C00000) return;   // janela com barra de titulo = configuracoes
        RECT r; GetWindowRect(h, out r);
        int w = r.R - r.L, hh = r.B - r.T;
        if (w < 250 || hh < 250) return;
        Screen scr = Screen.FromRectangle(new Rectangle(r.L, r.T, w, hh));
        Rectangle b = scr.Bounds, wa = scr.WorkingArea;
        if (r.L < b.Left - 50 || r.T < b.Top - 50) return;  // estacionada fora da tela
        bool full = kind == 1 && w >= b.Width * 0.8 && hh >= wa.Height * 0.8;      // janela do tamanho da tela
        AddPin(h, b, wa, full);
        if (full) return;                                   // o PinLoop mede e desloca a janela
        int x = b.Left + (b.Width - w) / 2;
        int y = floatGap ? r.T - FLOAT_GAP : r.T;
        if (Math.Abs(x - r.L) < 2 && Math.Abs(y - r.T) < 2) return;
        SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // Modo generico: janela grande, sem barra de titulo, que acabou de aparecer colada no canto
    // inferior esquerdo de um monitor (onde o Windows/Start11/EP abrem o menu Iniciar).
    static void EnsureGeneric(IntPtr h, bool fromShow)
    {
        if (GetAncestor(h, 2) != h || !IsWindowVisible(h)) return;
        lock (gate) { if (!fromShow && !adopted.Contains(h)) return; }
        int cloaked; DwmGetWindowAttribute(h, 14, out cloaked, 4);
        if (cloaked != 0) return;
        int style = GetWindowLong(h, -16);
        if ((style & 0x00C00000) == 0x00C00000 || (style & 0x40000000) != 0) return;   // barra de titulo / filha
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == ownPid) return;
        RECT r; GetWindowRect(h, out r);
        int w = r.R - r.L, hh = r.B - r.T;
        Screen scr = Screen.FromRectangle(new Rectangle(r.L, r.T, Math.Max(w, 1), Math.Max(hh, 1)));
        Rectangle b = scr.Bounds, wa = scr.WorkingArea;
        if (w < 300 || w > 760 || hh < 400 || hh > wa.Height) return;
        bool atCorner = r.L >= b.Left && r.L <= b.Left + 40 && r.B >= wa.Bottom - 40 && r.B <= wa.Bottom + 4;
        int x = b.Left + (b.Width - w) / 2;
        int y = r.T;
        bool already = Math.Abs(x - r.L) < 2 && Math.Abs(y - r.T) < 2;
        if (!atCorner && !already) return;
        if (already) return;
        lock (gate) { if (adopted.Count > 200) adopted.Clear(); adopted.Add(h); }
        AddPin(h, b, wa, false);
        SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // Iniciar/relogio/icones da bandeja ficam PRETOS no tema claro do Windows (tambem clareia o menu Iniciar).
    // O valor original e guardado em HKCU\\Software\\CleanWinBar e restaurado ao desligar/sair.
    const string PERS = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string OURKEY = @"Software\CleanWinBar";
    static void SetBlackIcons(bool on)
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(PERS, true))
            using (var mine = Registry.CurrentUser.CreateSubKey(OURKEY))
            {
                if (k == null) return;
                if (on)
                {
                    if (mine.GetValue("OrigSystemUsesLightTheme") == null)
                    {
                        object cur = k.GetValue("SystemUsesLightTheme");
                        mine.SetValue("OrigSystemUsesLightTheme", cur == null ? -1 : (int)cur, RegistryValueKind.DWord);
                    }
                    k.SetValue("SystemUsesLightTheme", 1, RegistryValueKind.DWord);
                }
                else
                {
                    object o = mine.GetValue("OrigSystemUsesLightTheme");
                    if (o == null) return;
                    int v = (int)o;
                    if (v < 0) k.DeleteValue("SystemUsesLightTheme", false);
                    else k.SetValue("SystemUsesLightTheme", v, RegistryValueKind.DWord);
                    mine.DeleteValue("OrigSystemUsesLightTheme", false);
                }
            }
            UIntPtr res;
            SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, UIntPtr.Zero, "ImmersiveColorSet", 2, 1000, out res);
        }
        catch { }
    }

    // Barra de tarefas transparente (mesmo recurso usado pelo TranslucentTB). on=false devolve o estilo normal.
    static void MakeClear(IntPtr hwnd, bool on)
    {
        var ap = new ACCENTPOLICY { State = on ? 2 : 0, Flags = 2, Color = 0x00000000, Anim = 0 };
        int size = Marshal.SizeOf(typeof(ACCENTPOLICY));
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(ap, p, false);
            var d = new WCAD { Attr = 19, Data = p, Size = size };
            SetWindowCompositionAttribute(hwnd, ref d);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    // le o estilo atual da barra para saber se o Explorer desfez a transparencia (evita reaplicar sem necessidade)
    static bool AccentIsClear(IntPtr hwnd, out bool known)
    {
        known = false;
        int size = Marshal.SizeOf(typeof(ACCENTPOLICY));
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
            var d = new WCAD { Attr = 19, Data = p, Size = size };
            if (GetWindowCompositionAttribute(hwnd, ref d) == 0) return false;
            known = true;
            var ap = (ACCENTPOLICY)Marshal.PtrToStructure(p, typeof(ACCENTPOLICY));
            return ap.State == 2 && ap.Color == 0;
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(p); }
    }

    static readonly Dictionary<IntPtr, DateTime> clearStamp = new Dictionary<IntPtr, DateTime>();

    static void EnsureClear(IntPtr t)
    {
        // a leitura do estado nao e confiavel (a barra ficava branca): reaplica sempre, no maximo a cada 250 ms
        DateTime last;
        if (clearStamp.TryGetValue(t, out last) && (DateTime.Now - last).TotalMilliseconds < 250) return;
        MakeClear(t, true);
        clearStamp[t] = DateTime.Now;
    }

    // manda redesenhar o botao Iniciar (corrige o icone que "some" ate passar o mouse)
    static void RedrawStartButtons(IntPtr tray)
    {
        IntPtr st = FindDescendant(tray, "Start");
        if (st != IntPtr.Zero) RedrawWindow(st, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);
    }

    // recorta a janela (do tamanho da tela) em um retangulo de cantos arredondados em volta do menu
    // Garante o recorte arredondado: confere no proprio Windows se a regiao ainda existe (ele pode remover ao fechar o menu)
    // e reaplica quando faltar. Chamado tambem com o menu fechado, para ja abrir arredondado.
    static void ApplyRegion(IntPtr h, Pin p, int relL, int relT, int cw, int ch)
    {
        if (!roundStart)
        {
            if (p.RegionKey != null) { SetWindowRgn(h, IntPtr.Zero, true); p.RegionKey = null; }
            return;
        }
        RECT box; int type = GetWindowRgnBox(h, out box);
        bool present = type >= 2 && Math.Abs(box.L - relL) <= 1 && Math.Abs(box.T - relT) <= 1 &&
                       Math.Abs(box.R - (relL + cw + 1)) <= 1 && Math.Abs(box.B - (relT + ch + 1)) <= 1;
        string key = relL + "," + relT + "," + cw + "," + ch;
        if (present) { p.RegionKey = key; return; }
        if (p.RegionFails >= 5) return;                                              // o Windows recusa: nao insiste
        if (Environment.TickCount - p.LastRegionTick < 80) return;                   // no maximo ~12 tentativas por segundo
        p.LastRegionTick = Environment.TickCount;

        IntPtr rgn = CreateRoundRectRgn(relL, relT, relL + cw + 1, relT + ch + 1, CORNER * 2, CORNER * 2);
        if (rgn == IntPtr.Zero) { p.RegionFails++; return; }
        bool ok = SetWindowRgn(h, rgn, true) != 0;                                   // se der certo, o sistema passa a ser dono da regiao
        if (!ok) { DeleteObject(rgn); p.RegionFails++; }
        else { p.RegionKey = key; lock (gate) { regioned.Add(h); } }
        if (recording)
        {
            RECT b2; int t2 = GetWindowRgnBox(h, out b2);
            lock (gate)
            {
                if (evlog.Count < 480)
                    evlog.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " REGIAO reaplicada (faltava: tipo anterior=" + type + "): " + (ok ? "aceita" : "RECUSADA") +
                              " tipo=" + t2 + " caixa=" + b2.L + "," + b2.T + "," + b2.R + "," + b2.B + " pedido=" + key);
            }
        }
    }

    static void ClearRegions()
    {
        List<IntPtr> l;
        lock (gate) { l = new List<IntPtr>(regioned); regioned.Clear(); }
        foreach (IntPtr h in l) { try { if (IsWindow(h)) SetWindowRgn(h, IntPtr.Zero, true); } catch { } }
    }

    static void AddPin(IntPtr h, Rectangle b, Rectangle wa, bool shift)
    {
        lock (gate)
        {
            if (pins.Count > 50) pins.Clear();
            if (!pins.ContainsKey(h)) pins[h] = new Pin { B = b, WA = wa, Shift = shift };
        }
    }

    // Mede onde o menu esta desenhado dentro da janela (UI Automation): uniao dos elementos menores que a janela
    static Rectangle? ContentRect(IntPtr h, RECT win, StringBuilder dump)
    {
        var sw = Stopwatch.StartNew();
        object root = Uia.FromHandle(h);
        if (root == null) return null;
        double L = double.MaxValue, T = double.MaxValue, R = double.MinValue, B = double.MinValue;
        int ww = win.R - win.L, wh = win.B - win.T, n = 0;
        using (Uia.Cache())
        {
            var level = new List<object> { root };
            for (int depth = 1; depth <= 5 && level.Count > 0 && n < 500 && sw.ElapsedMilliseconds < 500; depth++)
            {
                var next = new List<object>();
                foreach (object el in level)
                {
                    List<object> kids;
                    try { kids = Uia.Children(el); } catch { continue; }
                    foreach (object k in kids)
                    {
                        n++;
                        double bl, bt, br, bb; bool empty;
                        Uia.Rect(k, true, out bl, out bt, out br, out bb, out empty);
                        bool off = Uia.Offscreen(k);
                        double bw = br - bl, bh = bb - bt;
                        if (dump != null && n <= 120)
                            dump.AppendLine("    UIA nivel" + depth + " rect=" + (int)bl + "," + (int)bt + "," + (int)br + "," + (int)bb + " offscreen=" + off);
                        next.Add(k);
                        if (off || empty || bw < 20 || bh < 20) continue;
                        if (bw >= ww * 0.95 && bh >= wh * 0.95) continue;                 // conteiner de tela cheia
                        if (bl < win.L - 5 || br > win.R + 5 || bt < win.T - 5 || bb > win.B + 5) continue;
                        L = Math.Min(L, bl); T = Math.Min(T, bt); R = Math.Max(R, br); B = Math.Max(B, bb);
                    }
                }
                level = next;
            }
        }
        if (L == double.MaxValue) return null;
        return new Rectangle((int)L, (int)T, (int)(R - L), (int)(B - T));
    }

    static void MeasureShift(IntPtr h, Pin p, RECT r0, string key)
    {
        StringBuilder dump = recording ? new StringBuilder() : null;
        Rectangle? c = null;
        RECT r = r0;
        try { c = ContentRect(h, r0, dump); GetWindowRect(h, out r); } catch { }
        if (dump != null)
        {
            string head = DateTime.Now.ToString("HH:mm:ss.fff") + " MEDICAO monitor=" + key + " janela=" + r.L + "," + r.T + "," + r.R + "," + r.B +
                          " conteudo=" + (c.HasValue ? c.Value.Left + "," + c.Value.Top + "," + c.Value.Right + "," + c.Value.Bottom : "nao achado");
            lock (gate) { evlog.Add(head); evlog.Add(dump.ToString().TrimEnd()); }
        }
        if (c.HasValue && c.Value.Width >= 200 && c.Value.Height >= 200)
        {
            int[] nv = new int[] { c.Value.Left - r.L, c.Value.Top - r.T, c.Value.Width, c.Value.Height };
            bool save = false;
            lock (gate)
            {
                int[] old;
                bool changed = !mcache.TryGetValue(key, out old) || Math.Abs(nv[0] - old[0]) > 3 || Math.Abs(nv[1] - old[1]) > 3 ||
                               Math.Abs(nv[2] - old[2]) > 3 || Math.Abs(nv[3] - old[3]) > 3;
                if (changed) { mcache[key] = nv; save = true; old = nv; }
                p.RelL = old[0]; p.RelT = old[1]; p.CW = old[2]; p.CH = old[3];      // sem "tremer" por diferencas pequenas
                cacheRelL = old[0]; cacheRelT = old[1]; cacheCW = old[2]; cacheCH = old[3]; cacheValid = true;
            }
            if (save) SaveMon(key, nv);                                               // fica salvo no Windows (registro do usuario)
        }
        p.Measured = true;
    }

    // Enquanto o menu estiver aberto, devolve-o ao centro assim que alguem o mover (verifica ~100x por segundo)
    static int TargetY(Rectangle wa, int relT, int ch)
    {
        return wa.Bottom - (floatGap ? FLOAT_GAP : 0) - (relT + ch);        // base do menu: logo acima da barra (com vao)
    }

    // registra a janela do menu (do tamanho da tela) mesmo escondida, para posiciona-la ANTES de aparecer
    static void RegisterStartHost(IntPtr h)
    {
        lock (gate) { if (pins.ContainsKey(h)) return; }
        RECT r; GetWindowRect(h, out r);
        int w = r.R - r.L, hh = r.B - r.T;
        Screen sc = Screen.FromPoint(new Point(r.L + 10, r.T + 30));
        Rectangle b = sc.Bounds, wa = sc.WorkingArea;
        if (w < b.Width * 0.8 || hh < wa.Height * 0.8) return;
        AddPin(h, b, wa, true);
    }

    static void RestoreStartWindow(IntPtr h)
    {
        try
        {
            if (!IsWindow(h)) return;
            SetWindowRgn(h, IntPtr.Zero, true);
            RECT r; GetWindowRect(h, out r);
            Screen sc = Screen.FromPoint(new Point(r.L + 10, r.T + 30));
            SetWindowPos(h, IntPtr.Zero, sc.Bounds.Left, sc.WorkingArea.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        catch { }
    }

    static void RestoreStartWindows()
    {
        List<IntPtr> l = new List<IntPtr>();
        lock (gate) { foreach (var kv in pins) if (kv.Value.Shift) l.Add(kv.Key); }
        foreach (IntPtr h in l) RestoreStartWindow(h);
    }

    static volatile IntPtr[] trays = new IntPtr[0];      // barras conhecidas (atualizado pelo laco principal)

    // Durante ~1,5 s apos qualquer evento do menu Iniciar, reaplica a transparencia a cada ~2 ms:
    // o Explorer pinta a barra de branco nessa hora e isto reduz o branco a 1 ou 2 quadros.
    static void ClearLoop()
    {
        while (running)
        {
            if (clearBar && Environment.TickCount - burstUntilTick < 0)
            {
                IntPtr[] tt = trays;
                foreach (IntPtr tb in tt) { try { MakeClear(tb, true); } catch { } }
                Thread.Sleep(2);
            }
            else Thread.Sleep(4);
        }
    }

    static void PinLoop()
    {
        try { timeBeginPeriod(1); } catch { }
        while (running)
        {
            try
            {
                List<IntPtr> keys;
                lock (gate) { keys = new List<IntPtr>(pins.Keys); }
                foreach (IntPtr h in keys)
                {
                    Pin p;
                    lock (gate) { if (!pins.TryGetValue(h, out p)) continue; }
                    if (!IsWindow(h)) { lock (gate) { pins.Remove(h); } continue; }
                    if (!centerStart)
                    {
                        if (p.Shift) RestoreStartWindow(h);
                        lock (gate) { pins.Remove(h); }
                        continue;
                    }
                    int cl = 0;
                    bool hidden = !IsWindowVisible(h) || (DwmGetWindowAttribute(h, 14, out cl, 4) == 0 && cl != 0);
                    RECT r; GetWindowRect(h, out r);
                    int w = r.R - r.L, hh = r.B - r.T;

                    if (!p.Shift)
                    {
                        if (hidden || w < 200 || hh < 200) { lock (gate) { pins.Remove(h); } continue; }   // menu fechado
                        if (r.R < p.B.Left || r.L > p.B.Right || r.B < p.B.Top || r.T > p.B.Bottom)
                        { lock (gate) { pins.Remove(h); } continue; }                                        // saiu da tela
                        int x0 = p.B.Left + (p.B.Width - w) / 2;
                        int y0 = floatGap ? r.T - FLOAT_GAP : r.T;
                        if (Math.Abs(x0 - r.L) >= 2 || Math.Abs(y0 - r.T) >= 2)
                            SetWindowPos(h, IntPtr.Zero, x0, y0, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                        continue;
                    }

                    // ---- janela do menu do tamanho da tela: desloca a janela inteira ----
                    if (w < 200 || hh < 200) continue;
                    // o Windows usa a MESMA janela nas duas telas: acompanha o monitor onde ela esta agora
                    Screen sc = Screen.FromPoint(new Point(r.L + 10, r.T + 30));
                    Rectangle nb = sc.Bounds, nwa = sc.WorkingArea;
                    if (p.Key == null || nb != p.B)
                    {
                        lock (gate) { p.B = nb; p.WA = nwa; p.Key = MonKey(nb); p.Measured = false; p.Measuring = false; p.RegionKey = null; p.RegionFails = 0; p.Seen = DateTime.Now; }
                    }
                    int relL, relT, cw, ch; bool guess = false;

                    if (hidden)
                    {
                        // menu fechado: ja deixa a janela na posicao certa, para ele NAO aparecer no canto ao abrir
                        p.WasHidden = true;
                        int[] mv; bool ok = false;
                        lock (gate)
                        {
                            if (mcache.TryGetValue(p.Key, out mv)) ok = true;
                            else if (cacheValid) { mv = new int[] { cacheRelL, cacheRelT, cacheCW, cacheCH }; ok = true; }
                        }
                        if (!ok) continue;
                        ApplyRegion(h, p, mv[0], mv[1], mv[2], mv[3]);
                        int hx = nb.Left + (nb.Width - mv[2]) / 2 - mv[0];
                        int hy = TargetY(nwa, mv[1], mv[3]);
                        if (Math.Abs(hx - r.L) >= 2 || Math.Abs(hy - r.T) >= 2)
                        {
                            burstUntilTick = Environment.TickCount + 1500;      // o Windows acabou de mover o menu: vai abrir (barra pode ficar branca)
                            SetWindowPos(h, IntPtr.Zero, hx, hy, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                        }
                        continue;
                    }

                    if (p.WasHidden)   // acabou de abrir: nova sessao (mede de novo)
                    {
                        lock (gate) { p.WasHidden = false; p.Measured = false; p.Measuring = false; p.RegionFails = 0; p.Seen = DateTime.Now; }
                    }

                    // mede em outra thread (nao trava o "segurar" do menu); na horizontal nao precisa esperar a animacao
                    int waitMs = 120;
                    if (!p.Measured && !p.Measuring && (DateTime.Now - p.Seen).TotalMilliseconds > waitMs)
                    {
                        p.Measuring = true;
                        RECT rr = r; Pin pp = p; IntPtr hh2 = h; string kk = p.Key;
                        ThreadPool.QueueUserWorkItem(delegate { try { MeasureShift(hh2, pp, rr, kk); } catch { pp.Measured = true; } });
                    }
                    lock (gate)
                    {
                        int[] mv2;
                        if (p.Measured && p.CW > 0) { relL = p.RelL; relT = p.RelT; cw = p.CW; ch = p.CH; }
                        else if (mcache.TryGetValue(p.Key, out mv2)) { relL = mv2[0]; relT = mv2[1]; cw = mv2[2]; ch = mv2[3]; }
                        else if (cacheValid) { relL = cacheRelL; relT = cacheRelT; cw = cacheCW; ch = cacheCH; }
                        else { relL = 0; cw = 648; ch = 640; relT = Math.Max(0, hh - 640); guess = true; }   // 1a abertura: palpite
                    }
                    if (!guess) ApplyRegion(h, p, relL, relT, cw, ch);
                    int sx = p.B.Left + (p.B.Width - cw) / 2 - relL;
                    int sy = TargetY(p.WA, relT, ch);
                    if (Math.Abs(sx - r.L) >= 2 || Math.Abs(sy - r.T) >= 2)
                        SetWindowPos(h, IntPtr.Zero, sx, sy, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }
            catch { }
            try
            {
                if (centerBars)
                {
                    List<KeyValuePair<IntPtr, POINT>> ws;
                    lock (gate) { ws = new List<KeyValuePair<IntPtr, POINT>>(wants); }
                    foreach (var kv in ws)
                    {
                        if (!IsWindow(kv.Key)) { lock (gate) { wants.Remove(kv.Key); } continue; }
                        POINT cur = RelPos(kv.Key);
                        if (Math.Abs(cur.X - kv.Value.X) > 1) SetRel(kv.Key, kv.Value.X, cur.Y);
                    }
                }
            }
            catch { }
            Thread.Sleep(8);
        }
    }

    static void RecordEvent(uint ev, IntPtr h)
    {
        if (GetAncestor(h, 2) != h) return;
        RECT r; GetWindowRect(h, out r);
        int w = r.R - r.L, hh = r.B - r.T;
        if (w < 200 || hh < 200) return;
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == ownPid) return;
        int cl; DwmGetWindowAttribute(h, 14, out cl, 4);
        string line = DateTime.Now.ToString("HH:mm:ss.fff") + " ev=0x" + ev.ToString("X") + " proc=" + ProcName(pid) + " classe=" + ClassOf(h) +
                      " rect=" + r.L + "," + r.T + "," + r.R + "," + r.B + " visivel=" + IsWindowVisible(h) + " cloaked=" + cl +
                      " estilo=0x" + GetWindowLong(h, -16).ToString("X8");
        string key = h + "|" + r.L + "," + r.T + "," + r.R + "," + r.B + "|" + ev;
        lock (gate) { if (evlog.Count < 500 && evseen.Add(key)) evlog.Add(line); }
    }

    static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint tid, uint time)
    {
        if (recording)
        {
            evCount++;
            if (idObj == 0 && hwnd != IntPtr.Zero && (ev == 0x8002 || ev == 0x8018 || ev == 0x800B))
                try { RecordEvent(ev, hwnd); } catch { }
        }
        if (idObj != 0 || hwnd == IntPtr.Zero || !centerStart) return;
        try
        {
            int k = StartKind(hwnd);
            if (k != 0) burstUntilTick = Environment.TickCount + 1500;
            if (k == 1) RegisterStartHost(hwnd);
            if (k != 0) EnsureStart(hwnd, k);
            else if (genericMode) EnsureGeneric(hwnd, ev == 0x8002 || ev == 0x8018);
        }
        catch { }
    }

    // ---------- laco principal ----------
    static void Loop()
    {
        bool applied = false, clearApplied = false;
        int tick = 0;
        while (running)
        {
            try
            {
                trays = AllTaskbars().ToArray();
                if (++tick % 4 == 0) foreach (var t in trays) { try { RedrawStartButtons(t); } catch { } }   // ~4x/s
                if (centerBars)
                {
                    foreach (var t in AllTaskbars()) { try { LayoutOne(t, true); } catch { } }
                    applied = true;
                }
                else if (applied) { RestoreAll(); applied = false; }

                if (clearBar) { foreach (var t in AllTaskbars()) { try { EnsureClear(t); } catch { } } clearApplied = true; }
                else if (clearApplied) { foreach (var t in AllTaskbars()) { try { MakeClear(t, false); } catch { } } clearApplied = false; }

                if (centerStart)
                {
                    EnumWindows(delegate (IntPtr h, IntPtr lp)
                    {
                        try { int k = StartKind(h); if (k == 1) RegisterStartHost(h); if (k != 0) EnsureStart(h, k); } catch { }
                        return true;
                    }, IntPtr.Zero);
                }
            }
            catch { }
            Thread.Sleep(120);
        }
    }

    // ---------- diagnostico ----------
    static HashSet<IntPtr> snapshot = new HashSet<IntPtr>();

    static HashSet<IntPtr> VisibleNow()
    {
        var set = new HashSet<IntPtr>();
        EnumWindows(delegate (IntPtr w, IntPtr lp)
        {
            int cl; DwmGetWindowAttribute(w, 14, out cl, 4);
            if (IsWindowVisible(w) && cl == 0) set.Add(w);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    static void Dump()
    {
        var sb = new StringBuilder();
        sb.AppendLine("CleanWinBar diagnostico  " + DateTime.Now + "  Windows " + Environment.OSVersion.Version);
        sb.AppendLine("Monitores: " + Screen.AllScreens.Length);
        sb.AppendLine("UI Automation: " + Uia.Describe());
        foreach (var t in AllTaskbars())
        {
            RECT r; GetWindowRect(t, out r);
            sb.AppendLine();
            sb.AppendLine(ClassOf(t) + " rect=" + r.L + "," + r.T + "," + r.R + "," + r.B);
            EnumChildWindows(t, delegate (IntPtr h, IntPtr lp)
            {
                int depth = 1; IntPtr q = GetParent(h);
                while (q != IntPtr.Zero && q != t) { depth++; q = GetParent(q); }
                RECT c; GetWindowRect(h, out c);
                sb.AppendLine(new string(' ', depth * 2) + ClassOf(h) + " rect=" + c.L + "," + c.T + "," + c.R + "," + c.B + " visivel=" + IsWindowVisible(h));
                return true;
            }, IntPtr.Zero);
            try
            {
                IntPtr list = FindDescendant(t, "MSTaskListWClass");
                if (list != IntPtr.Zero)
                    foreach (object e in Uia.Children(Uia.FromHandle(list)))
                    {
                        double bl, bt, br, bb; bool empty;
                        Uia.Rect(e, false, out bl, out bt, out br, out bb, out empty);
                        sb.AppendLine("  UIA botao: " + bl + "," + bt + "," + br + "," + bb);
                    }
            }
            catch (Exception ex) { sb.AppendLine("  UIA erro: " + ex.Message); }
        }
        sb.AppendLine();
        sb.AppendLine("Janelas de nivel superior de Iniciar/Pesquisa/Shell:");
        EnumWindows(delegate (IntPtr w, IntPtr lp)
        {
            uint pid; GetWindowThreadProcessId(w, out pid);
            string pn = ProcName(pid);
            if (pn.IndexOf("Start", StringComparison.OrdinalIgnoreCase) < 0 &&
                pn.IndexOf("Search", StringComparison.OrdinalIgnoreCase) < 0 &&
                pn.IndexOf("ShellExperience", StringComparison.OrdinalIgnoreCase) < 0) return true;
            RECT r; GetWindowRect(w, out r);
            var tt = new StringBuilder(256); GetWindowText(w, tt, tt.Capacity);
            int cl; DwmGetWindowAttribute(w, 14, out cl, 4);
            sb.AppendLine("  proc=" + pn + " classe=" + ClassOf(w) + " titulo=\"" + tt + "\" rect=" + r.L + "," + r.T + "," + r.R + "," + r.B +
                          " visivel=" + IsWindowVisible(w) + " cloaked=" + cl + " nivelSuperior=" + (GetAncestor(w, 2) == w));
            return true;
        }, IntPtr.Zero);
        sb.AppendLine();
        sb.AppendLine("Janelas que ficaram visiveis depois do snapshot (o menu Iniciar deve estar aqui):");
        EnumWindows(delegate (IntPtr w, IntPtr lp)
        {
            int cl; DwmGetWindowAttribute(w, 14, out cl, 4);
            if (!IsWindowVisible(w) || cl != 0 || snapshot.Contains(w)) return true;
            RECT r; GetWindowRect(w, out r);
            if (r.R - r.L < 150 || r.B - r.T < 150) return true;
            uint pid; GetWindowThreadProcessId(w, out pid);
            sb.AppendLine("  proc=" + ProcName(pid) + " classe=" + ClassOf(w) + " rect=" + r.L + "," + r.T + "," + r.R + "," + r.B +
                          " estilo=0x" + GetWindowLong(w, -16).ToString("X8") + " nivelSuperior=" + (GetAncestor(w, 2) == w));
            return true;
        }, IntPtr.Zero);
        sb.AppendLine();
        sb.AppendLine("Eventos de janela grandes durante a gravacao (total de eventos recebidos: " + evCount + "):");
        lock (gate) { foreach (var l in evlog) sb.AppendLine("  " + l); }
        File.WriteAllText(LogPath, sb.ToString(), Encoding.UTF8);
    }

    static void DumpNow()
    {
        var t = new Thread(Dump); t.SetApartmentState(ApartmentState.MTA); t.Start(); t.Join();
        MessageBox.Show("Diagnostico salvo em:\n" + LogPath, "CleanWinBar");
    }

    // grava, por 15 s, as janelas grandes que aparecem/mudam de lugar (o menu Iniciar entre elas)
    static void StartRecording()
    {
        if (recording) return;
        MessageBox.Show("Clique em OK. Pelos proximos 15 segundos, abra o menu Iniciar (2 ou 3 vezes) e feche.\n" +
                        "Sera gravado so o nome do programa e a posicao das janelas grandes que aparecerem (sem titulos).", "CleanWinBar");
        snapshot = VisibleNow();
        lock (gate) { evlog.Clear(); evseen.Clear(); }
        evCount = 0;
        recording = true;
        var timer = new System.Windows.Forms.Timer { Interval = 15000 };
        timer.Tick += delegate
        {
            timer.Stop(); timer.Dispose();
            recording = false;
            DumpNow();
        };
        timer.Start();
    }


    // traz as configuracoes da versao antiga (StartCentro), inclusive o tema original guardado para restaurar ao sair
    static void MigrateOldSettings()
    {
        try
        {
            string oldKey = @"Software\" + "Start" + "Centro";
            using (var old = Registry.CurrentUser.OpenSubKey(oldKey))
            {
                if (old == null) return;
                using (var nw = Registry.CurrentUser.CreateSubKey(OURKEY))
                {
                    object o = old.GetValue("OrigSystemUsesLightTheme");
                    if (o != null && nw.GetValue("OrigSystemUsesLightTheme") == null) nw.SetValue("OrigSystemUsesLightTheme", (int)o, RegistryValueKind.DWord);
                    using (var m = old.OpenSubKey("Menu"))
                    {
                        if (m != null)
                            foreach (string name in m.GetSubKeyNames())
                                using (var k = m.OpenSubKey(name))
                                using (var d = nw.CreateSubKey(@"Menu\" + name))
                                    foreach (string vn in new string[] { "RelL", "RelT", "CW", "CH" })
                                    {
                                        object v = k.GetValue(vn);
                                        if (v != null) d.SetValue(vn, (int)v, RegistryValueKind.DWord);
                                    }
                    }
                }
            }
            Registry.CurrentUser.DeleteSubKeyTree(oldKey, false);
        }
        catch { }
    }

    static Icon LoadTrayIcon()
    {
        try
        {
            using (Stream st = typeof(Program).Assembly.GetManifestResourceStream("tray.png"))
            using (var bmp = new Bitmap(st))
                return Icon.FromHandle(bmp.GetHicon());
        }
        catch { return SystemIcons.Application; }
    }


    // ---------- iniciar com o Windows (chave "Run" do usuario atual; nao precisa de administrador) ----------
    const string RUNKEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RUNNAME = "CleanWinBar";

    static bool IsAutostart()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RUNKEY))
                return k != null && k.GetValue(RUNNAME) as string != null;
        }
        catch { return false; }
    }

    static void SetAutostart(bool on)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RUNKEY))
            {
                if (on) k.SetValue(RUNNAME, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                else k.DeleteValue(RUNNAME, false);
            }
        }
        catch { }
    }

    // ---------- inicio ----------
    [STAThread]
    static void Main(string[] args)
    {
        try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); }
        catch { try { SetProcessDPIAware(); } catch { } }

        bool createdNew;
        using (var mutex = new Mutex(true, "CleanWinBar_unica_instancia", out createdNew))
        {
            if (!createdNew) return;

            if (args.Length > 0 && args[0] == "--diag") { DumpNow(); return; }

            var worker = new Thread(Loop);
            worker.SetApartmentState(ApartmentState.MTA);   // UI Automation precisa de MTA
            worker.IsBackground = true;
            worker.Start();

            var pinThread = new Thread(PinLoop) { IsBackground = true };
            pinThread.Start();
            var clearThread = new Thread(ClearLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            clearThread.Start();

            Application.EnableVisualStyles();
            var menu = new ContextMenuStrip();
            var miBars = new ToolStripMenuItem("Centralizar barras de tarefas") { Checked = true, CheckOnClick = true };
            miBars.CheckedChanged += delegate { centerBars = miBars.Checked; };
            var miStart = new ToolStripMenuItem("Centralizar menu Iniciar") { Checked = true, CheckOnClick = true };
            miStart.CheckedChanged += delegate { centerStart = miStart.Checked; };
            var miGen = new ToolStripMenuItem("Detectar menu pelo canto da tela (modo generico)") { Checked = true, CheckOnClick = true };
            miGen.CheckedChanged += delegate { genericMode = miGen.Checked; };
            menu.Items.Add(miBars);
            menu.Items.Add(miStart);
            var miClear = new ToolStripMenuItem("Barra de tarefas transparente (so os icones)") { Checked = true, CheckOnClick = true };
            miClear.CheckedChanged += delegate { clearBar = miClear.Checked; };
            var miBlack = new ToolStripMenuItem("Iniciar e relogio pretos (usa o tema claro do Windows)") { Checked = true, CheckOnClick = true };
            miBlack.CheckedChanged += delegate { blackIcons = miBlack.Checked; SetBlackIcons(blackIcons); };
            var miRound = new ToolStripMenuItem("Cantos arredondados no menu Iniciar") { Checked = true, CheckOnClick = true };
            miRound.CheckedChanged += delegate { roundStart = miRound.Checked; };
            var miGap = new ToolStripMenuItem("Menu Iniciar flutuante (vao de 12 px da barra)") { Checked = true, CheckOnClick = true };
            miGap.CheckedChanged += delegate { floatGap = miGap.Checked; };
            menu.Items.Add(miGap);
            menu.Items.Add(miClear);
            menu.Items.Add(miBlack);
            menu.Items.Add(miRound);
            menu.Items.Add(miGen);
            var miAuto = new ToolStripMenuItem("Iniciar com o Windows") { Checked = IsAutostart(), CheckOnClick = true };
            miAuto.CheckedChanged += delegate { SetAutostart(miAuto.Checked); };
            menu.Items.Add(miAuto);
            if (miAuto.Checked) SetAutostart(true);              // se voce mover o .exe, atualiza o caminho sozinho
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Gravar diagnostico (15 s - abra o menu Iniciar)", null, delegate { StartRecording(); });
            menu.Items.Add("Sair (restaura a barra)", null, delegate { Application.Exit(); });
            var icon = new NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = "CleanWinBar",
                ContextMenuStrip = menu,
                Visible = true
            };

            MigrateOldSettings();
            LoadMon();
            if (blackIcons) SetBlackIcons(true);
            hookProc = OnWinEvent;
            IntPtr hook = SetWinEventHook(0x8002, 0x8018, IntPtr.Zero, hookProc, 0, 0, 0x0002);

            AppDomain.CurrentDomain.UnhandledException += delegate { running = false; try { RestoreAll(); SetBlackIcons(false); } catch { } };
            Application.ApplicationExit += delegate { running = false; };

            Application.Run();

            running = false;
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            pinThread.Join(800);
            clearThread.Join(500);
            worker.Join(1500);
            icon.Visible = false;
            SetBlackIcons(false);
            var rt = new Thread(delegate () { RestoreAll(); RestoreStartWindows(); }); rt.SetApartmentState(ApartmentState.MTA); rt.Start(); rt.Join(3000);
        }
    }
}
