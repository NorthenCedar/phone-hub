using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public sealed class PhoneNotificationHost : IDisposable
{
    private const int MaxVisible = 4;
    private const int MaxHistory = 15;
    private readonly List<NotificationToastForm> active = new();
    private readonly List<(PhoneNotification Item, DateTime ReceivedAt)> history = new();
    private RecentNotificationsForm historyForm;
    private bool disposed;

    public int HistoryCount => history.Count;
    public event Action HistoryChanged;

    public void Show(PhoneNotification notification)
    {
        if (disposed || notification == null)
            return;

        history.Insert(0, (notification, DateTime.Now));
        if (history.Count > MaxHistory)
            history.RemoveRange(MaxHistory, history.Count - MaxHistory);
        HistoryChanged?.Invoke();
        if (historyForm != null && !historyForm.IsDisposed && historyForm.Visible)
            historyForm.RefreshItems(history);

        while (active.Count >= MaxVisible)
        {
            var oldest = active[0];
            active.RemoveAt(0);
            oldest.CloseImmediate();
        }

        var toast = new NotificationToastForm(notification, OnToastClosed);
        _ = toast.Handle;
        active.Add(toast);
        RepositionAll();
        toast.ShowNoActivate();
    }

    public void ShowHistory()
    {
        if (disposed) return;
        if (historyForm != null && !historyForm.IsDisposed)
        {
            if (historyForm.Visible)
            {
                historyForm.Hide();
                return;
            }
            historyForm.RefreshItems(history);
            historyForm.ShowAtCorner();
            return;
        }
        historyForm = new RecentNotificationsForm(ClearHistory);
        historyForm.RefreshItems(history);
        historyForm.ShowAtCorner();
    }

    public void ClearHistory()
    {
        history.Clear();
        HistoryChanged?.Invoke();
        if (historyForm != null && !historyForm.IsDisposed)
            historyForm.RefreshItems(history);
    }

    private void OnToastClosed(NotificationToastForm toast)
    {
        if (active.Remove(toast))
            RepositionAll();
    }

    private void RepositionAll()
    {
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        int margin = Scale(16);
        int gap = Scale(10);
        int bottom = work.Bottom - margin;
        for (int i = active.Count - 1; i >= 0; i--)
        {
            var toast = active[i];
            if (toast.IsDisposed) continue;
            int x = work.Right - margin - toast.Width;
            int y = bottom - toast.Height;
            toast.SetTargetLocation(new Point(x, y));
            bottom = y - gap;
        }
    }

    private static int Scale(int logical)
    {
        int dpi = 96;
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            dpi = (int)Math.Round(g.DpiX);
        }
        catch { }
        return Math.Max(1, (logical * dpi + 48) / 96);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var toast in active.ToArray())
            toast.CloseImmediate();
        active.Clear();
        if (historyForm != null && !historyForm.IsDisposed)
            historyForm.Dispose();
        historyForm = null;
        history.Clear();
    }
}

internal sealed class RecentNotificationsForm : Form
{
    private const int DwmWindowCornerPreference = 33;
    private const int DwmCornerRound = 2;
    private const int DwmBorderColor = 34;
    private const int NoDwmColor = unchecked((int)0xFFFFFFFE);
    private static readonly Color Paper = Color.FromArgb(250, 250, 247);
    private static readonly Color CardBg = Color.FromArgb(255, 255, 253);
    private static readonly Color Line = Color.FromArgb(216, 213, 206);
    private static readonly Color Ink = Color.FromArgb(26, 26, 26);
    private static readonly Color BodyInk = Color.FromArgb(74, 76, 72);
    private static readonly Color Muted = Color.FromArgb(110, 112, 106);
    private static readonly Color Green = Color.FromArgb(38, 107, 59);
    private static readonly Color GreenWash = Color.FromArgb(237, 243, 236);

    private readonly Action onClear;
    private readonly Panel header = new() { Dock = DockStyle.Top };
    private readonly Label heading = new() { Text = "最近消息", AutoSize = true };
    private readonly Button clearButton = new() { Text = "清空", FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
    private readonly Button closeButton = new() { Text = "×", FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
    private readonly FlowLayoutPanel list = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true
    };
    private readonly Font headFont = new("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
    private readonly Font metaFont = new("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
    private readonly Font titleFont = new("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
    private readonly Font bodyFont = new("Microsoft YaHei UI", 9f, FontStyle.Regular);
    private readonly Font codeFont = new("Consolas", 10f, FontStyle.Bold);

    public RecentNotificationsForm(Action onClear)
    {
        this.onClear = onClear;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Paper;
        Padding = new Padding(1);

        header.BackColor = Paper;
        heading.Font = headFont;
        heading.ForeColor = Ink;
        clearButton.Font = metaFont;
        clearButton.ForeColor = Muted;
        clearButton.BackColor = Paper;
        clearButton.FlatAppearance.BorderSize = 0;
        clearButton.Click += (_, _) => onClear?.Invoke();
        closeButton.Font = headFont;
        closeButton.ForeColor = Muted;
        closeButton.BackColor = Paper;
        closeButton.FlatAppearance.BorderSize = 0;
        closeButton.Click += (_, _) => Hide();
        header.Controls.AddRange(new Control[] { heading, clearButton, closeButton });

        list.BackColor = Paper;
        Controls.Add(list);
        Controls.Add(header);
        Deactivate += (_, _) => Hide();
    }

    private int Pixels(int logical) => Math.Max(1, (logical * DeviceDpi + 48) / 96);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = DwmCornerRound;
        DwmSetWindowAttribute(Handle, DwmWindowCornerPreference, ref pref, sizeof(int));
        int border = NoDwmColor;
        DwmSetWindowAttribute(Handle, DwmBorderColor, ref border, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Line, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    public void RefreshItems(List<(PhoneNotification Item, DateTime ReceivedAt)> entries)
    {
        _ = Handle;
        int width = Pixels(380);
        int headerH = Pixels(44);
        header.Height = headerH;
        heading.Location = new Point(Pixels(14), (headerH - heading.Height) / 2);
        closeButton.SetBounds(width - Pixels(36), (headerH - Pixels(26)) / 2, Pixels(26), Pixels(26));
        clearButton.SetBounds(closeButton.Left - Pixels(52), (headerH - Pixels(26)) / 2, Pixels(46), Pixels(26));
        clearButton.Enabled = entries.Count > 0;

        list.SuspendLayout();
        try
        {
            foreach (Control old in list.Controls) old.Dispose();
            list.Controls.Clear();
            list.Padding = new Padding(Pixels(10), Pixels(4), Pixels(10), Pixels(10));

            int cardW = width - Pixels(38);
            if (entries.Count == 0)
            {
                var empty = new Label
                {
                    Text = "暂无同步记录\n仅保留在内存中，退出即清空",
                    Font = bodyFont, ForeColor = Muted, TextAlign = ContentAlignment.MiddleCenter,
                    Size = new Size(cardW, Pixels(90))
                };
                list.Controls.Add(empty);
            }
            else
            {
                foreach (var (item, receivedAt) in entries)
                    list.Controls.Add(BuildCard(item, receivedAt, cardW));
            }
        }
        finally { list.ResumeLayout(true); }

        int totalH = headerH + Pixels(20);
        foreach (Control child in list.Controls) totalH += child.Height + child.Margin.Vertical;
        Size = new Size(width, Math.Clamp(totalH, Pixels(150), Pixels(520)));
    }

    private Panel BuildCard(PhoneNotification item, DateTime receivedAt, int width)
    {
        int pad = Pixels(10);
        var card = new Panel
        {
            Width = width, BackColor = CardBg, Margin = new Padding(0, 0, 0, Pixels(8)), Padding = new Padding(pad)
        };
        card.Paint += (s, e) =>
        {
            var p = (Panel)s;
            using var pen = new Pen(item.VerificationCode != null ? Color.FromArgb(169, 201, 180) : Line, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };

        var meta = new Label
        {
            Text = $"{item.AppName}  ·  {receivedAt:HH:mm}",
            Font = metaFont, ForeColor = Green, AutoSize = true, Location = new Point(pad, pad)
        };
        card.Controls.Add(meta);

        int y = meta.Bottom + Pixels(4);
        var title = new Label
        {
            Text = item.Title, Font = titleFont, ForeColor = Ink,
            MaximumSize = new Size(width - pad * 2, 0), AutoSize = true, Location = new Point(pad, y)
        };
        card.Controls.Add(title);
        y = title.Bottom + Pixels(3);

        if (!string.IsNullOrWhiteSpace(item.Body))
        {
            var body = new Label
            {
                Text = item.Body, Font = bodyFont, ForeColor = BodyInk,
                MaximumSize = new Size(width - pad * 2, Pixels(60)), AutoSize = true, Location = new Point(pad, y)
            };
            card.Controls.Add(body);
            y = body.Bottom + Pixels(6);
        }

        if (item.VerificationCode != null || item.CanCopyContent)
        {
            bool isOtp = item.VerificationCode != null;
            string copyText = isOtp ? item.VerificationCode : (string.IsNullOrWhiteSpace(item.Body) ? item.Title : item.Body);
            var btn = new Button
            {
                Text = isOtp ? $"复制验证码 {item.VerificationCode}" : "复制消息",
                Font = isOtp ? codeFont : metaFont,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                AutoSize = true,
                BackColor = isOtp ? Green : GreenWash,
                ForeColor = isOtp ? Color.White : Green,
                Padding = new Padding(Pixels(8), Pixels(2), Pixels(8), Pixels(2)),
                Location = new Point(pad, y)
            };
            btn.FlatAppearance.BorderColor = isOtp ? Green : Color.FromArgb(201, 220, 206);
            btn.FlatAppearance.BorderSize = 1;
            btn.Click += (_, _) =>
            {
                try { Clipboard.SetText(copyText); btn.Text = "已复制 ✓"; }
                catch { }
            };
            card.Controls.Add(btn);
            y = btn.Bottom + pad;
        }
        else
        {
            y += Pixels(4);
        }

        card.Height = y;
        return card;
    }

    public void ShowAtCorner()
    {
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        int margin = Pixels(14);
        Location = new Point(work.Right - margin - Width, work.Bottom - margin - Height);
        Show();
        Activate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            headFont.Dispose(); metaFont.Dispose(); titleFont.Dispose(); bodyFont.Dispose(); codeFont.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

internal sealed class NotificationToastForm : Form
{
    private const int WsExTopMost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int SwShowNoActivate = 4;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmCornerRound = 2;
    private const int DwmBorderColor = 34;
    private const int NoDwmColor = unchecked((int)0xFFFFFFFE);
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private const int AutoDismissMs = 3000;
    private const int CopiedDismissMs = 750;
    private static readonly Color Surface = Color.FromArgb(250, 250, 247);
    private static readonly Color BorderNormal = Color.FromArgb(216, 213, 206);
    private static readonly Color BorderOtp = Color.FromArgb(169, 201, 180);
    private static readonly Color OtpWell = Color.FromArgb(239, 237, 231);
    private static readonly Color OtpWellBorder = Color.FromArgb(216, 213, 206);
    private static readonly Color TitleInk = Color.FromArgb(26, 26, 26);
    private static readonly Color BodyInk = Color.FromArgb(74, 76, 72);
    private static readonly Color MutedInk = Color.FromArgb(110, 112, 106);
    private static readonly Color AccentGreen = Color.FromArgb(38, 107, 59);
    private static readonly Color PrimaryFill = Color.FromArgb(38, 107, 59);
    private static readonly Color PrimaryHover = Color.FromArgb(27, 88, 48);
    private static readonly Color CopiedFill = Color.FromArgb(47, 125, 72);
    private static readonly Color SubtleFill = Color.FromArgb(237, 243, 236);
    private static readonly Color SubtleBorder = Color.FromArgb(201, 220, 206);
    private static readonly Color SubtleHover = Color.FromArgb(221, 235, 222);
    private static readonly Color CloseHover = Color.FromArgb(234, 232, 225);

    private readonly PhoneNotification item;
    private readonly Action<NotificationToastForm> onClosed;
    private readonly Timer animTimer = new() { Interval = 16 };
    private readonly Font appFont;
    private readonly Font metaFont;
    private readonly Font titleFont;
    private readonly Font bodyFont;
    private readonly Font codeFont;
    private readonly Font buttonFont;

    private Rectangle closeRect;
    private Rectangle actionRect;
    private Rectangle otpWellRect;
    private Rectangle titleRect;
    private Rectangle bodyRect;
    private bool hoverClose;
    private bool hoverAction;
    private bool copied;
    private bool fadingOut;
    private bool manualDismiss;
    private int remainingMs;
    private double currentOpacity;
    private bool notifiedClosed;

    public NotificationToastForm(PhoneNotification item, Action<NotificationToastForm> onClosed)
    {
        this.item = item;
        this.onClosed = onClosed;
        remainingMs = AutoDismissMs;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Surface;
        Opacity = 0;

        appFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        metaFont = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Regular);
        titleFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        bodyFont = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Regular);
        codeFont = new Font("Consolas", 13.5f, FontStyle.Bold);
        buttonFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);

        ComputeLayout();
        animTimer.Tick += OnTick;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExTopMost | WsExToolWindow | WsExNoActivate;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = DwmCornerRound;
        DwmSetWindowAttribute(Handle, DwmWindowCornerPreference, ref pref, sizeof(int));
        int border = NoDwmColor;
        DwmSetWindowAttribute(Handle, DwmBorderColor, ref border, sizeof(int));
        ComputeLayout();
        ApplyRoundedRegion();
    }

    private int Pixels(int logical) => Math.Max(1, (logical * DeviceDpi + 48) / 96);

    private void ComputeLayout()
    {
        int pad = Pixels(14);
        int width = Pixels(358);
        int contentWidth = width - pad * 2;
        int headerH = Pixels(22);

        closeRect = new Rectangle(width - pad - Pixels(22), pad - Pixels(2), Pixels(22), Pixels(22));

        int y = pad + headerH + Pixels(6);
        int titleH = TextRenderer.MeasureText("测试", titleFont, new Size(contentWidth, 100),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height;
        titleRect = new Rectangle(pad, y, contentWidth, titleH + Pixels(2));
        y = titleRect.Bottom + Pixels(4);

        if (!string.IsNullOrWhiteSpace(item.Body))
        {
            int lineH = TextRenderer.MeasureText("测", bodyFont, new Size(contentWidth, 100),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height;
            int maxBodyH = lineH * 3 + Pixels(4);
            Size measured = TextRenderer.MeasureText(item.Body, bodyFont, new Size(contentWidth, maxBodyH),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int bodyH = Math.Min(maxBodyH, Math.Max(lineH, measured.Height + Pixels(2)));
            bodyRect = new Rectangle(pad, y, contentWidth, bodyH);
            y = bodyRect.Bottom + Pixels(10);
        }
        else
        {
            bodyRect = Rectangle.Empty;
            y += Pixels(6);
        }

        if (item.VerificationCode != null)
        {
            int wellH = Pixels(44);
            otpWellRect = new Rectangle(pad, y, contentWidth, wellH);
            int btnW = Pixels(106);
            int btnH = Pixels(30);
            actionRect = new Rectangle(otpWellRect.Right - Pixels(7) - btnW,
                otpWellRect.Y + (wellH - btnH) / 2, btnW, btnH);
            y = otpWellRect.Bottom + pad;
        }
        else if (item.CanCopyContent)
        {
            otpWellRect = Rectangle.Empty;
            int btnW = Pixels(76);
            int btnH = Pixels(26);
            actionRect = new Rectangle(width - pad - btnW, y, btnW, btnH);
            y = actionRect.Bottom + Pixels(11);
        }
        else
        {
            otpWellRect = Rectangle.Empty;
            actionRect = Rectangle.Empty;
            y += Pixels(4);
        }

        Size = new Size(width, y);
    }

    private void ApplyRoundedRegion()
    {
        if (Width < 2 || Height < 2) return;
        using var path = RoundedRect(new Rectangle(0, 0, Width, Height), Pixels(13));
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    public void SetTargetLocation(Point target)
    {
        Location = target;
    }

    public void ShowNoActivate()
    {
        ShowWindow(Handle, SwShowNoActivate);
        animTimer.Start();
    }

    public void CloseImmediate()
    {
        animTimer.Stop();
        NotifyClosedOnce();
        if (!IsDisposed)
            Dispose();
    }

    private void StartDismiss(bool manual = false)
    {
        if (manual)
            manualDismiss = true;
        fadingOut = true;
    }

    private void NotifyClosedOnce()
    {
        if (notifiedClosed) return;
        notifiedClosed = true;
        onClosed?.Invoke(this);
    }

    private void OnTick(object sender, EventArgs e)
    {
        if (IsDisposed)
        {
            animTimer.Stop();
            return;
        }
        bool pointerInside = Bounds.Contains(Cursor.Position);
        if (pointerInside && !copied && !manualDismiss)
        {
            fadingOut = false;
            remainingMs = AutoDismissMs;
        }

        if (fadingOut)
        {
            currentOpacity = Math.Max(0, currentOpacity - 0.12);
            Opacity = currentOpacity;
            if (currentOpacity <= 0.01)
                CloseImmediate();
            return;
        }

        if (currentOpacity < 0.98)
        {
            currentOpacity = Math.Min(0.98, currentOpacity + 0.14);
            Opacity = currentOpacity;
        }

        if (!pointerInside || copied)
        {
            remainingMs -= animTimer.Interval;
            if (remainingMs <= 0)
                StartDismiss();
        }
    }

    private void CopyValue()
    {
        if (item.VerificationCode == null && !item.CanCopyContent) return;
        string text = item.VerificationCode ?? (string.IsNullOrWhiteSpace(item.Body) ? item.Title : item.Body);
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0; i < 6; i++)
        {
            try
            {
                Clipboard.SetText(text);
                copied = true;
                remainingMs = CopiedDismissMs;
                Invalidate(actionRect);
                return;
            }
            catch (ExternalException)
            {
                System.Threading.Thread.Sleep(25);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool nextClose = closeRect.Contains(e.Location);
        bool nextAction = !actionRect.IsEmpty && actionRect.Contains(e.Location);
        if (nextClose != hoverClose || nextAction != hoverAction)
        {
            hoverClose = nextClose;
            hoverAction = nextAction;
            Cursor = (hoverClose || hoverAction) ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoverClose || hoverAction)
        {
            hoverClose = hoverAction = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            StartDismiss(manual: true);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (closeRect.Contains(e.Location))
        {
            StartDismiss(manual: true);
        }
        else if (!actionRect.IsEmpty && actionRect.Contains(e.Location))
        {
            CopyValue();
        }
    }

    private Color AppAccentColor() => AccentGreen;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var bg = new SolidBrush(Surface))
        using (var cardPath = RoundedRect(outer, Pixels(13)))
        {
            g.FillPath(bg, cardPath);
            using var borderPen = new Pen(item.VerificationCode != null ? BorderOtp : BorderNormal, 1f);
            g.DrawPath(borderPen, cardPath);
        }

        int pad = Pixels(14);
        int dotSize = Pixels(8);
        int headerY = pad;
        using (var dotBrush = new SolidBrush(AppAccentColor()))
        {
            g.FillEllipse(dotBrush, pad, headerY + Pixels(6), dotSize, dotSize);
        }

        int appX = pad + dotSize + Pixels(7);
        var appRect = new Rectangle(appX, headerY, closeRect.Left - appX - Pixels(64), Pixels(20));
        TextRenderer.DrawText(g, item.AppName, appFont, appRect, TitleInk,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        var tagText = item.VerificationCode != null ? "验证码" : "手机消息";
        var tagRect = new Rectangle(closeRect.Left - Pixels(64), headerY, Pixels(58), Pixels(20));
        TextRenderer.DrawText(g, tagText, metaFont, tagRect, item.VerificationCode != null ? AccentGreen : MutedInk,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        if (hoverClose)
        {
            using var hb = new SolidBrush(CloseHover);
            g.FillEllipse(hb, closeRect);
        }
        int cx = closeRect.X + closeRect.Width / 2;
        int cy = closeRect.Y + closeRect.Height / 2;
        int cr = Pixels(4);
        using (var xPen = new Pen(hoverClose ? TitleInk : MutedInk, Math.Max(1.4f, Pixels(1) * 1.4f))
        { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(xPen, cx - cr, cy - cr, cx + cr, cy + cr);
            g.DrawLine(xPen, cx - cr, cy + cr, cx + cr, cy - cr);
        }

        TextRenderer.DrawText(g, item.Title, titleFont, titleRect, TitleInk,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (!bodyRect.IsEmpty)
        {
            TextRenderer.DrawText(g, item.Body, bodyFont, bodyRect, BodyInk,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        if (item.VerificationCode != null)
        {
            using (var wellPath = RoundedRect(otpWellRect, Pixels(9)))
            using (var wellBrush = new SolidBrush(OtpWell))
            using (var wellPen = new Pen(OtpWellBorder, 1f))
            {
                g.FillPath(wellBrush, wellPath);
                g.DrawPath(wellPen, wellPath);
            }

            var codeArea = new Rectangle(otpWellRect.X + Pixels(12), otpWellRect.Y,
                actionRect.Left - otpWellRect.X - Pixels(18), otpWellRect.Height);
            TextRenderer.DrawText(g, item.VerificationCode, codeFont, codeArea, AccentGreen,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            Color btnColor = copied ? CopiedFill : (hoverAction ? PrimaryHover : PrimaryFill);
            using (var btnPath = RoundedRect(actionRect, Pixels(7)))
            using (var btnBrush = new SolidBrush(btnColor))
            {
                g.FillPath(btnBrush, btnPath);
            }
            TextRenderer.DrawText(g, copied ? "已复制 ✓" : "复制验证码", buttonFont, actionRect, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        else if (!actionRect.IsEmpty)
        {
            Color btnColor = copied ? CopiedFill : (hoverAction ? SubtleHover : SubtleFill);
            using (var btnPath = RoundedRect(actionRect, Pixels(6)))
            using (var btnBrush = new SolidBrush(btnColor))
            {
                g.FillPath(btnBrush, btnPath);
                if (!copied)
                {
                    using var btnPen = new Pen(SubtleBorder, 1f);
                    g.DrawPath(btnPen, btnPath);
                }
            }
            TextRenderer.DrawText(g, copied ? "已复制 ✓" : "复制消息", metaFont, actionRect, copied ? Color.White : AccentGreen,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d <= 1) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            animTimer.Stop();
            animTimer.Dispose();
            appFont.Dispose();
            metaFont.Dispose();
            titleFont.Dispose();
            bodyFont.Dispose();
            codeFont.Dispose();
            buttonFont.Dispose();
            NotifyClosedOnce();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
