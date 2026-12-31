using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MusePet
{
    internal enum ChatRole
    {
        User,
        Assistant,
        Notice,
        Tool,
        Permission
    }

    internal class ChatBubbleItem
    {
        public ChatRole Role;
        public string Text;
        public string Meta;
        public string ToolCallId;
        public AcpPermissionRequest PermReq;
        public string PermState; // "pending", "allowed", "denied"
        public Rectangle Bounds;
        public Rectangle AllowBtnRect;
        public Rectangle DenyBtnRect;
    }

    internal class SavedChatMessage
    {
        public string role;
        public string text;
        public string meta;
    }

    internal class SavedConversation
    {
        public string id;
        public string title;
        public string updatedAt;
        public List<SavedChatMessage> messages;
    }

    internal class CliConversationEntry
    {
        public string Id;
        public string Modified;
        public string Title;
    }

    // Persistent local JSON store for AgyChatWindow bubbles (paired by agy conversation_id)
    internal static class AgyHistoryStore
    {
        private static readonly string StorePath = Path.Combine(PetConfig.GetBaseDir(), "agy_history.json");
        private static readonly object SyncLock = new object();
        private const int MaxConversations = 30;
        private const int MaxMessagesPerConv = 80;

        public static List<SavedConversation> LoadAll()
        {
            lock (SyncLock)
            {
                try
                {
                    if (!File.Exists(StorePath)) return new List<SavedConversation>();
                    string json = File.ReadAllText(StorePath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    List<SavedConversation> list = ser.Deserialize<List<SavedConversation>>(json);
                    return list ?? new List<SavedConversation>();
                }
                catch
                {
                    return new List<SavedConversation>();
                }
            }
        }

        public static SavedConversation Find(string convId)
        {
            if (string.IsNullOrEmpty(convId)) return null;
            List<SavedConversation> all = LoadAll();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null && string.Equals(all[i].id, convId, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }
            return null;
        }

        public static void SaveConversation(string convId, string fallbackTitle, List<SavedChatMessage> messages)
        {
            if (string.IsNullOrEmpty(convId) || messages == null || messages.Count == 0) return;
            lock (SyncLock)
            {
                try
                {
                    List<SavedConversation> all = LoadAll();
                    SavedConversation existing = null;
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (all[i] != null && string.Equals(all[i].id, convId, StringComparison.OrdinalIgnoreCase))
                        {
                            existing = all[i];
                            all.RemoveAt(i);
                            break;
                        }
                    }

                    string title = existing != null ? existing.title : "";
                    if (string.IsNullOrEmpty(title))
                    {
                        title = fallbackTitle ?? "";
                        if (string.IsNullOrEmpty(title))
                        {
                            for (int i = 0; i < messages.Count; i++)
                            {
                                if (messages[i].role == "user" && !string.IsNullOrEmpty(messages[i].text))
                                {
                                    title = messages[i].text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                                    break;
                                }
                            }
                        }
                    }
                    if (title.Length > 36) title = title.Substring(0, 36) + "…";

                    List<SavedChatMessage> trimmed = messages;
                    if (trimmed.Count > MaxMessagesPerConv)
                    {
                        trimmed = trimmed.GetRange(trimmed.Count - MaxMessagesPerConv, MaxMessagesPerConv);
                    }

                    SavedConversation sc = new SavedConversation();
                    sc.id = convId;
                    sc.title = string.IsNullOrEmpty(title) ? convId.Substring(0, 8) : title;
                    sc.updatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    sc.messages = trimmed;
                    all.Insert(0, sc);

                    if (all.Count > MaxConversations)
                    {
                        all.RemoveRange(MaxConversations, all.Count - MaxConversations);
                    }

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    string json = ser.Serialize(all);
                    string tmp = StorePath + ".tmp";
                    File.WriteAllText(tmp, json, Encoding.UTF8);
                    if (File.Exists(StorePath)) File.Replace(tmp, StorePath, null);
                    else File.Move(tmp, StorePath);
                }
                catch { }
            }
        }

        public static List<CliConversationEntry> QueryCliConversations(string agyExe)
        {
            List<CliConversationEntry> results = new List<CliConversationEntry>();
            if (string.IsNullOrEmpty(agyExe) || !File.Exists(agyExe)) return results;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(agyExe, "conversations list");
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                using (Process proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(3500);
                    if (string.IsNullOrEmpty(stdout)) return results;
                    Regex rx = new Regex(@"^([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\S+\s+\S+\s+(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2})\s+\S+\s*(.*)$");
                    string[] lines = stdout.Replace("\r\n", "\n").Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i].Trim();
                        Match m = rx.Match(ln);
                        if (m.Success)
                        {
                            CliConversationEntry e = new CliConversationEntry();
                            e.Id = m.Groups[1].Value;
                            e.Modified = m.Groups[2].Value;
                            e.Title = m.Groups[3].Value.Trim();
                            if (string.IsNullOrEmpty(e.Title)) e.Title = e.Id.Substring(0, 8);
                            results.Add(e);
                        }
                    }
                }
            }
            catch { }
            results.Sort(delegate(CliConversationEntry a, CliConversationEntry b)
            {
                return string.Compare(b.Modified, a.Modified, StringComparison.Ordinal);
            });
            return results;
        }
    }

    // RichEdit-based input box: dark IME composition (no white box!) + native faint placeholder that vanishes on first keystroke or IME start
    internal class CaretTextBox : RichTextBox
    {
        private const int WM_PAINT = 0x000F;
        private const int WM_IME_STARTCOMPOSITION = 0x010D;
        private const int WM_IME_ENDCOMPOSITION = 0x010E;
        private const int WM_IME_COMPOSITION = 0x010F;
        private bool _imeComposing = false;
        private string _placeholder = "消息";
        private Color _placeholderColor = Color.FromArgb(124, 118, 146);

        public CaretTextBox()
        {
            BorderStyle = BorderStyle.None;
            ScrollBars = RichTextBoxScrollBars.None;
            DetectUrls = false;
            AcceptsTab = false;
            WordWrap = true;
            Multiline = true;
            ShortcutsEnabled = true;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_IME_STARTCOMPOSITION || m.Msg == WM_IME_COMPOSITION)
            {
                if (!_imeComposing)
                {
                    _imeComposing = true;
                    Invalidate();
                }
            }
            else if (m.Msg == WM_IME_ENDCOMPOSITION)
            {
                _imeComposing = false;
                Invalidate();
            }

            base.WndProc(ref m);

            if (m.Msg == NativeMethods.WM_SETFOCUS && IsHandleCreated)
            {
                int caretH = Math.Max(14, Font.Height);
                NativeMethods.CreateCaret(Handle, IntPtr.Zero, 2, caretH);
                NativeMethods.ShowCaret(Handle);
                Invalidate();
            }
            else if (m.Msg == WM_PAINT && IsHandleCreated && TextLength == 0 && !_imeComposing)
            {
                try
                {
                    using (Graphics g = Graphics.FromHwnd(Handle))
                    {
                        TextRenderer.DrawText(
                            g,
                            _placeholder,
                            Font,
                            new Point(4, 1),
                            _placeholderColor,
                            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                }
                catch { }
            }
        }
    }

    // Owner-drawn rounded chat bubble stream (Muse-style stacked bubbles + smooth wheel scroll + zero ugly white scrollbar!)
    internal class ChatBubbleView : Control
    {
        private List<ChatBubbleItem> _items = new List<ChatBubbleItem>();
        private Font _msgFont;
        private Font _metaFont;
        private int _scrollY = 0;
        private int _contentH = 0;
        private bool _isTyping = false;
        private int _typingPhase = 0;
        private System.Windows.Forms.Timer _typingTimer;
        private ContextMenuStrip _copyMenu;
        private ChatBubbleItem _contextItem = null;

        private static readonly Color BgCanvas = Color.FromArgb(21, 21, 27);
        private static readonly Color UserBubble = Color.FromArgb(98, 68, 192);
        private static readonly Color BotBubble = Color.FromArgb(39, 37, 49);
        private static readonly Color NoticeBubble = Color.FromArgb(46, 38, 66);
        private static readonly Color NoticeBorder = Color.FromArgb(118, 92, 196);
        private static readonly Color TextUser = Color.FromArgb(255, 255, 255);
        private static readonly Color TextBot = Color.FromArgb(240, 236, 255);
        private static readonly Color TextNotice = Color.FromArgb(214, 198, 255);
        private static readonly Color TextMeta = Color.FromArgb(132, 124, 154);
        private static readonly Color ToolBubble = Color.FromArgb(30, 28, 40);
        private static readonly Color TextTool = Color.FromArgb(166, 152, 208);
        private static readonly Color PermCardBg = Color.FromArgb(40, 34, 60);
        private static readonly Color PermBorder = Color.FromArgb(134, 102, 232);
        private static readonly Color AllowBg = Color.FromArgb(116, 82, 234);
        private static readonly Color AllowHover = Color.FromArgb(142, 108, 255);
        private static readonly Color DenyBg = Color.FromArgb(58, 52, 76);
        private static readonly Color DenyHover = Color.FromArgb(78, 70, 102);

        private ChatBubbleItem _streamingItem = null;
        private ChatBubbleItem _hoverBtnItem = null;
        private bool _hoverIsAllow = false;
        private Font _btnFont;
        private Font _toolFont;

        public Action<AcpPermissionRequest, bool> OnPermissionDecision;

        public ChatBubbleView()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = BgCanvas;
            _msgFont = new Font("Microsoft YaHei UI", 9.6f, FontStyle.Regular);
            _metaFont = new Font("Microsoft YaHei UI", 7.6f, FontStyle.Regular);
            _btnFont = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
            _toolFont = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Regular);

            _typingTimer = new System.Windows.Forms.Timer();
            _typingTimer.Interval = 320;
            _typingTimer.Tick += delegate
            {
                if (_isTyping)
                {
                    _typingPhase = (_typingPhase + 1) % 3;
                    Invalidate();
                }
            };

            _copyMenu = new ContextMenuStrip();
            _copyMenu.Renderer = new DarkAgyMenuRenderer();
            _copyMenu.Font = new Font("Microsoft YaHei UI", 8.8f);
            _copyMenu.ShowImageMargin = false;
            ToolStripMenuItem miCopyOne = new ToolStripMenuItem("复制这条消息");
            miCopyOne.Click += delegate
            {
                if (_contextItem != null && !string.IsNullOrEmpty(_contextItem.Text))
                {
                    try { Clipboard.SetText(_contextItem.Text); } catch { }
                }
            };
            ToolStripMenuItem miCopyAll = new ToolStripMenuItem("复制全部对话");
            miCopyAll.Click += delegate
            {
                if (_items.Count == 0) return;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < _items.Count; i++)
                {
                    ChatBubbleItem it = _items[i];
                    string tag = it.Role == ChatRole.User ? "你：" : (it.Role == ChatRole.Assistant ? "AGY：" : "提示：");
                    sb.AppendLine(tag + it.Text);
                }
                try { Clipboard.SetText(sb.ToString().TrimEnd()); } catch { }
            };
            _copyMenu.Items.Add(miCopyOne);
            _copyMenu.Items.Add(miCopyAll);
        }

        public bool HasMessages { get { return _items.Count > 0 || _isTyping; } }

        public void ClearMessages()
        {
            _items.Clear();
            _streamingItem = null;
            _hoverBtnItem = null;
            _scrollY = 0;
            _contentH = 0;
            _isTyping = false;
            _typingTimer.Stop();
            Invalidate();
        }

        public void AppendStreamText(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            if (_isTyping)
            {
                _isTyping = false;
                _typingTimer.Stop();
            }
            if (_streamingItem == null)
            {
                _streamingItem = new ChatBubbleItem();
                _streamingItem.Role = ChatRole.Assistant;
                _streamingItem.Text = delta;
                _items.Add(_streamingItem);
            }
            else
            {
                _streamingItem.Text += delta;
            }
            RelayoutAndScrollBottom();
        }

        public string FinalizeStream(string meta)
        {
            if (_streamingItem == null) return "";
            string fullText = (_streamingItem.Text ?? "").Trim();
            int idx = _items.IndexOf(_streamingItem);
            _streamingItem = null;
            if (idx >= 0) _items.RemoveAt(idx);
            if (!string.IsNullOrEmpty(fullText))
            {
                AddAssistantParagraphs(fullText, meta);
            }
            else
            {
                RelayoutAndScrollBottom();
            }
            return fullText;
        }

        public void UpsertToolCall(string toolCallId, string name, string title, string status)
        {
            string icon = status == "completed" ? "✓" : (status == "failed" ? "×" : "⚡");
            string summary = name;
            if (!string.IsNullOrEmpty(title) && title != name)
            {
                string t = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (t.Length > 34) t = t.Substring(0, 34) + "…";
                summary = name + " · " + t;
            }
            string display = icon + " " + summary;

            if (!string.IsNullOrEmpty(toolCallId))
            {
                for (int i = _items.Count - 1; i >= 0; i--)
                {
                    if (_items[i].Role == ChatRole.Tool && _items[i].ToolCallId == toolCallId)
                    {
                        _items[i].Text = display;
                        RelayoutAndScrollBottom();
                        return;
                    }
                }
            }

            // Insert before active streaming assistant bubble if present so order stays natural
            ChatBubbleItem item = new ChatBubbleItem();
            item.Role = ChatRole.Tool;
            item.ToolCallId = toolCallId;
            item.Text = display;
            if (_streamingItem != null)
            {
                int si = _items.IndexOf(_streamingItem);
                if (si >= 0) _items.Insert(si, item);
                else _items.Add(item);
            }
            else
            {
                _items.Add(item);
            }
            RelayoutAndScrollBottom();
        }

        public void AddPermissionCard(AcpPermissionRequest req)
        {
            if (req == null) return;
            if (_isTyping)
            {
                _isTyping = false;
                _typingTimer.Stop();
            }
            string detail = string.IsNullOrEmpty(req.Detail) ? req.Title : req.Detail;
            if (!string.IsNullOrEmpty(detail))
            {
                detail = detail.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (detail.Length > 120) detail = detail.Substring(0, 120) + "…";
            }
            ChatBubbleItem item = new ChatBubbleItem();
            item.Role = ChatRole.Permission;
            item.PermReq = req;
            item.PermState = "pending";
            item.Text = "需要授权：" + req.ToolName + (string.IsNullOrEmpty(detail) ? "" : ("\n" + detail));
            _items.Add(item);
            RelayoutAndScrollBottom();
        }

        public void ResolvePendingPermissions(string state)
        {
            bool changed = false;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Role == ChatRole.Permission && _items[i].PermState == "pending")
                {
                    _items[i].PermState = state;
                    string prefix = state == "allowed" ? "已允许 · " : "已拒绝 · ";
                    _items[i].Text = prefix + (_items[i].PermReq != null ? _items[i].PermReq.ToolName : "工具");
                    changed = true;
                }
            }
            if (changed) RelayoutAndScrollBottom();
        }

        public void SetTyping(bool typing)
        {
            _isTyping = typing;
            if (typing)
            {
                _typingPhase = 0;
                _typingTimer.Start();
            }
            else
            {
                _typingTimer.Stop();
            }
            RelayoutAndScrollBottom();
        }

        public void AddUserMessage(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            ChatBubbleItem item = new ChatBubbleItem();
            item.Role = ChatRole.User;
            item.Text = text.Trim();
            _items.Add(item);
            RelayoutAndScrollBottom();
        }

        public void AddAssistantParagraphs(string text, string meta)
        {
            if (string.IsNullOrEmpty(text)) return;
            // Split into crisp Muse-style stacked bubbles per paragraph!
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            string[] rawParas = normalized.Split(new string[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
            List<string> paras = new List<string>();
            for (int i = 0; i < rawParas.Length; i++)
            {
                string p = rawParas[i].Trim();
                if (!string.IsNullOrEmpty(p)) paras.Add(p);
            }
            if (paras.Count == 0) paras.Add(normalized);

            for (int i = 0; i < paras.Count; i++)
            {
                ChatBubbleItem item = new ChatBubbleItem();
                item.Role = ChatRole.Assistant;
                item.Text = paras[i];
                if (i == paras.Count - 1 && !string.IsNullOrEmpty(meta)) item.Meta = meta;
                _items.Add(item);
            }
            RelayoutAndScrollBottom();
        }

        public void AddNotice(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            ChatBubbleItem item = new ChatBubbleItem();
            item.Role = ChatRole.Notice;
            item.Text = text.Trim();
            _items.Add(item);
            RelayoutAndScrollBottom();
        }

        public List<SavedChatMessage> ExportMessages()
        {
            List<SavedChatMessage> outList = new List<SavedChatMessage>();
            for (int i = 0; i < _items.Count; i++)
            {
                ChatBubbleItem it = _items[i];
                if (it.Role == ChatRole.Tool || it.Role == ChatRole.Permission) continue;
                SavedChatMessage m = new SavedChatMessage();
                m.role = it.Role == ChatRole.User ? "user" : (it.Role == ChatRole.Assistant ? "assistant" : "notice");
                m.text = it.Text;
                m.meta = it.Meta;
                outList.Add(m);
            }
            return outList;
        }

        public void LoadMessages(List<SavedChatMessage> saved)
        {
            _items.Clear();
            _scrollY = 0;
            _isTyping = false;
            _typingTimer.Stop();
            if (saved != null)
            {
                for (int i = 0; i < saved.Count; i++)
                {
                    SavedChatMessage m = saved[i];
                    if (m == null || string.IsNullOrEmpty(m.text)) continue;
                    ChatBubbleItem item = new ChatBubbleItem();
                    item.Role = m.role == "user" ? ChatRole.User : (m.role == "assistant" ? ChatRole.Assistant : ChatRole.Notice);
                    item.Text = m.text;
                    item.Meta = m.meta;
                    _items.Add(item);
                }
            }
            RelayoutAndScrollBottom();
        }

        private void RelayoutAndScrollBottom()
        {
            Relayout();
            int maxScroll = Math.Max(0, _contentH - Height);
            _scrollY = maxScroll;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout();
            int maxScroll = Math.Max(0, _contentH - Height);
            if (_scrollY > maxScroll) _scrollY = maxScroll;
            Invalidate();
        }

        private void Relayout()
        {
            if (Width <= 40) return;
            int padSide = 12;
            int padTop = 8;
            int gapSame = 6;
            int gapSwitch = 12;
            int y = padTop;
            int maxUserW = (int)(Width * 0.72);
            int maxBotW = (int)(Width * 0.84);
            int maxNoticeW = (int)(Width * 0.90);
            int bPadX = 13;
            int bPadY = 8;

            TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;

            for (int i = 0; i < _items.Count; i++)
            {
                ChatBubbleItem it = _items[i];
                it.AllowBtnRect = Rectangle.Empty;
                it.DenyBtnRect = Rectangle.Empty;
                if (i > 0)
                {
                    y += (_items[i - 1].Role == it.Role) ? gapSame : gapSwitch;
                }
                if (it.Role == ChatRole.Tool)
                {
                    Size tm = TextRenderer.MeasureText(it.Text, _toolFont, new Size(maxNoticeW - 20, 999), flags);
                    int tw = Math.Min(maxNoticeW, Math.Max(60, tm.Width + 20));
                    int th = tm.Height + 10;
                    it.Bounds = new Rectangle(padSide, y, tw, th);
                    y += th;
                    continue;
                }
                if (it.Role == ChatRole.Permission)
                {
                    int pw = maxNoticeW;
                    Size pm = TextRenderer.MeasureText(it.Text, it.PermState == "pending" ? _msgFont : _toolFont, new Size(pw - 26, 999), flags);
                    if (it.PermState == "pending")
                    {
                        int ph = pm.Height + 52;
                        it.Bounds = new Rectangle(padSide, y, pw, ph);
                        it.AllowBtnRect = new Rectangle(padSide + 13, y + pm.Height + 16, 72, 26);
                        it.DenyBtnRect = new Rectangle(padSide + 93, y + pm.Height + 16, 72, 26);
                        y += ph;
                    }
                    else
                    {
                        int rw = Math.Min(maxNoticeW, Math.Max(70, pm.Width + 20));
                        int rh = pm.Height + 10;
                        it.Bounds = new Rectangle(padSide, y, rw, rh);
                        y += rh;
                    }
                    continue;
                }

                int maxW = it.Role == ChatRole.User ? maxUserW : (it.Role == ChatRole.Notice ? maxNoticeW : maxBotW);
                Size measured = TextRenderer.MeasureText(it.Text, _msgFont, new Size(Math.Max(40, maxW - bPadX * 2), 9999), flags);
                int bw = Math.Min(maxW, Math.Max(36, measured.Width + bPadX * 2 + 2));
                int bh = measured.Height + bPadY * 2;
                int bx = it.Role == ChatRole.User ? (Width - padSide - bw) : padSide;
                it.Bounds = new Rectangle(bx, y, bw, bh);
                y += bh;
                if (!string.IsNullOrEmpty(it.Meta))
                {
                    y += 15;
                }
            }

            if (_isTyping)
            {
                if (_items.Count > 0) y += gapSwitch;
                y += 34;
            }

            _contentH = y + 10;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int maxScroll = Math.Max(0, _contentH - Height);
            if (maxScroll <= 0) return;
            _scrollY -= e.Delta / 3;
            if (_scrollY < 0) _scrollY = 0;
            if (_scrollY > maxScroll) _scrollY = maxScroll;
            Invalidate();
        }

        private bool HitTestPermButton(Point clientPt, out ChatBubbleItem hitItem, out bool isAllow)
        {
            hitItem = null;
            isAllow = false;
            Point docPt = new Point(clientPt.X, clientPt.Y + _scrollY);
            for (int i = 0; i < _items.Count; i++)
            {
                ChatBubbleItem it = _items[i];
                if (it.Role != ChatRole.Permission || it.PermState != "pending") continue;
                if (it.AllowBtnRect.Contains(docPt)) { hitItem = it; isAllow = true; return true; }
                if (it.DenyBtnRect.Contains(docPt)) { hitItem = it; isAllow = false; return true; }
            }
            return false;
        }

        public bool IsPointOverPermButton(Point clientPt)
        {
            ChatBubbleItem dummy;
            bool allow;
            return HitTestPermButton(clientPt, out dummy, out allow);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ChatBubbleItem hit;
            bool isAllow;
            HitTestPermButton(e.Location, out hit, out isAllow);
            if (hit != _hoverBtnItem || isAllow != _hoverIsAllow)
            {
                _hoverBtnItem = hit;
                _hoverIsAllow = isAllow;
                Cursor = hit != null ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                ChatBubbleItem hit;
                bool isAllow;
                if (HitTestPermButton(e.Location, out hit, out isAllow) && hit.PermReq != null)
                {
                    hit.PermState = isAllow ? "allowed" : "denied";
                    hit.Text = (isAllow ? "已允许 · " : "已拒绝 · ") + hit.PermReq.ToolName;
                    _hoverBtnItem = null;
                    Cursor = Cursors.Default;
                    RelayoutAndScrollBottom();
                    if (OnPermissionDecision != null) OnPermissionDecision(hit.PermReq, isAllow);
                    return;
                }
            }
            if (e.Button == MouseButtons.Right && _items.Count > 0)
            {
                _contextItem = null;
                Point pt = new Point(e.X, e.Y + _scrollY);
                for (int i = 0; i < _items.Count; i++)
                {
                    if (_items[i].Bounds.Contains(pt))
                    {
                        _contextItem = _items[i];
                        break;
                    }
                }
                _copyMenu.Items[0].Enabled = (_contextItem != null);
                _copyMenu.Show(this, e.Location);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BgCanvas);

            TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;

            for (int i = 0; i < _items.Count; i++)
            {
                ChatBubbleItem it = _items[i];
                Rectangle r = new Rectangle(it.Bounds.X, it.Bounds.Y - _scrollY, it.Bounds.Width, it.Bounds.Height);
                if (r.Bottom < -20 || r.Top > Height + 20) continue;

                if (it.Role == ChatRole.Tool || (it.Role == ChatRole.Permission && it.PermState != "pending"))
                {
                    using (GraphicsPath gp = BubbleWindow.RoundedRect(r, 10))
                    using (SolidBrush br = new SolidBrush(ToolBubble))
                    {
                        g.FillPath(br, gp);
                    }
                    Rectangle tr = new Rectangle(r.X + 10, r.Y + 5, r.Width - 18, r.Height - 8);
                    Color tcol = it.Role == ChatRole.Permission
                        ? (it.PermState == "allowed" ? Color.FromArgb(148, 224, 178) : Color.FromArgb(228, 152, 168))
                        : TextTool;
                    TextRenderer.DrawText(g, it.Text, _toolFont, tr, tcol, flags);
                    continue;
                }

                if (it.Role == ChatRole.Permission)
                {
                    using (GraphicsPath gp = BubbleWindow.RoundedRect(r, 14))
                    {
                        using (SolidBrush br = new SolidBrush(PermCardBg))
                        {
                            g.FillPath(br, gp);
                        }
                        using (Pen pen = new Pen(Color.FromArgb(190, PermBorder.R, PermBorder.G, PermBorder.B), 1.3f))
                        {
                            g.DrawPath(pen, gp);
                        }
                    }
                    Rectangle pr = new Rectangle(r.X + 13, r.Y + 9, r.Width - 26, r.Height - 48);
                    TextRenderer.DrawText(g, it.Text, _msgFont, pr, TextNotice, flags);

                    Rectangle allowR = new Rectangle(it.AllowBtnRect.X, it.AllowBtnRect.Y - _scrollY, it.AllowBtnRect.Width, it.AllowBtnRect.Height);
                    Rectangle denyR = new Rectangle(it.DenyBtnRect.X, it.DenyBtnRect.Y - _scrollY, it.DenyBtnRect.Width, it.DenyBtnRect.Height);
                    bool hAllow = (_hoverBtnItem == it && _hoverIsAllow);
                    bool hDeny = (_hoverBtnItem == it && !_hoverIsAllow);

                    using (GraphicsPath agp = BubbleWindow.RoundedRect(allowR, 10))
                    using (SolidBrush abr = new SolidBrush(hAllow ? AllowHover : AllowBg))
                    {
                        g.FillPath(abr, agp);
                    }
                    TextRenderer.DrawText(g, "允许", _btnFont, allowR, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    using (GraphicsPath dgp = BubbleWindow.RoundedRect(denyR, 10))
                    using (SolidBrush dbr = new SolidBrush(hDeny ? DenyHover : DenyBg))
                    {
                        g.FillPath(dbr, dgp);
                    }
                    TextRenderer.DrawText(g, "拒绝", _btnFont, denyR, TextNotice, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    continue;
                }

                Color fill = it.Role == ChatRole.User ? UserBubble : (it.Role == ChatRole.Notice ? NoticeBubble : BotBubble);
                Color fg = it.Role == ChatRole.User ? TextUser : (it.Role == ChatRole.Notice ? TextNotice : TextBot);

                using (GraphicsPath gp = BubbleWindow.RoundedRect(r, Math.Min(15, r.Height / 2)))
                {
                    using (SolidBrush br = new SolidBrush(fill))
                    {
                        g.FillPath(br, gp);
                    }
                    if (it.Role == ChatRole.Notice)
                    {
                        using (Pen pen = new Pen(Color.FromArgb(140, NoticeBorder.R, NoticeBorder.G, NoticeBorder.B), 1.1f))
                        {
                            g.DrawPath(pen, gp);
                        }
                    }
                }

                Rectangle textR = new Rectangle(r.X + 13, r.Y + 8, r.Width - 24, r.Height - 14);
                TextRenderer.DrawText(g, it.Text, _msgFont, textR, fg, flags);

                if (!string.IsNullOrEmpty(it.Meta))
                {
                    Rectangle metaR = new Rectangle(r.X + 6, r.Bottom + 2, 160, 14);
                    TextRenderer.DrawText(g, it.Meta, _metaFont, metaR, TextMeta, TextFormatFlags.NoPrefix);
                }
            }

            if (_isTyping)
            {
                int ty = _contentH - 44 - _scrollY;
                Rectangle tr = new Rectangle(12, ty, 58, 32);
                using (GraphicsPath gp = BubbleWindow.RoundedRect(tr, 15))
                using (SolidBrush br = new SolidBrush(BotBubble))
                {
                    g.FillPath(br, gp);
                }
                for (int d = 0; d < 3; d++)
                {
                    int alpha = (d == _typingPhase) ? 245 : 95;
                    float dy = (d == _typingPhase) ? -1.5f : 0f;
                    using (SolidBrush dot = new SolidBrush(Color.FromArgb(alpha, 178, 148, 255)))
                    {
                        g.FillEllipse(dot, tr.X + 14 + d * 12, tr.Y + 13 + dy, 6, 6);
                    }
                }
            }

            // Ultra-thin dark violet pill scrollbar only when overflowing
            int maxScroll = Math.Max(0, _contentH - Height);
            if (maxScroll > 0)
            {
                int trackH = Height - 12;
                int thumbH = Math.Max(26, (int)((double)Height / _contentH * trackH));
                int thumbY = 6 + (int)((double)_scrollY / maxScroll * (trackH - thumbH));
                Rectangle thumb = new Rectangle(Width - 6, thumbY, 4, thumbH);
                using (GraphicsPath gp = BubbleWindow.RoundedRect(thumb, 2))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(120, 138, 114, 212)))
                {
                    g.FillPath(br, gp);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_typingTimer != null) { _typingTimer.Stop(); _typingTimer.Dispose(); _typingTimer = null; }
                if (_copyMenu != null) { _copyMenu.Dispose(); _copyMenu = null; }
                if (_msgFont != null) { _msgFont.Dispose(); _msgFont = null; }
                if (_metaFont != null) { _metaFont.Dispose(); _metaFont = null; }
                if (_btnFont != null) { _btnFont.Dispose(); _btnFont = null; }
                if (_toolFont != null) { _toolFont.Dispose(); _toolFont = null; }
            }
            base.Dispose(disposing);
        }
    }

    // Dark violet popup menu renderer matching the Muse-style floating card
    internal class DarkAgyColorTable : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(36, 34, 46);
        private static readonly Color Border = Color.FromArgb(116, 86, 206);
        private static readonly Color Hover = Color.FromArgb(62, 52, 92);
        private static readonly Color Sep = Color.FromArgb(68, 60, 88);
        private static readonly Color CheckBg = Color.FromArgb(128, 92, 248);

        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Border; } }
        public override Color MenuItemBorder { get { return Border; } }
        public override Color MenuItemSelected { get { return Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
        public override Color SeparatorDark { get { return Sep; } }
        public override Color SeparatorLight { get { return Bg; } }
        public override Color CheckBackground { get { return CheckBg; } }
        public override Color CheckSelectedBackground { get { return CheckBg; } }
        public override Color CheckPressedBackground { get { return CheckBg; } }
    }

    internal class DarkAgyMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkAgyMenuRenderer() : base(new DarkAgyColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(242, 238, 255) : Color.FromArgb(140, 132, 162);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(196, 174, 252);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = new Rectangle(e.ImageRectangle.Left, e.ImageRectangle.Top, e.ImageRectangle.Width, e.ImageRectangle.Height);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(128, 92, 248)))
            using (GraphicsPath gp = BubbleWindow.RoundedRect(r, 4))
            {
                e.Graphics.FillPath(bg, gp);
            }
            using (Pen check = new Pen(Color.White, 1.9f))
            {
                check.StartCap = LineCap.Round;
                check.EndCap = LineCap.Round;
                e.Graphics.DrawLines(check, new Point[] {
                    new Point(r.Left + 4, r.Top + r.Height / 2),
                    new Point(r.Left + r.Width / 2 - 1, r.Bottom - 5),
                    new Point(r.Right - 4, r.Top + 5)
                });
            }
        }
    }

    // Crisp per-pixel alpha circular avatar ALWAYS owned strictly above AgyChatWindow in Z-order!
    internal class AvatarBadgeWindow : Form
    {
        private Bitmap _badgeBmp;
        private bool _presented = false;
        private bool _dragging = false;
        private Point _dragStartMouse;
        private Action<int, int> _onDragMove;
        private Func<bool> _canDrag;

        public AvatarBadgeWindow(Action<int, int> onDragMove, Func<bool> canDrag)
        {
            _onDragMove = onDragMove;
            _canDrag = canDrag;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Size = new Size(60, 60);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                cp.Style = NativeMethods.WS_POPUP;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void SetAvatar(Bitmap sprite)
        {
            if (_badgeBmp != null) { _badgeBmp.Dispose(); _badgeBmp = null; }
            int sz = 60;
            _badgeBmp = new Bitmap(sz, sz, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_badgeBmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                using (GraphicsPath sh = new GraphicsPath())
                {
                    sh.AddEllipse(4, 6, 52, 52);
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(95, 20, 12, 46)))
                    {
                        g.FillPath(sb, sh);
                    }
                }

                Rectangle circle = new Rectangle(5, 4, 50, 50);
                using (GraphicsPath clip = new GraphicsPath())
                {
                    clip.AddEllipse(circle);
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        circle, Color.FromArgb(255, 242, 234, 255), Color.FromArgb(255, 212, 194, 252), LinearGradientMode.Vertical))
                    {
                        g.FillPath(bg, clip);
                    }

                    if (sprite != null)
                    {
                        GraphicsState st = g.Save();
                        g.SetClip(clip);
                        int cropSize = (int)(sprite.Width * 0.90);
                        int sx = (sprite.Width - cropSize) / 2;
                        int sy = (int)(sprite.Height * 0.04);
                        if (sy + cropSize > sprite.Height) sy = Math.Max(0, sprite.Height - cropSize);
                        g.DrawImage(sprite, circle, new Rectangle(sx, sy, cropSize, cropSize), GraphicsUnit.Pixel);
                        g.Restore(st);
                    }

                    using (Pen ring = new Pen(Color.FromArgb(255, 138, 102, 246), 2.5f))
                    {
                        g.DrawPath(ring, clip);
                    }
                }
            }
            _presented = false;
            if (Visible && IsHandleCreated) Present(Left, Top);
        }

        public void MoveTo(int x, int y)
        {
            if (_badgeBmp == null || !IsHandleCreated) return;
            if (!_presented)
            {
                Present(x, y);
                return;
            }
            NativeMethods.SetWindowPos(
                Handle,
                IntPtr.Zero,
                x, y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        private void Present(int x, int y)
        {
            if (_badgeBmp == null || !IsHandleCreated) return;
            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero;
            IntPtr old = IntPtr.Zero;
            try
            {
                hBmp = _badgeBmp.GetHbitmap(Color.FromArgb(0));
                old = NativeMethods.SelectObject(memDc, hBmp);
                NativeMethods.SIZE sz = new NativeMethods.SIZE(_badgeBmp.Width, _badgeBmp.Height);
                NativeMethods.POINT src = new NativeMethods.POINT(0, 0);
                NativeMethods.POINT dst = new NativeMethods.POINT(x, y);
                NativeMethods.BLENDFUNCTION bf = new NativeMethods.BLENDFUNCTION();
                bf.BlendOp = NativeMethods.AC_SRC_OVER;
                bf.SourceConstantAlpha = 255;
                bf.AlphaFormat = NativeMethods.AC_SRC_ALPHA;
                NativeMethods.UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, memDc, ref src, 0, ref bf, NativeMethods.ULW_ALPHA);
                _presented = true;
            }
            finally
            {
                if (hBmp != IntPtr.Zero) { NativeMethods.SelectObject(memDc, old); NativeMethods.DeleteObject(hBmp); }
                NativeMethods.DeleteDC(memDc);
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && (_canDrag == null || _canDrag()))
            {
                _dragging = true;
                _dragStartMouse = Cursor.Position;
                Capture = true;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Cursor = (_canDrag == null || _canDrag()) ? Cursors.SizeAll : Cursors.Default;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && _onDragMove != null)
            {
                Point cur = Cursor.Position;
                _onDragMove(cur.X - _dragStartMouse.X, cur.Y - _dragStartMouse.Y);
                _dragStartMouse = cur;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
            Capture = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _badgeBmp != null) { _badgeBmp.Dispose(); _badgeBmp = null; }
            base.Dispose(disposing);
        }
    }

    // Muse-style sleek obsidian + starry violet floating chat card for Antigravity (agy)!
    internal class AgyChatWindow : Form
    {
        private PetConfig _cfg;
        private Action<bool> _onThinkingChanged;
        private Action<string> _onReplyReady;
        private Action _onOpenDesktop;
        private Action _onConfigChanged;

        private AvatarBadgeWindow _badge;
        private ChatBubbleView _bubbleView;
        private CaretTextBox _txtInput;
        private Panel _btnClose;
        private Panel _btnSettings;
        private Panel _btnSend;
        private bool _hoverClose = false;
        private bool _hoverSettings = false;
        private bool _hoverSend = false;
        private bool _inputFocused = false;

        private ContextMenuStrip _settingsMenu;
        private ToolStripMenuItem _miHistoryMenu;
        private ToolStripMenuItem _miResumeCli;
        private ToolStripMenuItem _miModelHelium, _miModelHydrogen, _miModelAuto;
        private ToolStripMenuItem _miEffLow, _miEffMed, _miEffHigh, _miEffXHigh;
        private List<CliConversationEntry> _cachedCliList = new List<CliConversationEntry>();
        private int _cliRefreshInFlight = 0;

        private string _conversationId = null;
        private AcpClient _acp = null;
        private volatile bool _isRunning = false;
        private bool _expanded = false;
        private bool _draggingCard = false;
        private Point _dragStartMouse;
        private Point _dragStartForm;

        private const int CardWidth = 440;
        private const int CompactHeight = 114;
        private const int ExpandedHeight = 456;
        private const int CornerRadius = 22;

        // Sleek Muse obsidian palette with starry purple accent
        private static readonly Color BgCard = Color.FromArgb(21, 21, 27);
        private static readonly Color BgComposer = Color.FromArgb(35, 34, 44);
        private static readonly Color ComposerBorder = Color.FromArgb(62, 56, 82);
        private static readonly Color ComposerBorderFocus = Color.FromArgb(118, 92, 210);
        private static readonly Color BorderViolet = Color.FromArgb(112, 84, 198);
        private static readonly Color AccentPurple = Color.FromArgb(128, 92, 248);
        private static readonly Color AccentPurpleHover = Color.FromArgb(152, 118, 255);
        private static readonly Color PillBg = Color.FromArgb(44, 42, 56);
        private static readonly Color PillHover = Color.FromArgb(64, 58, 84);
        private static readonly Color StopRed = Color.FromArgb(224, 96, 118);
        private static readonly Color TextMain = Color.FromArgb(242, 238, 255);
        private static readonly Color TextMuted = Color.FromArgb(156, 148, 178);

        public bool IsThinking { get { return _isRunning; } }

        public AgyChatWindow(PetConfig cfg, Bitmap avatarSprite, Action<bool> onThinkingChanged, Action<string> onReplyReady, Action onOpenDesktop, Action onConfigChanged)
        {
            _cfg = cfg;
            _onThinkingChanged = onThinkingChanged;
            _onReplyReady = onReplyReady;
            _onOpenDesktop = onOpenDesktop;
            _onConfigChanged = onConfigChanged;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(CardWidth, CompactHeight);
            BackColor = BgComposer;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            DoubleBuffered = true;

            _badge = new AvatarBadgeWindow(delegate(int dx, int dy)
            {
                if (_cfg.AttachChatToPet) return;
                Location = new Point(Left + dx, Top + dy);
                SyncBadgePosition();
            }, delegate { return !_cfg.AttachChatToPet; });
            _badge.SetAvatar(avatarSprite);

            BuildUI();
            BuildSettingsMenu();
            ApplyRoundedRegion();
            UpdateHeaderText();
            LocationChanged += delegate { SyncBadgePosition(); };
            VisibleChanged += delegate
            {
                if (Visible)
                {
                    if (!_badge.Visible)
                    {
                        if (_badge.Owner != this) _badge.Show(this);
                        else _badge.Show();
                    }
                    SyncBadgePosition();
                }
                else
                {
                    if (_badge.Visible) _badge.Hide();
                }
            };
        }

        public void SetAvatarSprite(Bitmap sprite)
        {
            if (_badge != null && !_badge.IsDisposed) _badge.SetAvatar(sprite);
        }

        private void ApplyRoundedRegion()
        {
            using (GraphicsPath gp = BubbleWindow.RoundedRect(new Rectangle(0, 0, Width, Height), CornerRadius))
            {
                Region = new Region(gp);
            }
        }

        private void SyncBadgePosition()
        {
            if (_badge != null && !_badge.IsDisposed && Visible)
            {
                int bx = Left + (Width - _badge.Width) / 2;
                int by = Top - 30;
                _badge.MoveTo(bx, by);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRoundedRegion();
            SyncBadgePosition();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            SyncBadgePosition();
            if (Visible && _txtInput != null && !_txtInput.IsDisposed && !_txtInput.Focused)
            {
                _txtInput.Focus();
            }
        }

        private Rectangle GetComposerRect()
        {
            return new Rectangle(12, Height - 108, CardWidth - 24, 96);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (_expanded)
            {
                g.Clear(BgCard);
                // Inset rounded composer card (just like Muse!)
                Rectangle comp = GetComposerRect();
                using (GraphicsPath cgp = BubbleWindow.RoundedRect(comp, 16))
                {
                    using (SolidBrush br = new SolidBrush(BgComposer))
                    {
                        g.FillPath(br, cgp);
                    }
                    Color cBorder = _inputFocused ? ComposerBorderFocus : ComposerBorder;
                    using (Pen pen = new Pen(cBorder, 1.2f))
                    {
                        g.DrawPath(pen, cgp);
                    }
                }
            }
            else
            {
                g.Clear(BgComposer);
            }

            // Outer sleek violet rim
            using (GraphicsPath gp = BubbleWindow.RoundedRect(new Rectangle(1, 1, Width - 3, Height - 3), CornerRadius - 1))
            using (Pen border = new Pen(Color.FromArgb(145, BorderViolet.R, BorderViolet.G, BorderViolet.B), 1.5f))
            {
                g.DrawPath(border, gp);
            }
        }

        private void BuildUI()
        {
            MouseDown += CardMouseDown;
            MouseMove += CardMouseMove;
            MouseUp += CardMouseUp;

            // Sleek circular top-left close button (matching Muse!)
            _btnClose = new Panel();
            _btnClose.Location = new Point(14, 10);
            _btnClose.Size = new Size(28, 28);
            _btnClose.BackColor = BgCard;
            _btnClose.Cursor = Cursors.Hand;
            _btnClose.Visible = false;
            _btnClose.Paint += PaintCloseButton;
            _btnClose.MouseEnter += delegate { _hoverClose = true; _btnClose.Invalidate(); };
            _btnClose.MouseLeave += delegate { _hoverClose = false; _btnClose.Invalidate(); };
            _btnClose.Click += delegate { Hide(); };
            Controls.Add(_btnClose);

            // Sleek owner-drawn rounded chat bubble stream (hidden in compact pill mode)
            _bubbleView = new ChatBubbleView();
            _bubbleView.Location = new Point(10, 42);
            _bubbleView.Size = new Size(CardWidth - 20, ExpandedHeight - 156);
            _bubbleView.Visible = false;
            _bubbleView.OnPermissionDecision = delegate(AcpPermissionRequest req, bool allow)
            {
                if (_acp != null && req != null)
                {
                    _acp.RespondPermission(req.RequestId, allow ? req.AllowOptionId : req.DenyOptionId);
                }
            };
            _bubbleView.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (_bubbleView.IsPointOverPermButton(e.Location)) return;
                CardMouseDown(s, e);
            };
            _bubbleView.MouseMove += CardMouseMove;
            _bubbleView.MouseUp += CardMouseUp;
            Controls.Add(_bubbleView);

            // Borderless RichEdit-based Muse-style input box (dark IME composition, crisp 2px blinking caret!)
            _txtInput = new CaretTextBox();
            _txtInput.Location = new Point(24, 34);
            _txtInput.Size = new Size(CardWidth - 48, 30);
            _txtInput.BackColor = BgComposer;
            _txtInput.ForeColor = TextMain;
            _txtInput.Font = new Font("Microsoft YaHei UI", 10.5f);
            _txtInput.Cursor = Cursors.IBeam;
            _txtInput.TabIndex = 0;
            _txtInput.TabStop = true;
            _txtInput.KeyDown += InputKeyDown;
            _txtInput.GotFocus += delegate { _inputFocused = true; if (_expanded) Invalidate(GetComposerRect()); };
            _txtInput.LostFocus += delegate { _inputFocused = false; if (_expanded) Invalidate(GetComposerRect()); };
            Controls.Add(_txtInput);

            // Compact settings gear button right to the LEFT of the circular Send button
            _btnSettings = new Panel();
            _btnSettings.Location = new Point(CardWidth - 96, CompactHeight - 44);
            _btnSettings.Size = new Size(34, 34);
            _btnSettings.BackColor = BgComposer;
            _btnSettings.Cursor = Cursors.Hand;
            _btnSettings.Paint += PaintSettingsButton;
            _btnSettings.MouseEnter += delegate { _hoverSettings = true; _btnSettings.Invalidate(); };
            _btnSettings.MouseLeave += delegate { _hoverSettings = false; _btnSettings.Invalidate(); };
            _btnSettings.Click += delegate
            {
                UpdateSettingsMenuChecks();
                RebuildHistoryMenuItems();
                RefreshCliListAsync();
                Point pt = _btnSettings.PointToScreen(new Point(_btnSettings.Width, -6));
                _settingsMenu.Show(pt, ToolStripDropDownDirection.AboveLeft);
            };
            Controls.Add(_btnSettings);

            // Signature circular starry-purple send button (↑)
            _btnSend = new Panel();
            _btnSend.Location = new Point(CardWidth - 54, CompactHeight - 44);
            _btnSend.Size = new Size(34, 34);
            _btnSend.BackColor = BgComposer;
            _btnSend.Cursor = Cursors.Hand;
            _btnSend.Paint += PaintSendButton;
            _btnSend.MouseEnter += delegate { _hoverSend = true; _btnSend.Invalidate(); };
            _btnSend.MouseLeave += delegate { _hoverSend = false; _btnSend.Invalidate(); };
            _btnSend.Click += delegate
            {
                if (_isRunning) StopActiveQuery();
                else SubmitPrompt();
            };
            Controls.Add(_btnSend);
        }

        private void PaintCloseButton(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BgCard);
            using (SolidBrush bg = new SolidBrush(_hoverClose ? PillHover : PillBg))
            {
                g.FillEllipse(bg, 0, 0, 27, 27);
            }
            using (Pen pen = new Pen(_hoverClose ? Color.White : TextMuted, 1.8f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, 9.5f, 9.5f, 17.5f, 17.5f);
                g.DrawLine(pen, 17.5f, 9.5f, 9.5f, 17.5f);
            }
        }

        private void BuildSettingsMenu()
        {
            _settingsMenu = new ContextMenuStrip();
            _settingsMenu.Renderer = new DarkAgyMenuRenderer();
            _settingsMenu.Font = new Font("Microsoft YaHei UI", 9.0f);
            _settingsMenu.ShowImageMargin = true;
            _settingsMenu.ShowCheckMargin = false;

            ToolStripMenuItem miNew = new ToolStripMenuItem("新对话");
            miNew.Click += delegate { ResetConversation(); };
            _settingsMenu.Items.Add(miNew);

            _miHistoryMenu = new ToolStripMenuItem("历史对话");
            _miHistoryMenu.DropDownItems.Add(new ToolStripMenuItem("正在读取…"));
            _settingsMenu.Items.Add(_miHistoryMenu);

            _settingsMenu.Items.Add(new ToolStripSeparator());

            _miResumeCli = new ToolStripMenuItem("在终端继续此对话");
            _miResumeCli.Click += delegate { OpenInTerminal(); };
            _settingsMenu.Items.Add(_miResumeCli);

            ToolStripMenuItem miOpenHub = new ToolStripMenuItem("在浏览器打开 (Web)");
            miOpenHub.Click += delegate { OpenInWebHub(); };
            _settingsMenu.Items.Add(miOpenHub);

            ToolStripMenuItem miDesk = new ToolStripMenuItem("打开 Antigravity 桌面端");
            miDesk.Click += delegate { if (_onOpenDesktop != null) _onOpenDesktop(); };
            _settingsMenu.Items.Add(miDesk);

            _settingsMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miModelMenu = new ToolStripMenuItem("模型");
            _miModelHelium = new ToolStripMenuItem("Gemini Helium (默认)");
            _miModelHelium.Click += delegate { SetModel("gemini-helium"); };
            _miModelHydrogen = new ToolStripMenuItem("Gemini Hydrogen");
            _miModelHydrogen.Click += delegate { SetModel("gemini-4-hydrogen"); };
            _miModelAuto = new ToolStripMenuItem("跟随 agy 默认");
            _miModelAuto.Click += delegate { SetModel("auto"); };
            miModelMenu.DropDownItems.AddRange(new ToolStripItem[] { _miModelHelium, _miModelHydrogen, _miModelAuto });
            _settingsMenu.Items.Add(miModelMenu);

            ToolStripMenuItem miEffMenu = new ToolStripMenuItem("思考强度");
            _miEffLow = new ToolStripMenuItem("Low (快)");
            _miEffLow.Click += delegate { SetEffort("low"); };
            _miEffMed = new ToolStripMenuItem("Medium (均衡)");
            _miEffMed.Click += delegate { SetEffort("medium"); };
            _miEffHigh = new ToolStripMenuItem("High (默认)");
            _miEffHigh.Click += delegate { SetEffort("high"); };
            _miEffXHigh = new ToolStripMenuItem("XHigh (深思考)");
            _miEffXHigh.Click += delegate { SetEffort("xhigh"); };
            miEffMenu.DropDownItems.AddRange(new ToolStripItem[] { _miEffLow, _miEffMed, _miEffHigh, _miEffXHigh });
            _settingsMenu.Items.Add(miEffMenu);

            _settingsMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miClose = new ToolStripMenuItem("收起对话框");
            miClose.Click += delegate { Hide(); };
            _settingsMenu.Items.Add(miClose);

            UpdateSettingsMenuChecks();
        }

        private void UpdateSettingsMenuChecks()
        {
            if (_miModelHelium == null) return;
            _miModelHelium.Checked = _cfg.AgyModel == "gemini-helium";
            _miModelHydrogen.Checked = _cfg.AgyModel == "gemini-4-hydrogen";
            _miModelAuto.Checked = _cfg.AgyModel == "auto";
            _miEffLow.Checked = _cfg.AgyEffort == "low";
            _miEffMed.Checked = _cfg.AgyEffort == "medium";
            _miEffHigh.Checked = _cfg.AgyEffort == "high";
            _miEffXHigh.Checked = _cfg.AgyEffort == "xhigh";
            if (_miResumeCli != null)
            {
                _miResumeCli.Text = string.IsNullOrEmpty(_conversationId)
                    ? "在终端打开 agy"
                    : "在终端继续此对话";
            }
        }

        private void RefreshCliListAsync()
        {
            if (Interlocked.CompareExchange(ref _cliRefreshInFlight, 1, 0) != 0) return;
            string agyExe = FindAgyExe();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<CliConversationEntry> list = null;
                try
                {
                    list = AgyHistoryStore.QueryCliConversations(agyExe);
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _cliRefreshInFlight, 0);
                }
                if (list == null) return;
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _cachedCliList = list;
                            if (_settingsMenu != null && _settingsMenu.Visible)
                            {
                                RebuildHistoryMenuItems();
                            }
                        });
                    }
                }
                catch { }
            });
        }

        private void RebuildHistoryMenuItems()
        {
            if (_miHistoryMenu == null) return;
            _miHistoryMenu.DropDownItems.Clear();

            List<SavedConversation> localAll = AgyHistoryStore.LoadAll();
            Dictionary<string, SavedConversation> localMap = new Dictionary<string, SavedConversation>(StringComparer.OrdinalIgnoreCase);
            List<CliConversationEntry> merged = new List<CliConversationEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < localAll.Count; i++)
            {
                SavedConversation sc = localAll[i];
                if (sc == null || string.IsNullOrEmpty(sc.id)) continue;
                localMap[sc.id] = sc;
                if (seen.Add(sc.id))
                {
                    CliConversationEntry e = new CliConversationEntry();
                    e.Id = sc.id;
                    e.Modified = sc.updatedAt ?? "";
                    e.Title = string.IsNullOrEmpty(sc.title) ? sc.id.Substring(0, 8) : sc.title;
                    merged.Add(e);
                }
            }

            if (_cachedCliList != null)
            {
                for (int i = 0; i < _cachedCliList.Count; i++)
                {
                    CliConversationEntry c = _cachedCliList[i];
                    if (c == null || string.IsNullOrEmpty(c.Id)) continue;
                    if (seen.Add(c.Id))
                    {
                        merged.Add(c);
                    }
                }
            }

            merged.Sort(delegate(CliConversationEntry a, CliConversationEntry b)
            {
                return string.Compare(b.Modified ?? "", a.Modified ?? "", StringComparison.Ordinal);
            });

            if (merged.Count == 0)
            {
                ToolStripMenuItem empty = new ToolStripMenuItem("暂无历史对话");
                empty.Enabled = false;
                _miHistoryMenu.DropDownItems.Add(empty);
                return;
            }

            int limit = Math.Min(15, merged.Count);
            for (int i = 0; i < limit; i++)
            {
                CliConversationEntry entry = merged[i];
                string displayTitle = entry.Title ?? entry.Id;
                if (displayTitle.Length > 24) displayTitle = displayTitle.Substring(0, 24) + "…";
                bool hasLocal = localMap.ContainsKey(entry.Id);
                string suffix = hasLocal ? "" : " (CLI)";
                string label = displayTitle + suffix;
                ToolStripMenuItem item = new ToolStripMenuItem(label);
                item.Checked = (!string.IsNullOrEmpty(_conversationId) && string.Equals(_conversationId, entry.Id, StringComparison.OrdinalIgnoreCase));
                string targetId = entry.Id;
                string targetTitle = entry.Title ?? entry.Id;
                item.Click += delegate { SwitchToConversation(targetId, targetTitle); };
                _miHistoryMenu.DropDownItems.Add(item);
            }
        }

        private void SwitchToConversation(string convId, string title)
        {
            if (string.IsNullOrEmpty(convId)) return;
            if (_isRunning) StopActiveQuery();
            _conversationId = convId;
            SavedConversation local = AgyHistoryStore.Find(convId);
            LayoutForExpanded(true);
            if (local != null && local.messages != null && local.messages.Count > 0)
            {
                _bubbleView.LoadMessages(local.messages);
            }
            else
            {
                _bubbleView.ClearMessages();
                _bubbleView.AddNotice("已切换到历史对话「" + title + "」。该对话来自命令行，没有本地气泡记录，直接发消息就能接着聊~ 想看完整历史可点右下 ⚙ →「在终端继续此对话」 ✦");
            }
            UpdateSettingsMenuChecks();
            _txtInput.Focus();
        }

        private void OpenInTerminal()
        {
            string agyExe = FindAgyExe();
            if (string.IsNullOrEmpty(agyExe))
            {
                LayoutForExpanded(true);
                _bubbleView.AddNotice("未找到 agy.exe（%LOCALAPPDATA%\\agy\\bin\\agy.exe）");
                return;
            }
            try
            {
                string cmdArg;
                if (!string.IsNullOrEmpty(_conversationId))
                    cmdArg = "/k \"\"" + agyExe + "\" -r " + _conversationId + "\"";
                else
                    cmdArg = "/k \"\"" + agyExe + "\"\"";
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmdArg);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }

        private static bool IsLocalPortOpen(int port)
        {
            try
            {
                using (TcpClient tc = new TcpClient())
                {
                    IAsyncResult ar = tc.BeginConnect("127.0.0.1", port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(180);
                    if (ok && tc.Connected)
                    {
                        tc.EndConnect(ar);
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private void OpenInWebHub()
        {
            string agyExe = FindAgyExe();
            if (IsLocalPortOpen(4400))
            {
                try { Process.Start(new ProcessStartInfo("http://localhost:4400") { UseShellExecute = true }); } catch { }
                return;
            }
            if (string.IsNullOrEmpty(agyExe))
            {
                LayoutForExpanded(true);
                _bubbleView.AddNotice("未找到 agy.exe（%LOCALAPPDATA%\\agy\\bin\\agy.exe）");
                return;
            }
            LayoutForExpanded(true);
            _bubbleView.AddNotice("正在启动 agy 本地网页端（http://localhost:4400），稍等两秒自动打开浏览器 ✦");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/k \"\"" + agyExe + "\" --hub\"");
                    psi.UseShellExecute = true;
                    psi.WindowStyle = ProcessWindowStyle.Minimized;
                    Process.Start(psi);
                    for (int i = 0; i < 25; i++)
                    {
                        Thread.Sleep(250);
                        if (IsLocalPortOpen(4400)) break;
                    }
                    Process.Start(new ProcessStartInfo("http://localhost:4400") { UseShellExecute = true });
                }
                catch { }
            });
        }

        private void SetModel(string model)
        {
            _cfg.AgyModel = model;
            _cfg.Save();
            UpdateSettingsMenuChecks();
            if (_onConfigChanged != null) _onConfigChanged();
            ApplyConfigAsync();
        }

        private void SetEffort(string effort)
        {
            _cfg.AgyEffort = effort;
            _cfg.Save();
            UpdateSettingsMenuChecks();
            if (_onConfigChanged != null) _onConfigChanged();
            ApplyConfigAsync();
        }

        private void ApplyConfigAsync()
        {
            AcpClient acp = _acp;
            if (acp == null || !acp.IsAlive) return;
            string m = _cfg.AgyModel;
            string ef = _cfg.AgyEffort;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { acp.ApplyConfigIfNeeded(m, ef); } catch { }
            });
        }

        private void PaintSettingsButton(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BgComposer);

            if (_hoverSettings)
            {
                using (SolidBrush bg = new SolidBrush(PillHover))
                {
                    g.FillEllipse(bg, 1, 1, 31, 31);
                }
            }

            Color iconCol = _hoverSettings ? Color.FromArgb(228, 214, 255) : Color.FromArgb(172, 162, 198);
            float cx = 16.5f;
            float cy = 16.5f;
            using (Pen pen = new Pen(iconCol, 1.85f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                for (int i = 0; i < 6; i++)
                {
                    double ang = i * Math.PI / 3.0;
                    float x1 = cx + (float)Math.Cos(ang) * 5.6f;
                    float y1 = cy + (float)Math.Sin(ang) * 5.6f;
                    float x2 = cx + (float)Math.Cos(ang) * 7.8f;
                    float y2 = cy + (float)Math.Sin(ang) * 7.8f;
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
                g.DrawEllipse(pen, cx - 5.2f, cy - 5.2f, 10.4f, 10.4f);
                g.DrawEllipse(pen, cx - 2.1f, cy - 2.1f, 4.2f, 4.2f);
            }
        }

        private void PaintSendButton(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BgComposer);

            Color fill = _isRunning ? StopRed : (_hoverSend ? AccentPurpleHover : AccentPurple);
            using (SolidBrush br = new SolidBrush(fill))
            {
                g.FillEllipse(br, 1, 1, 31, 31);
            }

            if (_isRunning)
            {
                using (SolidBrush sq = new SolidBrush(Color.White))
                {
                    g.FillRectangle(sq, 11, 11, 11, 11);
                }
            }
            else
            {
                using (Pen arrow = new Pen(Color.White, 2.2f))
                {
                    arrow.StartCap = LineCap.Round;
                    arrow.EndCap = LineCap.Round;
                    arrow.LineJoin = LineJoin.Round;
                    g.DrawLine(arrow, 16.5f, 23f, 16.5f, 10.5f);
                    g.DrawLine(arrow, 11.5f, 15.5f, 16.5f, 10.5f);
                    g.DrawLine(arrow, 21.5f, 15.5f, 16.5f, 10.5f);
                }
            }
        }

        private void LayoutForExpanded(bool expand)
        {
            if (_expanded == expand) return;
            int bottom = Bottom;
            _expanded = expand;
            int newH = expand ? ExpandedHeight : CompactHeight;
            Height = newH;
            Top = bottom - newH;

            BackColor = expand ? BgCard : BgComposer;
            _btnClose.Visible = expand;
            _bubbleView.Visible = expand;

            if (expand)
            {
                Rectangle comp = GetComposerRect();
                _txtInput.Location = new Point(comp.Left + 14, comp.Top + 12);
                _txtInput.Size = new Size(comp.Width - 28, 38);
                _btnSettings.Location = new Point(comp.Right - 84, comp.Bottom - 40);
                _btnSend.Location = new Point(comp.Right - 42, comp.Bottom - 40);
            }
            else
            {
                _txtInput.Location = new Point(24, 34);
                _txtInput.Size = new Size(CardWidth - 48, 30);
                _btnSettings.Location = new Point(CardWidth - 96, newH - 44);
                _btnSend.Location = new Point(CardWidth - 54, newH - 44);
            }

            Rectangle work = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2)).WorkingArea;
            if (Top < work.Top + 34) Top = work.Top + 34;
            ApplyRoundedRegion();
            SyncBadgePosition();
            Invalidate();
        }

        private void CardMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !_cfg.AttachChatToPet)
            {
                _draggingCard = true;
                _dragStartMouse = Cursor.Position;
                _dragStartForm = Location;
            }
        }

        private void CardMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingCard && !_cfg.AttachChatToPet)
            {
                Point cur = Cursor.Position;
                Location = new Point(_dragStartForm.X + (cur.X - _dragStartMouse.X), _dragStartForm.Y + (cur.Y - _dragStartMouse.Y));
            }
        }

        private void CardMouseUp(object sender, MouseEventArgs e)
        {
            _draggingCard = false;
        }

        public void SyncAttachMode(Rectangle petRect, int edgePeek)
        {
            Cursor dragCur = _cfg.AttachChatToPet ? Cursors.Default : Cursors.SizeAll;
            Cursor = dragCur;
            if (_cfg.AttachChatToPet && Visible)
            {
                _draggingCard = false;
                PositionBesidePet(petRect, edgePeek);
            }
        }

        private void InputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.V)
            {
                // Paste plain text only so copied HTML/fonts never break dark styling
                e.SuppressKeyPress = true;
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        _txtInput.SelectedText = Clipboard.GetText(TextDataFormat.UnicodeText);
                    }
                }
                catch { }
                return;
            }
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                if (!_isRunning) SubmitPrompt();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                Hide();
            }
        }

        public void UpdateHeaderText()
        {
            UpdateSettingsMenuChecks();
        }

        public static string GetModelDisplayName(string model)
        {
            if (model == "gemini-helium") return "Helium";
            if (model == "gemini-4-hydrogen") return "Hydrogen";
            if (model == "auto") return "默认";
            return model ?? "默认";
        }

        public static string GetEffortDisplayName(string effort)
        {
            if (effort == "low") return "Low";
            if (effort == "medium") return "Medium";
            if (effort == "high") return "High";
            if (effort == "xhigh") return "XHigh";
            return "High";
        }

        public void PositionBesidePet(Rectangle petRect, int edgePeek)
        {
            Point petCenter = new Point(petRect.Left + petRect.Width / 2, petRect.Top + petRect.Height / 2);
            Rectangle work = Screen.FromPoint(petCenter).WorkingArea;
            const int gap = 12;
            const int aboveGap = 86;
            const int margin = 8;
            int x, y;
            if (edgePeek == 1)
            {
                x = petRect.Left - Width - gap;
                y = petRect.Bottom - Height;
            }
            else if (edgePeek == -1)
            {
                x = petRect.Right + gap;
                y = petRect.Bottom - Height;
            }
            else if (petRect.Top - work.Top >= Height + aboveGap + margin)
            {
                x = petRect.Left + (petRect.Width - Width) / 2;
                y = petRect.Top - Height - aboveGap;
            }
            else if (petRect.Top - work.Top >= Height + gap + 34)
            {
                x = petRect.Left + (petRect.Width - Width) / 2;
                y = work.Top + 34;
            }
            else
            {
                int spaceL = petRect.Left - work.Left;
                int spaceR = work.Right - petRect.Right;
                x = spaceL >= spaceR ? (petRect.Left - Width - gap) : (petRect.Right + gap);
                y = Math.Max(work.Top + 34, petRect.Top);
            }
            if (x < work.Left + margin) x = work.Left + margin;
            if (x + Width > work.Right - margin) x = work.Right - Width - margin;
            if (y < work.Top + 34) y = work.Top + 34;
            if (y + Height > work.Bottom - margin) y = work.Bottom - Height - margin;
            Location = new Point(x, y);
        }

        private void PositionLikeMuseDefault(Rectangle petRect)
        {
            Point refPt = new Point(petRect.Left + petRect.Width / 2, petRect.Top + petRect.Height / 2);
            Rectangle work = Screen.FromPoint(refPt).WorkingArea;
            // Match Muse Quick Access default spot: horizontally centered, bottom edge 80px above taskbar
            const int bottomMargin = 80;
            int x = work.Left + (work.Width - Width) / 2;
            int y = work.Bottom - Height - bottomMargin;
            if (y < work.Top + 34) y = work.Top + 34;
            Location = new Point(x, y);
        }

        public void ShowBesidePet(Rectangle petRect, int edgePeek)
        {
            UpdateHeaderText();
            TopMost = true;
            Cursor = _cfg.AttachChatToPet ? Cursors.Default : Cursors.SizeAll;
            if (_cfg.AttachChatToPet)
            {
                PositionBesidePet(petRect, edgePeek);
            }
            else
            {
                PositionLikeMuseDefault(petRect);
            }
            if (!Visible) Show();
            if (!_badge.Visible)
            {
                if (_badge.Owner != this) _badge.Show(this);
                else _badge.Show();
            }
            SyncBadgePosition();
            RefreshCliListAsync();
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
            BeginInvoke((MethodInvoker)delegate
            {
                if (!IsDisposed && Visible)
                {
                    _txtInput.Focus();
                    _txtInput.Select(_txtInput.TextLength, 0);
                    SyncBadgePosition();
                }
            });
        }

        public void FollowPetIfVisible(Rectangle petRect, int edgePeek)
        {
            if (!Visible || !_cfg.AttachChatToPet) return;
            PositionBesidePet(petRect, edgePeek);
        }

        private void ResetConversation()
        {
            if (_isRunning) StopActiveQuery();
            _conversationId = null;
            if (_acp != null) _acp.ResetSession();
            _bubbleView.ClearMessages();
            LayoutForExpanded(false);
            _txtInput.Focus();
        }

        public static string FindAgyExe()
        {
            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "agy", "bin", "agy.exe");
            if (File.Exists(local)) return local;

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            string[] dirs = pathEnv.Split(';');
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i].Trim();
                if (string.IsNullOrEmpty(d)) continue;
                try
                {
                    string candidate = Path.Combine(d, "agy.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        private static string EscapeArg(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\') backslashes++;
                else if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); backslashes = 0; }
                else { sb.Append('\\', backslashes); backslashes = 0; sb.Append(c); }
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private void SetThinkingState(bool thinking)
        {
            _isRunning = thinking;
            _bubbleView.SetTyping(thinking);
            _btnSend.Invalidate();
            if (_onThinkingChanged != null) _onThinkingChanged(thinking);
        }

        private void EnsureAcpClient()
        {
            if (_acp != null) return;
            _acp = new AcpClient();
            _acp.OnTextChunk = delegate(string delta)
            {
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!IsDisposed && _isRunning)
                            {
                                _bubbleView.AppendStreamText(delta);
                            }
                        });
                    }
                }
                catch { }
            };
            _acp.OnToolCall = delegate(string tcId, string name, string title, string status)
            {
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!IsDisposed)
                            {
                                _bubbleView.UpsertToolCall(tcId, name, title, status);
                            }
                        });
                    }
                }
                catch { }
            };
            _acp.OnPermissionRequest = delegate(AcpPermissionRequest req)
            {
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!IsDisposed)
                            {
                                _bubbleView.AddPermissionCard(req);
                            }
                        });
                    }
                }
                catch { }
            };
        }

        private void StopActiveQuery()
        {
            _bubbleView.ResolvePendingPermissions("denied");
            if (_acp != null) _acp.CancelActiveTurn();
            SetThinkingState(false);
            _bubbleView.FinalizeStream("已停止");
        }

        private void SubmitPrompt()
        {
            string prompt = _txtInput.Text.Trim();
            if (string.IsNullOrEmpty(prompt)) return;

            LayoutForExpanded(true);

            string agyExe = FindAgyExe();
            if (string.IsNullOrEmpty(agyExe))
            {
                _bubbleView.AddNotice("未找到 agy.exe（%LOCALAPPDATA%\\agy\\bin\\agy.exe），请确认已安装 Antigravity CLI~");
                return;
            }

            EnsureAcpClient();

            _txtInput.Clear();
            _bubbleView.AddUserMessage(prompt);
            SetThinkingState(true);

            string model = _cfg.AgyModel;
            string effort = _cfg.AgyEffort;
            string desiredConvId = _conversationId;
            AcpClient acp = _acp;

            ThreadPool.QueueUserWorkItem(delegate
            {
                Stopwatch sw = Stopwatch.StartNew();
                string err = null;
                string stopReason = "";
                string sessionId = desiredConvId;
                bool ok = false;

                if (acp.EnsureStarted(agyExe, out err))
                {
                    if (acp.EnsureSession(desiredConvId, out sessionId, out err))
                    {
                        acp.ApplyConfigIfNeeded(model, effort);
                        ok = acp.SendPrompt(prompt, out stopReason, out err);
                    }
                }

                string durationLabel = Math.Round(sw.Elapsed.TotalSeconds, 1) + "s";

                try
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!string.IsNullOrEmpty(sessionId)) _conversationId = sessionId;
                            bool wasCancelled = !_isRunning;
                            SetThinkingState(false);
                            _bubbleView.ResolvePendingPermissions("denied");

                            if (wasCancelled) return;

                            string finalReply = _bubbleView.FinalizeStream(ok ? durationLabel : null);
                            if (!ok && !string.IsNullOrEmpty(err))
                            {
                                _bubbleView.AddNotice("ACP 调用提示：" + err);
                            }
                            else if (string.IsNullOrEmpty(finalReply))
                            {
                                _bubbleView.AddNotice("本次操作已结束，没有额外文字输出~");
                            }
                            else if (_onReplyReady != null)
                            {
                                _onReplyReady(finalReply);
                            }

                            if (!string.IsNullOrEmpty(_conversationId))
                            {
                                AgyHistoryStore.SaveConversation(_conversationId, null, _bubbleView.ExportMessages());
                            }
                            RefreshCliListAsync();
                            _txtInput.Focus();
                        });
                    }
                }
                catch { }
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            StopActiveQuery();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopActiveQuery();
                if (_acp != null) { _acp.Dispose(); _acp = null; }
                if (_settingsMenu != null) { _settingsMenu.Dispose(); _settingsMenu = null; }
                if (_badge != null) { _badge.Dispose(); _badge = null; }
            }
            base.Dispose(disposing);
        }
    }
}
