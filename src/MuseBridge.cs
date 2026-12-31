using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MusePet
{
    internal enum MuseState
    {
        NotRunning,
        Idle,
        Busy
    }

    internal static class MuseBridge
    {
        private const string MusePackageFamily = "Facebook.Muse_8xx8rvfyw5nnt";
        private static readonly string LocalStateDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages", MusePackageFamily, "LocalState");
        private static IntPtr _cachedQaHwnd = IntPtr.Zero;
        private static uint _hookedMusePid = 0;
        private static IntPtr _locationHook = IntPtr.Zero;
        private static NativeMethods.WinEventDelegate _winEventProc; // rooted to prevent GC!
        private static IntPtr _kbHook = IntPtr.Zero;
        private static NativeMethods.LowLevelKeyboardProc _kbHookProc; // rooted to prevent GC!
        private static bool _hookAttachEnabled = false;
        private static Rectangle _hookPetRect;
        private static int _hookEdgePeek = 0;
        private static bool _inHookMove = false;
        private static bool _suppressHookTemporarily = false;
        private static int _shiftEnterCloakActive = 0;
        private static long _lastShiftEnterMoveMs = 0;
        private static IntPtr _layeredQaHwnd = IntPtr.Zero;
        private static int _layeredOrigExStyle = 0;

        private static void EnsureLayeredForCloak(IntPtr qa)
        {
            if (qa == IntPtr.Zero) return;
            if (_layeredQaHwnd == qa) return;
            int ex = NativeMethods.GetWindowLong(qa, NativeMethods.GWL_EXSTYLE);
            if ((ex & NativeMethods.WS_EX_LAYERED) == 0)
            {
                _layeredQaHwnd = qa;
                _layeredOrigExStyle = ex;
                NativeMethods.SetWindowLong(qa, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_LAYERED);
            }
            NativeMethods.SetLayeredWindowAttributes(qa, 0, 255, NativeMethods.LWA_ALPHA);
        }

        private static void RestoreLayeredIfOwned()
        {
            IntPtr qa = _layeredQaHwnd;
            if (qa != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.SetLayeredWindowAttributes(qa, 0, 255, NativeMethods.LWA_ALPHA);
                    NativeMethods.SetWindowLong(qa, NativeMethods.GWL_EXSTYLE, _layeredOrigExStyle);
                    NativeMethods.SetWindowPos(
                        qa, IntPtr.Zero, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
                }
                catch { }
                _layeredQaHwnd = IntPtr.Zero;
            }
        }

        public static void UpdateAnchorState(bool attachEnabled, Rectangle petRect, int edgePeek)
        {
            _hookAttachEnabled = attachEnabled;
            _hookPetRect = petRect;
            _hookEdgePeek = edgePeek;
        }

        public static void EnsureLocationHook()
        {
            try
            {
                if (_cachedQaHwnd == IntPtr.Zero)
                {
                    IntPtr found = FindQuickAccessWindow();
                    if (found != IntPtr.Zero) _cachedQaHwnd = found;
                }
                if (_cachedQaHwnd == IntPtr.Zero) return;

                uint pid;
                NativeMethods.GetWindowThreadProcessId(_cachedQaHwnd, out pid);
                if (pid == 0) return;

                if (_locationHook != IntPtr.Zero && _hookedMusePid == pid) return;

                DisposeHook();
                if (_winEventProc == null)
                {
                    _winEventProc = OnMuseLocationChanged;
                }
                _locationHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                    NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                    IntPtr.Zero,
                    _winEventProc,
                    pid,
                    0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
                if (_locationHook != IntPtr.Zero)
                {
                    _hookedMusePid = pid;
                }
                if (_kbHook == IntPtr.Zero)
                {
                    if (_kbHookProc == null) _kbHookProc = OnLowLevelKeyboardProc;
                    IntPtr hMod = NativeMethods.GetModuleHandle(null);
                    _kbHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _kbHookProc, hMod, 0);
                }
            }
            catch
            {
            }
        }

        public static void DisposeHook()
        {
            if (_kbHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWindowsHookEx(_kbHook); } catch { }
                _kbHook = IntPtr.Zero;
            }
            if (_locationHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_locationHook); } catch { }
                _locationHook = IntPtr.Zero;
                _hookedMusePid = 0;
            }
            RestoreLayeredIfOwned();
        }

        private static IntPtr OnLowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && (wParam == (IntPtr)NativeMethods.WM_KEYDOWN || wParam == (IntPtr)NativeMethods.WM_SYSKEYDOWN))
                {
                    if (_hookAttachEnabled && !_suppressHookTemporarily)
                    {
                        NativeMethods.KBDLLHOOKSTRUCT kb = (NativeMethods.KBDLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(
                            lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));
                        if (kb.vkCode == NativeMethods.VK_RETURN)
                        {
                            bool shiftDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
                            IntPtr qa = _cachedQaHwnd;
                            if (shiftDown && qa != IntPtr.Zero && NativeMethods.IsWindowVisible(qa) && NativeMethods.GetForegroundWindow() == qa)
                            {
                                BeginShiftEnterCloak(qa);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return NativeMethods.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private static void BeginShiftEnterCloak(IntPtr qa)
        {
            if (Interlocked.CompareExchange(ref _shiftEnterCloakActive, 1, 0) != 0)
            {
                // Already cloaked (rapid Shift+Enter or key repeat): keep waiting slightly longer
                Interlocked.Exchange(ref _lastShiftEnterMoveMs, Environment.TickCount);
                return;
            }

            // Cloak SYNCHRONOUSLY BEFORE CallNextHookEx delivers Shift+Enter to Muse -> ZERO center flash!
            // Keep WS_EX_LAYERED persistent (never call SWP_FRAMECHANGED mid-typing, which slices WebView2's bottom buttons!)
            EnsureLayeredForCloak(qa);
            NativeMethods.RECT origRect;
            int origH = 0;
            if (NativeMethods.GetWindowRect(qa, out origRect))
            {
                origH = origRect.Bottom - origRect.Top;
            }
            NativeMethods.SetLayeredWindowAttributes(qa, 0, 0, NativeMethods.LWA_ALPHA);
            _suppressHookTemporarily = true;
            Interlocked.Exchange(ref _lastShiftEnterMoveMs, Environment.TickCount);

            Rectangle petRect = _hookPetRect;
            int edgePeek = _hookEdgePeek;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    bool sawChange = false;
                    int lastH = origH;
                    long lastChangeMs = 0;

                    while (sw.ElapsedMilliseconds < 180)
                    {
                        if (!NativeMethods.IsWindowVisible(qa)) break;
                        NativeMethods.RECT curR;
                        int curH = lastH;
                        if (NativeMethods.GetWindowRect(qa, out curR))
                        {
                            curH = curR.Bottom - curR.Top;
                        }
                        bool moved = PositionQuickAccessBesidePet(qa, petRect, edgePeek, false);
                        long nowMs = sw.ElapsedMilliseconds;
                        if (moved || curH != lastH)
                        {
                            sawChange = true;
                            lastH = curH;
                            lastChangeMs = nowMs;
                        }
                        // Wait cleanly until both height and position have stopped changing for 45ms
                        if (sawChange && (nowMs - lastChangeMs >= 45)) break;
                        if (!sawChange && nowMs >= 75) break;
                        Thread.Sleep(4);
                    }

                    PositionQuickAccessBesidePet(qa, petRect, edgePeek, false);
                }
                finally
                {
                    try { NativeMethods.SetLayeredWindowAttributes(qa, 0, 255, NativeMethods.LWA_ALPHA); } catch { }
                    _suppressHookTemporarily = false;
                    Interlocked.Exchange(ref _shiftEnterCloakActive, 0);
                }
            });
        }

        private static void OnMuseLocationChanged(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (_inHookMove || _suppressHookTemporarily || !_hookAttachEnabled) return;
            if (idObject != NativeMethods.OBJID_WINDOW || idChild != 0) return;
            if (hwnd == IntPtr.Zero || hwnd != _cachedQaHwnd) return;
            if (!NativeMethods.IsWindowVisible(hwnd)) return;

            _inHookMove = true;
            try
            {
                PositionQuickAccessBesidePet(hwnd, _hookPetRect, _hookEdgePeek, false);
            }
            finally
            {
                _inHookMove = false;
            }
        }

        public static void RefreshCachedQuickAccess()
        {
            IntPtr qa = FindQuickAccessWindow();
            if (qa != IntPtr.Zero) _cachedQaHwnd = qa;
        }

        public static void FollowPetIfOpen(Rectangle petRect, int edgePeek)
        {
            FollowPetIfOpen(petRect, edgePeek, false);
        }

        public static void FollowPetIfOpen(Rectangle petRect, int edgePeek, bool asyncMove)
        {
            IntPtr qa = _cachedQaHwnd;
            if (qa == IntPtr.Zero)
            {
                return;
            }
            if (!NativeMethods.IsWindowVisible(qa))
            {
                return;
            }
            PositionQuickAccessBesidePet(qa, petRect, edgePeek, asyncMove);
        }

        public static bool IsMuseRunning()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Muse.Root");
                bool running = procs != null && procs.Length > 0;
                if (procs != null)
                {
                    for (int i = 0; i < procs.Length; i++) procs[i].Dispose();
                }
                return running;
            }
            catch
            {
                return false;
            }
        }

        public static MuseState QueryState(out string activityLabel)
        {
            activityLabel = "idle";
            if (!IsMuseRunning())
            {
                activityLabel = "offline";
                return MuseState.NotRunning;
            }

            try
            {
                string runJsonPath = Path.Combine(LocalStateDir, "run.json");
                if (File.Exists(runJsonPath))
                {
                    string json;
                    using (FileStream fs = new FileStream(runJsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs))
                    {
                        json = sr.ReadToEnd();
                    }
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null && root.ContainsKey("context"))
                    {
                        Dictionary<string, object> ctx = root["context"] as Dictionary<string, object>;
                        if (ctx != null && ctx.ContainsKey("agent_activity") && ctx["agent_activity"] != null)
                        {
                            string act = ctx["agent_activity"].ToString();
                            activityLabel = act;
                            if (!string.Equals(act, "idle", StringComparison.OrdinalIgnoreCase))
                            {
                                return MuseState.Busy;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return MuseState.Idle;
        }

        public static bool OpenMainWindow()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("hatch://");
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool OpenAntigravity()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Antigravity");
                IntPtr target = IntPtr.Zero;
                if (procs != null)
                {
                    for (int i = 0; i < procs.Length; i++)
                    {
                        if (procs[i].MainWindowHandle != IntPtr.Zero && target == IntPtr.Zero)
                        {
                            target = procs[i].MainWindowHandle;
                        }
                        procs[i].Dispose();
                    }
                }
                if (target != IntPtr.Zero)
                {
                    if (NativeMethods.IsIconic(target))
                    {
                        NativeMethods.ShowWindow(target, NativeMethods.SW_RESTORE);
                    }
                    else
                    {
                        NativeMethods.ShowWindow(target, NativeMethods.SW_SHOW);
                    }
                    NativeMethods.SetForegroundWindow(target);
                    return true;
                }

                ProcessStartInfo psi = new ProcessStartInfo("antigravity://");
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TriggerQuickChat(out bool launchedMain, bool attachToPet, Rectangle petVisibleRect, int edgePeek)
        {
            launchedMain = false;
            if (!IsMuseRunning())
            {
                launchedMain = true;
                return OpenMainWindow();
            }

            ushort[] mods;
            ushort key;
            LoadQuickAccessHotkey(out mods, out key);

            IntPtr qaBefore = FindQuickAccessWindow();
            if (qaBefore != IntPtr.Zero) _cachedQaHwnd = qaBefore;
            bool qaWasVisible = (qaBefore != IntPtr.Zero && NativeMethods.IsWindowVisible(qaBefore));

            // Cloak Quick Access at alpha=0 right before showing so it NEVER flashes at the screen center!
            bool cloaked = false;
            int origExStyle = 0;
            UpdateAnchorState(attachToPet, petVisibleRect, edgePeek);
            if (attachToPet && qaBefore != IntPtr.Zero && !qaWasVisible)
            {
                _suppressHookTemporarily = true;
                origExStyle = NativeMethods.GetWindowLong(qaBefore, NativeMethods.GWL_EXSTYLE);
                NativeMethods.SetWindowLong(qaBefore, NativeMethods.GWL_EXSTYLE, origExStyle | NativeMethods.WS_EX_LAYERED);
                NativeMethods.SetLayeredWindowAttributes(qaBefore, 0, 0, NativeMethods.LWA_ALPHA);
                PositionQuickAccessBesidePet(qaBefore, petVisibleRect, edgePeek);
                cloaked = true;
            }

            int visibleBefore = CountVisibleMuseWindows();
            IntPtr fgBefore = NativeMethods.GetForegroundWindow();

            NativeMethods.SendHotkey(mods, key);

            // Track tightly on background thread: wait invisible until positioned beside pet, then fade in cleanly!
            ThreadPool.QueueUserWorkItem(delegate
            {
                IntPtr cloakedHwnd = cloaked ? qaBefore : IntPtr.Zero;
                try
                {
                    if (qaWasVisible) return;

                    Stopwatch sw = Stopwatch.StartNew();
                    bool sawVisibleQa = false;
                    long firstVisibleMs = 0;
                    long lastMoveMs = 0;
                    bool revealed = false;

                    while (sw.ElapsedMilliseconds < 850)
                    {
                        IntPtr qa = FindQuickAccessWindow();
                        if (qa == IntPtr.Zero) qa = cloakedHwnd;

                        if (qa != IntPtr.Zero && NativeMethods.IsWindowVisible(qa))
                        {
                            long nowMs = sw.ElapsedMilliseconds;
                            if (!sawVisibleQa)
                            {
                                sawVisibleQa = true;
                                firstVisibleMs = nowMs;
                                lastMoveMs = nowMs;
                            }

                            if (attachToPet)
                            {
                                bool moved = PositionQuickAccessBesidePet(qa, petVisibleRect, edgePeek);
                                if (moved) lastMoveMs = nowMs;
                            }

                            // Once Muse settles beside the pet (60ms quiet or 240ms max), fade it in right beside her!
                            if (cloaked && !revealed && (!attachToPet || (nowMs - lastMoveMs >= 60) || (nowMs - firstVisibleMs >= 240)))
                            {
                                revealed = true;
                                byte[] steps = new byte[] { 65, 130, 195, 235, 255 };
                                for (int s = 0; s < steps.Length; s++)
                                {
                                    if (attachToPet) PositionQuickAccessBesidePet(qa, petVisibleRect, edgePeek);
                                    NativeMethods.SetLayeredWindowAttributes(qa, 0, steps[s], NativeMethods.LWA_ALPHA);
                                    if (s < steps.Length - 1) Thread.Sleep(12);
                                }
                                RestoreWindowStyle(cloakedHwnd, origExStyle);
                                cloaked = false;
                                _suppressHookTemporarily = false;
                            }

                            if (revealed && nowMs - lastMoveMs >= 260)
                            {
                                break;
                            }
                            if (!attachToPet) break;
                        }
                        else if (!sawVisibleQa && sw.ElapsedMilliseconds >= 420)
                        {
                            int visibleAfter = CountVisibleMuseWindows();
                            IntPtr fgAfter = NativeMethods.GetForegroundWindow();
                            bool fgIsMuse = IsWindowOwnedByMuse(fgAfter);
                            if (!fgIsMuse && visibleAfter <= visibleBefore && fgAfter == fgBefore)
                            {
                                if (cloaked)
                                {
                                    RestoreWindowStyle(cloakedHwnd, origExStyle);
                                    cloaked = false;
                                }
                                OpenMainWindow();
                            }
                            break;
                        }

                        Thread.Sleep(5);
                    }
                }
                finally
                {
                    _suppressHookTemporarily = false;
                    if (cloaked && cloakedHwnd != IntPtr.Zero)
                    {
                        RestoreWindowStyle(cloakedHwnd, origExStyle);
                    }
                }
            });

            return true;
        }

        private static void RestoreWindowStyle(IntPtr hWnd, int origExStyle)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                NativeMethods.SetLayeredWindowAttributes(hWnd, 0, 255, NativeMethods.LWA_ALPHA);
                if ((origExStyle & NativeMethods.WS_EX_LAYERED) == 0)
                {
                    NativeMethods.SetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE, origExStyle);
                    NativeMethods.SetWindowPos(
                        hWnd,
                        IntPtr.Zero,
                        0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
                }
            }
            catch
            {
            }
        }

        private static IntPtr FindQuickAccessWindow()
        {
            HashSet<uint> pids = GetMusePids();
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (!pids.Contains(pid)) return true;

                int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
                if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) == 0) return true;

                StringBuilder cls = new StringBuilder(128);
                NativeMethods.GetClassName(hWnd, cls, cls.Capacity);
                if (cls.ToString() != "WinUIDesktopWin32WindowClass") return true;

                StringBuilder title = new StringBuilder(128);
                NativeMethods.GetWindowText(hWnd, title, title.Capacity);
                if (title.ToString() != "Muse") return true;

                NativeMethods.RECT r;
                if (!NativeMethods.GetWindowRect(hWnd, out r)) return true;
                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                // Quick Access chat popup is ~440x206 (distinguishes it from the 128x72 pill and 1200x800 main window)
                if (w >= 260 && w <= 780 && h >= 100 && h <= 720)
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            return found;
        }

        private static bool PositionQuickAccessBesidePet(IntPtr hWnd, Rectangle petRect, int edgePeek)
        {
            return PositionQuickAccessBesidePet(hWnd, petRect, edgePeek, false);
        }

        private static bool PositionQuickAccessBesidePet(IntPtr hWnd, Rectangle petRect, int edgePeek, bool asyncMove)
        {
            NativeMethods.RECT r;
            if (!NativeMethods.GetWindowRect(hWnd, out r)) return false;
            int cw = r.Right - r.Left;
            int ch = r.Bottom - r.Top;
            if (cw <= 0 || ch <= 0) return false;

            Point petCenter = new Point(petRect.Left + petRect.Width / 2, petRect.Top + petRect.Height / 2);
            Rectangle work = Screen.FromPoint(petCenter).WorkingArea;

            const int gap = 12;
            const int aboveGap = 88; // leaves clean room for our own speech bubble between her head and the chat box!
            const int margin = 8;

            int spaceLeft = petRect.Left - work.Left;
            int spaceRight = work.Right - petRect.Right;
            int spaceAbove = petRect.Top - work.Top;

            int targetX;
            int targetY;

            if (edgePeek != 0)
            {
                // When peeking on the left/right screen edge, pop chat beside her inward side so nothing clips or overlaps
                targetX = (edgePeek == 1) ? (petRect.Left - cw - gap) : (petRect.Right + gap);
                targetY = petRect.Bottom - ch;
            }
            else if (spaceAbove >= ch + aboveGap + margin)
            {
                // Normally pop chat box directly centered above her head, high enough to keep her speech bubble visible!
                targetX = petRect.Left + (petRect.Width - cw) / 2;
                targetY = petRect.Top - ch - aboveGap;
            }
            else if (spaceAbove >= ch + gap + margin)
            {
                // Slightly closer to top: keep it above her head within the screen bounds
                targetX = petRect.Left + (petRect.Width - cw) / 2;
                targetY = work.Top + margin;
            }
            else
            {
                // Very close to the top edge of the screen: fall back cleanly to the roomier side
                targetX = (spaceLeft >= spaceRight) ? (petRect.Left - cw - gap) : (petRect.Right + gap);
                targetY = petRect.Top;
            }

            if (targetX < work.Left + margin) targetX = work.Left + margin;
            if (targetX + cw > work.Right - margin) targetX = work.Right - cw - margin;
            if (targetY < work.Top + margin) targetY = work.Top + margin;
            if (targetY + ch > work.Bottom - margin) targetY = work.Bottom - ch - margin;

            if (Math.Abs(r.Left - targetX) <= 2 && Math.Abs(r.Top - targetY) <= 2)
            {
                return false; // already in place
            }

            uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE;
            if (asyncMove) flags |= NativeMethods.SWP_ASYNCWINDOWPOS;
            return NativeMethods.SetWindowPos(
                hWnd,
                IntPtr.Zero,
                targetX,
                targetY,
                0,
                0,
                flags);
        }

        public static string GetQuickAccessDisplayName()
        {
            try
            {
                string path = Path.Combine(LocalStateDir, "shortcuts.json");
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null && root.ContainsKey("lanes"))
                    {
                        Dictionary<string, object> lanes = root["lanes"] as Dictionary<string, object>;
                        if (lanes != null && lanes.ContainsKey("quickAccess") && lanes["quickAccess"] != null)
                        {
                            string chord = lanes["quickAccess"].ToString();
                            if (!string.IsNullOrEmpty(chord))
                            {
                                return FormatChord(chord);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return "Ctrl+Alt+Space";
        }

        private static string FormatChord(string chord)
        {
            List<string> parts = new List<string>();
            string lower = chord.ToLowerInvariant();
            if (lower.Contains("ctrl")) parts.Add("Ctrl");
            if (lower.Contains("alt")) parts.Add("Alt");
            if (lower.Contains("shift")) parts.Add("Shift");
            if (lower.Contains("win")) parts.Add("Win");
            if (lower.EndsWith("space")) parts.Add("Space");
            else
            {
                Match m = Regex.Match(chord, @"([A-Za-z0-9])$");
                if (m.Success) parts.Add(m.Groups[1].Value.ToUpperInvariant());
            }
            return parts.Count > 0 ? string.Join("+", parts.ToArray()) : chord;
        }

        private static void LoadQuickAccessHotkey(out ushort[] modifiers, out ushort key)
        {
            modifiers = new ushort[] { NativeMethods.VK_CONTROL, NativeMethods.VK_MENU };
            key = NativeMethods.VK_SPACE;

            try
            {
                string path = Path.Combine(LocalStateDir, "shortcuts.json");
                if (!File.Exists(path)) return;
                string json = File.ReadAllText(path);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                if (root == null || !root.ContainsKey("lanes")) return;
                Dictionary<string, object> lanes = root["lanes"] as Dictionary<string, object>;
                if (lanes == null || !lanes.ContainsKey("quickAccess") || lanes["quickAccess"] == null) return;
                string chord = lanes["quickAccess"].ToString().ToLowerInvariant();
                if (string.IsNullOrEmpty(chord)) return;

                List<ushort> modList = new List<ushort>();
                string rem = chord;
                if (rem.Contains("ctrl")) { modList.Add(NativeMethods.VK_CONTROL); rem = rem.Replace("ctrl", ""); }
                if (rem.Contains("alt")) { modList.Add(NativeMethods.VK_MENU); rem = rem.Replace("alt", ""); }
                if (rem.Contains("shift")) { modList.Add(NativeMethods.VK_SHIFT); rem = rem.Replace("shift", ""); }
                if (rem.Contains("win")) { modList.Add(NativeMethods.VK_LWIN); rem = rem.Replace("win", ""); }

                ushort parsedKey = NativeMethods.VK_SPACE;
                if (rem == "space") parsedKey = NativeMethods.VK_SPACE;
                else if (rem.Length == 1)
                {
                    char c = char.ToUpperInvariant(rem[0]);
                    if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                    {
                        parsedKey = (ushort)c;
                    }
                }

                if (modList.Count > 0)
                {
                    modifiers = modList.ToArray();
                    key = parsedKey;
                }
            }
            catch
            {
            }
        }

        private static int CountVisibleMuseWindows()
        {
            HashSet<uint> pids = GetMusePids();
            if (pids.Count == 0) return 0;
            int count = 0;
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (pids.Contains(pid) && NativeMethods.IsWindowVisible(hWnd) && !NativeMethods.IsIconic(hWnd))
                {
                    NativeMethods.RECT r = NativeMethods.GetAccurateWindowRect(hWnd);
                    if (r.Right - r.Left > 40 && r.Bottom - r.Top > 25)
                    {
                        count++;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return count;
        }

        private static bool IsWindowOwnedByMuse(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            HashSet<uint> pids = GetMusePids();
            uint pid;
            NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
            return pids.Contains(pid);
        }

        private static HashSet<uint> GetMusePids()
        {
            HashSet<uint> set = new HashSet<uint>();
            try
            {
                Process[] procs = Process.GetProcessesByName("Muse.Root");
                for (int i = 0; i < procs.Length; i++)
                {
                    set.Add((uint)procs[i].Id);
                    procs[i].Dispose();
                }
            }
            catch
            {
            }
            return set;
        }
    }
}
