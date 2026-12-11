using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class AppleTheme
{
    public static readonly Color WindowBg = Color.FromArgb(245, 245, 247);
    public static readonly Color TopBarBg = Color.FromArgb(251, 251, 253);
    public static readonly Color Surface = Color.White;
    public static readonly Color SoftFill = Color.FromArgb(242, 242, 247);
    public static readonly Color HoverFill = Color.FromArgb(232, 232, 237);
    public static readonly Color Hairline = Color.FromArgb(229, 229, 234);
    public static readonly Color InputBorder = Color.FromArgb(210, 210, 215);
    public static readonly Color Ink = Color.FromArgb(29, 29, 31);
    public static readonly Color Muted = Color.FromArgb(134, 134, 139);
    public static readonly Color Accent = Color.FromArgb(0, 122, 255);
    public static readonly Color AccentHover = Color.FromArgb(0, 102, 214);
    public static readonly Color AccentSoft = Color.FromArgb(235, 244, 255);
    public static readonly Color BubblePeer = Color.FromArgb(233, 233, 235);
    public static readonly Color FileMineBg = Color.FromArgb(240, 246, 255);
    public static readonly Color FileMineBorder = Color.FromArgb(207, 226, 255);
    public static readonly Color FilePeerBg = Color.FromArgb(245, 245, 247);
    public static readonly Color Green = Color.FromArgb(52, 199, 89);
    public static readonly Color GreenSoft = Color.FromArgb(232, 248, 237);
    public static readonly Color Red = Color.FromArgb(255, 59, 48);
    public static readonly Color RedSoft = Color.FromArgb(255, 238, 237);
    public static readonly Color Amber = Color.FromArgb(255, 149, 0);

    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.5f) { path.AddRectangle(bounds); return path; }
        float d = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        if (d <= 0.5f) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "";
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("0.#") + " KB";
        if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024.0 * 1024.0)).ToString("0.##") + " MB";
        return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.##") + " GB";
    }
}

internal class SmoothFlowPanel : FlowLayoutPanel
{
    public SmoothFlowPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}

internal class CardPanel : Panel
{
    public Color FillColor = AppleTheme.Surface;
    public Color BorderColor = AppleTheme.Hairline;
    public int Radius = 14;
    public bool DrawBorder = true;

    public CardPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Radius))
        using (var fill = new SolidBrush(FillColor))
        {
            e.Graphics.FillPath(fill, path);
            if (DrawBorder)
            {
                using (var border = new Pen(BorderColor, 1f))
                    e.Graphics.DrawPath(border, path);
            }
        }
    }
}

internal class QuietButton : Button
{
    bool hovered;
    bool pressed;
    public int Radius = 10;
    public Color BorderColor = Color.Transparent;

    public QuietButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        BackColor = AppleTheme.SoftFill;
        ForeColor = AppleTheme.Ink;
        Font = new Font("Microsoft YaHei UI", 9f);
        Height = 32;
    }

    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color parentBg = Parent == null ? AppleTheme.Surface : (Parent.BackColor == Color.Transparent ? AppleTheme.Surface : Parent.BackColor);
        e.Graphics.Clear(parentBg);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        Color fill = Enabled ? BackColor : Color.FromArgb(242, 242, 245);
        if (Enabled && pressed) fill = ControlPaint.Dark(fill, 0.08f);
        else if (Enabled && hovered) fill = ControlPaint.Dark(fill, 0.04f);
        using (var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Radius))
        using (var brush = new SolidBrush(fill))
        {
            e.Graphics.FillPath(brush, path);
            if (BorderColor != Color.Transparent)
            {
                using (var pen = new Pen(BorderColor, 1f))
                    e.Graphics.DrawPath(pen, path);
            }
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Enabled ? ForeColor : Color.FromArgb(174, 174, 178),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
    }
}

internal sealed class AppleToggleSwitch : Control
{
    bool isChecked;
    bool busy;

    public bool Checked
    {
        get { return isChecked; }
        set { if (isChecked != value) { isChecked = value; Invalidate(); } }
    }

    public bool Busy
    {
        get { return busy; }
        set { if (busy != value) { busy = value; Cursor = value ? Cursors.WaitCursor : Cursors.Hand; Invalidate(); } }
    }

    public AppleToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(44, 24);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        Color track = busy ? AppleTheme.Amber : (isChecked ? AppleTheme.Green : Color.FromArgb(216, 216, 222));
        using (var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), (Height - 1f) / 2f))
        using (var brush = new SolidBrush(track))
            e.Graphics.FillPath(brush, path);
        float knob = Height - 4f;
        float x = isChecked ? (Width - knob - 2f) : 2f;
        using (var shadow = new SolidBrush(Color.FromArgb(28, 0, 0, 0)))
            e.Graphics.FillEllipse(shadow, x, 2.5f, knob, knob);
        using (var white = new SolidBrush(Color.White))
            e.Graphics.FillEllipse(white, x, 2f, knob, knob);
    }
}

internal sealed class AppleAppBadge : Control
{
    public AppleAppBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(34, 34);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
        using (var path = AppleTheme.RoundedRect(rect, 9f))
        using (var grad = new LinearGradientBrush(rect, Color.FromArgb(56, 161, 255), Color.FromArgb(0, 106, 255), 90f))
            e.Graphics.FillPath(grad, path);
        using (var pen = new Pen(Color.White, 2.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            // Clean dual opposing arrows symbolizing phone <-> PC transfer
            e.Graphics.DrawLine(pen, 10f, 13.5f, 23f, 13.5f);
            e.Graphics.DrawLines(pen, new[] { new PointF(19.2f, 9.8f), new PointF(23.2f, 13.5f), new PointF(19.2f, 17.2f) });
            e.Graphics.DrawLine(pen, 24f, 21f, 11f, 21f);
            e.Graphics.DrawLines(pen, new[] { new PointF(14.8f, 17.3f), new PointF(10.8f, 21f), new PointF(14.8f, 24.7f) });
        }
    }
}

internal sealed class StatusDot : Control
{
    Color dotColor = AppleTheme.Muted;
    public Color DotColor { get { return dotColor; } set { if (dotColor != value) { dotColor = value; Invalidate(); } } }

    public StatusDot()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(10, 10);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(dotColor))
            e.Graphics.FillEllipse(b, 1f, 1f, 7.5f, 7.5f);
    }
}

internal sealed class AppleProgressBar : Control
{
    double fraction;
    public double Fraction
    {
        get { return fraction; }
        set { double clamped = Math.Max(0.0, Math.Min(1.0, value)); if (Math.Abs(clamped - fraction) > 0.001) { fraction = clamped; Invalidate(); } }
    }

    public AppleProgressBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Height = 6;
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var track = AppleTheme.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f))
        using (var bg = new SolidBrush(AppleTheme.Hairline))
            e.Graphics.FillPath(bg, track);
        float fillW = (float)((Width - 1) * fraction);
        if (fillW > 2f)
        {
            using (var fillPath = AppleTheme.RoundedRect(new RectangleF(0, 0, fillW, Height - 1), Height / 2f))
            using (var fg = new SolidBrush(AppleTheme.Accent))
                e.Graphics.FillPath(fg, fillPath);
        }
    }
}

internal sealed class FileBadge : Control
{
    public string LabelText = "FILE";
    public Color BadgeColor = Color.FromArgb(142, 142, 147);

    public FileBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(40, 40);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 10f))
        using (var brush = new SolidBrush(BadgeColor))
            e.Graphics.FillPath(brush, path);
        using (var f = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold))
            TextRenderer.DrawText(e.Graphics, LabelText, f, ClientRectangle, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class RoundedImageBox : Control
{
    Image image;
    bool hovered;
    public Image Thumbnail
    {
        get { return image; }
        set
        {
            var old = image;
            image = value;
            if (old != null && !Object.ReferenceEquals(old, value)) old.Dispose();
            Invalidate();
        }
    }

    public RoundedImageBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using (var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 11f))
        {
            if (image != null)
            {
                var prevClip = e.Graphics.Clip;
                e.Graphics.SetClip(path);
                e.Graphics.DrawImage(image, new Rectangle(0, 0, Width, Height));
                e.Graphics.Clip = prevClip;
            }
            else
            {
                using (var bg = new SolidBrush(AppleTheme.SoftFill))
                    e.Graphics.FillPath(bg, path);
            }
            using (var pen = new Pen(hovered ? AppleTheme.Accent : AppleTheme.Hairline, hovered ? 1.5f : 1f))
                e.Graphics.DrawPath(pen, path);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && image != null) { image.Dispose(); image = null; }
        base.Dispose(disposing);
    }
}

internal class ComposeBox : TextBox
{
    public Func<bool> OnPasteIntercept;

    public ComposeBox()
    {
        ShortcutsEnabled = true;
        var menu = new ContextMenuStrip();
        var undo = menu.Items.Add("撤销", null, (s, e) => Undo());
        menu.Items.Add(new ToolStripSeparator());
        var cut = menu.Items.Add("剪切", null, (s, e) => Cut());
        var copy = menu.Items.Add("复制", null, (s, e) => Copy());
        var paste = menu.Items.Add("粘贴", null, (s, e) => PasteOrIntercept());
        menu.Items.Add("全选", null, (s, e) => SelectAll());
        menu.Opening += (s, e) =>
        {
            undo.Enabled = CanUndo;
            cut.Enabled = copy.Enabled = SelectionLength > 0;
            try { paste.Enabled = Clipboard.ContainsText() || Clipboard.ContainsImage() || Clipboard.ContainsFileDropList(); }
            catch { paste.Enabled = false; }
        };
        ContextMenuStrip = menu;
        Disposed += (s, e) => menu.Dispose();
    }

    void PasteOrIntercept()
    {
        if (OnPasteIntercept != null && OnPasteIntercept()) return;
        Paste();
    }

    public bool IsComposing { get; private set; }
    int compositionEnded = Environment.TickCount - 1000;
    public bool CanSubmit { get { return !IsComposing && unchecked(Environment.TickCount - compositionEnded) > 100; } }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x010D) IsComposing = true;
        if (message.Msg == 0x010E) { IsComposing = false; compositionEnded = Environment.TickCount; }
        if (message.Msg == 0x0302) // WM_PASTE
        {
            if (OnPasteIntercept != null && OnPasteIntercept()) return;
        }
        base.WndProc(ref message);
    }
}

internal sealed class MessageCard : Panel
{
    readonly CardPanel bubble = new CardPanel();
    readonly Label caption = new Label();
    readonly TextBox content = new TextBox
    {
        Multiline = true,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        WordWrap = true,
        ScrollBars = ScrollBars.None,
        ShortcutsEnabled = true,
        HideSelection = false,
        Cursor = Cursors.IBeam
    };
    readonly Label metaLabel = new Label();
    readonly FileBadge fileBadge = new FileBadge();
    readonly RoundedImageBox previewBox = new RoundedImageBox();
    public readonly FlowLayoutPanel Actions = new FlowLayoutPanel();
    readonly bool mine;
    readonly bool isFile;
    bool hasThumbnail;
    Size thumbSize = Size.Empty;
    int fittedWidth = -1;

    public event EventHandler PreviewClicked;

    public MessageCard(bool mine, string text, string time, Font bodyFont, Font smallFont, bool isFile, long fileSize)
    {
        this.mine = mine;
        this.isFile = isFile;
        DoubleBuffered = true;
        BackColor = AppleTheme.Surface;
        Margin = new Padding(0, 0, 0, 14);

        caption.Text = time;
        caption.ForeColor = AppleTheme.Muted;
        caption.Font = smallFont;
        caption.BackColor = AppleTheme.Surface;
        caption.TextAlign = mine ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;

        bubble.Radius = isFile ? 15 : 17;
        if (isFile)
        {
            bubble.FillColor = mine ? AppleTheme.FileMineBg : AppleTheme.FilePeerBg;
            bubble.BorderColor = mine ? AppleTheme.FileMineBorder : AppleTheme.Hairline;
            bubble.DrawBorder = true;
            content.ForeColor = AppleTheme.Ink;
        }
        else
        {
            bubble.FillColor = mine ? AppleTheme.Accent : AppleTheme.BubblePeer;
            bubble.BorderColor = bubble.FillColor;
            bubble.DrawBorder = false;
            content.ForeColor = mine ? Color.White : AppleTheme.Ink;
        }

        content.BackColor = bubble.FillColor;
        content.Text = (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
        content.Font = bodyFont;

        Actions.BackColor = AppleTheme.Surface;
        Actions.WrapContents = true;
        Actions.Margin = Padding.Empty;
        Actions.Padding = Padding.Empty;

        bubble.Controls.Add(content);
        if (isFile)
        {
            ApplyFileBadgeStyle(text ?? "");
            metaLabel.Text = fileSize > 0 ? AppleTheme.FormatSize(fileSize) : "共享文件";
            metaLabel.Font = smallFont;
            metaLabel.ForeColor = AppleTheme.Muted;
            metaLabel.BackColor = bubble.FillColor;
            bubble.Controls.Add(fileBadge);
            bubble.Controls.Add(metaLabel);
            previewBox.Visible = false;
            previewBox.Click += (s, e) => { if (PreviewClicked != null) PreviewClicked(this, EventArgs.Empty); };
            bubble.Controls.Add(previewBox);
        }

        Controls.Add(caption);
        Controls.Add(bubble);
        Controls.Add(Actions);
    }

    void ApplyFileBadgeStyle(string filename)
    {
        string ext = Path.GetExtension(filename).TrimStart('.').ToUpperInvariant();
        if (ext.Length > 4) ext = ext.Substring(0, 4);
        if (String.IsNullOrEmpty(ext)) ext = "FILE";
        fileBadge.LabelText = ext;
        if (new[] { "JPG", "JPEG", "PNG", "GIF", "WEBP", "BMP", "HEIC", "AVIF" }.Contains(ext))
            fileBadge.BadgeColor = Color.FromArgb(52, 199, 89);
        else if (ext == "PDF")
            fileBadge.BadgeColor = Color.FromArgb(255, 59, 48);
        else if (new[] { "ZIP", "RAR", "7Z", "TAR", "GZ" }.Contains(ext))
            fileBadge.BadgeColor = Color.FromArgb(255, 149, 0);
        else if (new[] { "MP4", "MOV", "MKV", "AVI", "WEBM" }.Contains(ext))
            fileBadge.BadgeColor = Color.FromArgb(175, 82, 222);
        else if (new[] { "DOC", "DOCX", "TXT", "MD", "XLS", "XLSX", "PPT", "PPTX" }.Contains(ext))
            fileBadge.BadgeColor = Color.FromArgb(0, 122, 255);
        else if (ext == "APK")
            fileBadge.BadgeColor = Color.FromArgb(48, 176, 199);
        else
            fileBadge.BadgeColor = Color.FromArgb(142, 142, 147);
    }

    public void SetThumbnail(Image thumb)
    {
        if (!isFile || IsDisposed) { if (thumb != null) thumb.Dispose(); return; }
        previewBox.Thumbnail = thumb;
        hasThumbnail = thumb != null;
        if (hasThumbnail)
        {
            thumbSize = thumb.Size;
            previewBox.Visible = true;
            fileBadge.Visible = false;
        }
        int prevW = fittedWidth;
        fittedWidth = -1;
        if (prevW > 0) Fit(prevW);
    }

    public void SetTextMenu(ContextMenuStrip menu)
    {
        ContextMenuStrip = menu;
        bubble.ContextMenuStrip = menu;
        caption.ContextMenuStrip = menu;
        content.ContextMenuStrip = menu;
    }

    public string SelectedText { get { return content.SelectedText; } }
    public void SelectAllText() { content.Focus(); content.SelectAll(); }

    public void Fit(int width)
    {
        width = Math.Max(220, width);
        if (fittedWidth == width) return;
        fittedWidth = width;
        Width = width;

        int maxBubble = Math.Max(200, (int)(Width * 0.78));
        int bubbleWidth;
        int bubbleHeight;

        if (isFile)
        {
            if (hasThumbnail)
            {
                int maxThumbW = Math.Min(236, Math.Max(160, maxBubble - 24));
                int tw = Math.Min(maxThumbW, Math.Max(120, thumbSize.Width));
                int th = thumbSize.Width > 0 ? Math.Max(80, Math.Min(180, (int)Math.Round(thumbSize.Height * (tw / (double)thumbSize.Width)))) : 140;
                bubbleWidth = Math.Min(Width, Math.Max(tw + 24, 210));
                int textW = bubbleWidth - 24;
                int nameH = TextRenderer.MeasureText(content.Text, content.Font, new Size(textW, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
                previewBox.SetBounds(12, 12, bubbleWidth - 24, th);
                content.SetBounds(12, 12 + th + 8, textW, nameH + 2);
                metaLabel.SetBounds(12, 12 + th + 8 + nameH + 3, textW, 18);
                bubbleHeight = 12 + th + 8 + nameH + 3 + 18 + 10;
            }
            else
            {
                int textMax = Math.Max(130, maxBubble - 74);
                var measured = TextRenderer.MeasureText(content.Text, content.Font, new Size(textMax, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                bubbleWidth = Math.Min(Width, Math.Max(220, measured.Width + 76));
                int textW = Math.Max(120, bubbleWidth - 76);
                int nameH = TextRenderer.MeasureText(content.Text, content.Font, new Size(textW, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
                fileBadge.SetBounds(14, 14, 40, 40);
                content.SetBounds(64, 13, textW, nameH + 2);
                metaLabel.SetBounds(64, 13 + nameH + 3, textW, 18);
                bubbleHeight = Math.Max(68, 13 + nameH + 3 + 18 + 12);
            }
        }
        else
        {
            int textMax = Math.Max(160, maxBubble - 32);
            var measured = TextRenderer.MeasureText(content.Text, content.Font, new Size(textMax, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
            bubbleWidth = Math.Min(Width, Math.Max(92, measured.Width + 32));
            int textW = Math.Max(60, bubbleWidth - 32);
            int textH = TextRenderer.MeasureText(content.Text, content.Font, new Size(textW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
            content.SetBounds(16, 11, textW, textH + 4);
            bubbleHeight = textH + 24;
        }

        int captionHeight = 18;
        int bubbleX = mine ? Width - bubbleWidth : 0;
        caption.SetBounds(0, 0, Width, captionHeight);
        bubble.SetBounds(bubbleX, captionHeight + 3, bubbleWidth, bubbleHeight);

        int totalActionsWidth = 0;
        int maxSingleAction = 0;
        foreach (Control action in Actions.Controls)
        {
            int w = action.Width + action.Margin.Horizontal;
            totalActionsWidth += w;
            if (w > maxSingleAction) maxSingleAction = w;
        }
        int actionWidth = Actions.Controls.Count == 0 ? 0 : Math.Min(Width, Math.Max(maxSingleAction, totalActionsWidth + 2));

        int actionRows = 1;
        int usedWidth = 0;
        int maxRowHeight = 30;
        foreach (Control action in Actions.Controls)
        {
            int w = action.Width + action.Margin.Horizontal;
            int h = action.Height + action.Margin.Vertical;
            if (h > maxRowHeight) maxRowHeight = h;
            if (usedWidth > 0 && usedWidth + w > actionWidth)
            {
                actionRows++;
                usedWidth = 0;
            }
            usedWidth += w;
        }
        int actionHeight = Actions.Controls.Count > 0 ? (maxRowHeight * actionRows + 2) : 0;
        int actionsX = mine ? Math.Max(0, Width - actionWidth) : 0;
        Actions.SetBounds(actionsX, bubble.Bottom + 5, actionWidth, actionHeight);
        Actions.Visible = Actions.Controls.Count > 0;
        Height = Actions.Visible ? Actions.Bottom + 2 : bubble.Bottom + 2;
    }
}

internal sealed class ImageLightbox : Form
{
    public ImageLightbox(string title, Image fullImage, Action onSave, Action onCopy)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 24, 26);
        Size = new Size(860, 640);
        MinimumSize = new Size(480, 360);
        KeyPreview = true;
        KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        var top = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = Color.FromArgb(34, 34, 38), Padding = new Padding(16, 10, 16, 10) };
        var lbl = new Label { Text = title, ForeColor = Color.White, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), AutoSize = true, Location = new Point(16, 15) };
        var copyBtn = new QuietButton { Text = "复制图片", Width = 88, Height = 30, Radius = 8, BackColor = Color.FromArgb(62, 62, 68), ForeColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var saveBtn = new QuietButton { Text = "保存原图", Width = 88, Height = 30, Radius = 8, BackColor = AppleTheme.Accent, ForeColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        copyBtn.Location = new Point(top.Width - 196, 11);
        saveBtn.Location = new Point(top.Width - 100, 11);
        copyBtn.Click += (s, e) => { if (onCopy != null) onCopy(); };
        saveBtn.Click += (s, e) => { if (onSave != null) onSave(); };
        top.Controls.Add(lbl);
        top.Controls.Add(copyBtn);
        top.Controls.Add(saveBtn);

        var pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(24, 24, 26), Image = fullImage, Padding = new Padding(16) };
        Controls.Add(pic);
        Controls.Add(top);
        FormClosed += (s, e) => { if (pic.Image != null) { pic.Image.Dispose(); pic.Image = null; } };
    }
}

internal sealed class SplashForm : Form
{
    readonly System.Windows.Forms.Timer animTimer = new System.Windows.Forms.Timer { Interval = 16 };
    string stageText = "正在启动近传…";
    double targetProgress = 0.14;
    double displayProgress = 0.04;
    double shimmerPhase = 0.0;
    double fadeTarget = 1.0;

    public SplashForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(384, 256);
        BackColor = Color.White;
        DoubleBuffered = true;
        ShowInTaskbar = false;
        TopMost = true;
        Opacity = 0.0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        UpdateRoundRegion();

        animTimer.Tick += (s, e) =>
        {
            bool changed = false;
            if (Math.Abs(Opacity - fadeTarget) > 0.01)
            {
                double nextOp = Opacity + (fadeTarget > Opacity ? 0.12 : -0.14);
                Opacity = Math.Max(0.0, Math.Min(1.0, nextOp));
            }
            if (Math.Abs(displayProgress - targetProgress) > 0.002)
            {
                displayProgress += (targetProgress - displayProgress) * 0.16;
                changed = true;
            }
            shimmerPhase += 0.032;
            if (shimmerPhase > 1.6) shimmerPhase = -0.4;
            changed = true;
            if (changed) Invalidate();
        };
        animTimer.Start();
    }

    void UpdateRoundRegion()
    {
        using (var path = AppleTheme.RoundedRect(new RectangleF(0, 0, Width, Height), 24f))
        {
            var old = Region;
            Region = new Region(path);
            if (old != null) old.Dispose();
        }
    }

    public void SetProgress(string text, double fraction)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke((Action)(() => SetProgress(text, fraction))); } catch { }
            return;
        }
        if (!String.IsNullOrEmpty(text)) stageText = text;
        targetProgress = Math.Max(targetProgress, Math.Max(0.0, Math.Min(1.0, fraction)));
        Invalidate();
    }

    public async Task FadeOutAndCloseAsync()
    {
        if (IsDisposed) return;
        fadeTarget = 0.0;
        for (int i = 0; i < 12 && !IsDisposed && Opacity > 0.03; i++)
            await Task.Delay(16);
        if (!IsDisposed)
        {
            animTimer.Stop();
            Close();
            Dispose();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // Luminous Apple sheet backdrop
        var fullRect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using (var bgPath = AppleTheme.RoundedRect(fullRect, 23.5f))
        using (var bgGrad = new LinearGradientBrush(fullRect, Color.White, Color.FromArgb(246, 247, 250), 90f))
        using (var border = new Pen(Color.FromArgb(224, 224, 232), 1.2f))
        {
            g.FillPath(bgGrad, bgPath);
            g.DrawPath(border, bgPath);
        }

        // Soft blue glow behind app squircle icon
        int iconSize = 68;
        int iconX = (Width - iconSize) / 2;
        int iconY = 34;
        using (var glowPath = AppleTheme.RoundedRect(new RectangleF(iconX - 2, iconY + 5, iconSize + 4, iconSize + 2), 19f))
        using (var glow = new SolidBrush(Color.FromArgb(36, 0, 122, 255)))
            g.FillPath(glow, glowPath);

        // Apple blue gradient squircle icon
        var iconRect = new RectangleF(iconX, iconY, iconSize, iconSize);
        using (var iconPath = AppleTheme.RoundedRect(iconRect, 18f))
        using (var iconGrad = new LinearGradientBrush(iconRect, Color.FromArgb(62, 168, 255), Color.FromArgb(0, 104, 255), 90f))
            g.FillPath(iconGrad, iconPath);

        // Crisp white transfer glyphs inside icon
        using (var pen = new Pen(Color.White, 3.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            float cx = Width / 2f;
            float y1 = iconY + 26f;
            float y2 = iconY + 42f;
            g.DrawLine(pen, cx - 14f, y1, cx + 13f, y1);
            g.DrawLines(pen, new[] { new PointF(cx + 6f, y1 - 7f), new PointF(cx + 13.5f, y1), new PointF(cx + 6f, y1 + 7f) });
            g.DrawLine(pen, cx + 14f, y2, cx - 13f, y2);
            g.DrawLines(pen, new[] { new PointF(cx - 6f, y2 - 7f), new PointF(cx - 13.5f, y2), new PointF(cx - 6f, y2 + 7f) });
        }

        // Title & subtitle
        using (var titleF = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold))
            TextRenderer.DrawText(g, "近传", titleF, new Rectangle(0, 112, Width, 34), AppleTheme.Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        using (var subF = new Font("Microsoft YaHei UI", 9.5f))
            TextRenderer.DrawText(g, "手机与电脑 · 安全加密互传", subF, new Rectangle(0, 146, Width, 22), AppleTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        // Sleek Apple progress capsule
        int barW = 224, barH = 5;
        int barX = (Width - barW) / 2;
        int barY = 182;
        var trackRect = new RectangleF(barX, barY, barW, barH);
        using (var trackPath = AppleTheme.RoundedRect(trackRect, barH / 2f))
        using (var trackBrush = new SolidBrush(Color.FromArgb(233, 233, 239)))
            g.FillPath(trackBrush, trackPath);

        float fillW = Math.Max(14f, (float)(barW * displayProgress));
        var fillRect = new RectangleF(barX, barY, Math.Min(barW, fillW), barH);
        using (var fillPath = AppleTheme.RoundedRect(fillRect, barH / 2f))
        using (var fillBrush = new SolidBrush(AppleTheme.Accent))
        {
            g.FillPath(fillBrush, fillPath);
            // Subtle gliding specular sheen
            float sx = barX + (float)(shimmerPhase * barW);
            var sheenRect = new RectangleF(sx - 28f, barY, 56f, barH);
            var prev = g.Clip;
            g.SetClip(fillPath);
            using (var sheen = new LinearGradientBrush(sheenRect, Color.FromArgb(0, 255, 255, 255), Color.FromArgb(115, 255, 255, 255), 0f))
            {
                var blend = new ColorBlend(3);
                blend.Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(125, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) };
                blend.Positions = new[] { 0f, 0.5f, 1f };
                sheen.InterpolationColors = blend;
                g.FillRectangle(sheen, sheenRect);
            }
            g.Clip = prev;
        }

        // Live stage caption & subtle version footer
        using (var stageF = new Font("Microsoft YaHei UI", 8.5f))
            TextRenderer.DrawText(g, stageText, stageF, new Rectangle(24, 196, Width - 48, 22), AppleTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        using (var verF = new Font("Microsoft YaHei UI", 7.5f))
            TextRenderer.DrawText(g, "v2.2 · 端到端加密", verF, new Rectangle(0, 224, Width, 18), Color.FromArgb(174, 174, 178),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { animTimer.Stop(); animTimer.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class TunnelSettingsDialog : Form
{
    readonly RadioButton quickRadio = new RadioButton();
    readonly RadioButton namedRadio = new RadioButton();
    readonly TextBox urlBox = new TextBox();
    readonly TextBox tokenBox = new TextBox();
    readonly Label errorLabel = new Label();
    readonly QuietButton saveBtn = new QuietButton();

    public TunnelSettingsDialog(string currentMode, string currentUrl, bool hasToken, int serverPort,
        Func<string, string, string, Task> onSave)
    {
        Text = "外网隧道设置";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = AppleTheme.WindowBg;
        ForeColor = AppleTheme.Ink;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        ClientSize = new Size(476, 444);

        var title = new Label
        {
            Text = "外网访问模式",
            Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
            ForeColor = AppleTheme.Ink,
            AutoSize = true,
            Location = new Point(22, 18)
        };
        var sub = new Label
        {
            Text = "解决临时隧道 429 限流，或固定域名实现手机流量自动重连",
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = AppleTheme.Muted,
            AutoSize = true,
            Location = new Point(22, 46)
        };
        Controls.Add(title);
        Controls.Add(sub);

        var modeCard = new CardPanel
        {
            Location = new Point(20, 76),
            Size = new Size(436, 86),
            FillColor = AppleTheme.Surface,
            BorderColor = AppleTheme.Hairline,
            Radius = 14
        };
        quickRadio.Text = "免费临时隧道（免账号即用，代理共享节点偶发 429 限流）";
        quickRadio.AutoSize = true;
        quickRadio.Location = new Point(16, 16);
        quickRadio.BackColor = AppleTheme.Surface;
        namedRadio.Text = "固定隧道 Token（永久免限流 · 固定域名 · 流量也可自动重连）";
        namedRadio.AutoSize = true;
        namedRadio.Location = new Point(16, 48);
        namedRadio.BackColor = AppleTheme.Surface;
        modeCard.Controls.Add(quickRadio);
        modeCard.Controls.Add(namedRadio);
        Controls.Add(modeCard);

        var cfgCard = new CardPanel
        {
            Location = new Point(20, 174),
            Size = new Size(436, 198),
            FillColor = AppleTheme.Surface,
            BorderColor = AppleTheme.Hairline,
            Radius = 14
        };
        var lblUrl = new Label { Text = "公网域名（HTTPS）", Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold), ForeColor = AppleTheme.Ink, AutoSize = true, Location = new Point(16, 14), BackColor = AppleTheme.Surface };
        urlBox.SetBounds(16, 36, 404, 26);
        urlBox.BorderStyle = BorderStyle.FixedSingle;
        urlBox.Text = currentUrl ?? "";

        var lblTok = new Label
        {
            Text = hasToken ? "隧道 Token（已保存，留空则保持不变）" : "隧道 Token（来自 Cloudflare Zero Trust）",
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
            ForeColor = AppleTheme.Ink,
            AutoSize = true,
            Location = new Point(16, 72),
            BackColor = AppleTheme.Surface
        };
        tokenBox.SetBounds(16, 94, 404, 26);
        tokenBox.BorderStyle = BorderStyle.FixedSingle;
        tokenBox.UseSystemPasswordChar = true;

        var guide = new Label
        {
            Text = "配置方法（约 1 分钟，完全免费）：\n" +
                   "1. 登录 Cloudflare Zero Trust → Networks → Tunnels → 新建 Cloudflared 隧道\n" +
                   "2. 复制安装命令里的 Token 粘到上方；添加 Public Hostname 指向 https://127.0.0.1:" + serverPort + "\n" +
                   "3. 在 Additional application settings → TLS 中勾选「No TLS Verify」后保存",
            Font = new Font("Microsoft YaHei UI", 8f),
            ForeColor = AppleTheme.Muted,
            Location = new Point(16, 128),
            Size = new Size(404, 64),
            BackColor = AppleTheme.Surface
        };
        cfgCard.Controls.Add(lblUrl);
        cfgCard.Controls.Add(urlBox);
        cfgCard.Controls.Add(lblTok);
        cfgCard.Controls.Add(tokenBox);
        cfgCard.Controls.Add(guide);
        Controls.Add(cfgCard);

        errorLabel.Font = new Font("Microsoft YaHei UI", 8.5f);
        errorLabel.ForeColor = AppleTheme.Red;
        errorLabel.Location = new Point(22, 378);
        errorLabel.Size = new Size(432, 20);
        errorLabel.AutoEllipsis = true;
        Controls.Add(errorLabel);

        var cancelBtn = new QuietButton
        {
            Text = "取消",
            Width = 84,
            Height = 32,
            Radius = 10,
            Location = new Point(272, 402),
            BackColor = AppleTheme.SoftFill,
            ForeColor = AppleTheme.Ink
        };
        cancelBtn.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

        saveBtn.Text = "保存设置";
        saveBtn.Width = 92;
        saveBtn.Height = 32;
        saveBtn.Radius = 10;
        saveBtn.Location = new Point(364, 402);
        saveBtn.BackColor = AppleTheme.Accent;
        saveBtn.ForeColor = Color.White;
        saveBtn.Click += async (s, e) =>
        {
            errorLabel.Text = "";
            saveBtn.Enabled = false;
            try
            {
                string mode = namedRadio.Checked ? "named" : "quick";
                await onSave(mode, urlBox.Text.Trim(), tokenBox.Text.Trim());
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                errorLabel.Text = ex.Message;
            }
            finally { saveBtn.Enabled = true; }
        };
        Controls.Add(cancelBtn);
        Controls.Add(saveBtn);

        Action syncEnable = () =>
        {
            bool named = namedRadio.Checked;
            urlBox.Enabled = named;
            tokenBox.Enabled = named;
            cfgCard.FillColor = named ? AppleTheme.Surface : Color.FromArgb(248, 248, 250);
            cfgCard.Invalidate();
        };
        quickRadio.CheckedChanged += (s, e) => syncEnable();
        namedRadio.CheckedChanged += (s, e) => syncEnable();
        if (currentMode == "named") namedRadio.Checked = true;
        else quickRadio.Checked = true;
        syncEnable();
    }
}

internal sealed class DesktopClient : Form
{
    readonly SmoothFlowPanel messages = new SmoothFlowPanel();
    readonly FlowLayoutPanel approvals = new FlowLayoutPanel();
    readonly ComposeBox input = new ComposeBox();
    readonly Label status = new Label();
    readonly StatusDot statusDot = new StatusDot();
    readonly Label badgePill = new Label();
    readonly Label address = new Label();
    readonly Label trustInfo = new Label();
    readonly PictureBox qr = new PictureBox();
    readonly Button send = new QuietButton();
    readonly Button attach = new QuietButton();
    readonly Label tunnelState = new Label();
    readonly Label tunnelUrl = new Label();
    readonly AppleToggleSwitch tunnelSwitch = new AppleToggleSwitch();
    readonly QuietButton tunnelSettingsButton = new QuietButton();
    readonly QuietButton tunnelRetryButton = new QuietButton();
    readonly QuietButton meshQrButton = new QuietButton();
    readonly QuietButton toggleSideButton = new QuietButton();
    readonly CardPanel dropBanner = new CardPanel();
    readonly Panel progressPanel = new Panel();
    readonly Label progressLabel = new Label();
    readonly AppleProgressBar progressBar = new AppleProgressBar();
    readonly QuietButton cancelTransferButton = new QuietButton();
    readonly TableLayoutPanel mainLayout = new TableLayoutPanel();
    readonly Panel sideHost = new Panel();
    readonly CardPanel composerBoxFrame = new CardPanel();
    readonly NotifyIcon trayIcon = new NotifyIcon();
    readonly ToolTip tips = new ToolTip();

    readonly Dictionary<string, MessageCard> messageViews = new Dictionary<string, MessageCard>();
    readonly HashSet<string> previewLoading = new HashSet<string>();
    Dictionary<string, object>[] lastEntries = new Dictionary<string, object>[0];
    readonly Label emptyHint = new Label();
    readonly Button older = new QuietButton();
    readonly Label shortcutHint = new Label();
    readonly CheckBox enterSends = new CheckBox();
    readonly Font bodyFont = new Font("Microsoft YaHei UI", 10.5f);
    readonly Font smallFont = new Font("Microsoft YaHei UI", 8.5f);
    readonly Font titleFont = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
    readonly Font sectionFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);

    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer transferTimer = new System.Windows.Forms.Timer { Interval = 250 };
    readonly System.Windows.Forms.Timer resizeTimer = new System.Windows.Forms.Timer { Interval = 100 };

    string origin, pipeName, pipeToken, previous = "", messageId, messageText;
    string activeTransferId;
    string currentTunnelUrl = "", currentLanUrl = "", currentMeshUrl = "";
    string currentTunnelMode = "quick", currentNamedUrl = "";
    bool currentTunnelHasToken, useMeshQr;
    int currentServerPort = 7863;
    bool refreshing, sending, connected, sendFailed, tunnelActive, sidebarCollapsed, exiting, shownTrayHint, connectStarted;
    public Action<string, double> OnStartupProgress;
    int visibleLimit = 100;
    int renderVersion;
    bool scrollToLatest;
    string dataRoot;
    string lastSaveDir;
    EventWaitHandle wakeHandle;

    internal static string ResolveAppRoot()
    {
        string explicitDir = Environment.GetEnvironmentVariable("JINCHUAN_APP_DIR");
        if (!String.IsNullOrEmpty(explicitDir)) return Path.GetFullPath(explicitDir);
        string exe = Assembly.GetExecutingAssembly().Location;
        return Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory;
    }

    internal static string ResolveDataRoot()
    {
        string explicitDir = Environment.GetEnvironmentVariable("JINCHUAN_DATA_DIR");
        if (!String.IsNullOrEmpty(explicitDir)) return Path.GetFullPath(explicitDir);
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!String.IsNullOrEmpty(local) && !local.StartsWith("C:\\Users\\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(local, "JinChuan");
        string appRoot = ResolveAppRoot();
        if (appRoot.StartsWith("D:\\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(appRoot, "Data");
        if (Directory.Exists("D:\\"))
            return @"D:\JinChuan\Data";
        if (String.IsNullOrEmpty(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "JinChuan");
    }

    internal static string ResolveDownloadsRoot()
    {
        string appRoot = ResolveAppRoot();
        if (appRoot.StartsWith("D:\\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(appRoot, "Downloads");
        if (Directory.Exists("D:\\"))
            return @"D:\JinChuan\Downloads";
        return Path.Combine(ResolveDataRoot(), "Downloads");
    }

    public DesktopClient()
    {
        Text = "近传 · 手机与电脑";
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = AppleTheme.WindowBg;
        ForeColor = AppleTheme.Ink;
        DoubleBuffered = true;
        Size = new Size(1120, 780);
        MinimumSize = new Size(880, 640);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        lastSaveDir = ResolveDownloadsRoot();

        // Root frame: Top macOS bar (58px) + Workspace
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, BackColor = AppleTheme.WindowBg };
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(frame);

        // === TOP BAR ===
        var topBar = new Panel { Dock = DockStyle.Fill, BackColor = AppleTheme.TopBarBg };
        topBar.Paint += (s, e) =>
        {
            using (var pen = new Pen(AppleTheme.Hairline))
                e.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
        };
        var appBadge = new AppleAppBadge { Location = new Point(20, 12) };
        var title = new Label { Text = "近传", Font = titleFont, ForeColor = AppleTheme.Ink, AutoSize = true, Location = new Point(62, 13), BackColor = Color.Transparent };
        statusDot.Location = new Point(126, 25);
        status.Location = new Point(142, 20);
        status.Size = new Size(460, 22);
        status.Text = "正在启动加密连接…";
        status.ForeColor = AppleTheme.Muted;
        status.AutoEllipsis = true;
        status.BackColor = Color.Transparent;

        badgePill.AutoSize = true;
        badgePill.Font = smallFont;
        badgePill.Padding = new Padding(8, 3, 8, 3);
        badgePill.BackColor = AppleTheme.GreenSoft;
        badgePill.ForeColor = Color.FromArgb(24, 134, 62);
        badgePill.Location = new Point(360, 18);
        badgePill.Visible = false;

        var openDownloadsBtn = new QuietButton
        {
            Text = "下载目录",
            Width = 84,
            Height = 30,
            Radius = 9,
            BackColor = AppleTheme.SoftFill,
            ForeColor = AppleTheme.Ink,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        openDownloadsBtn.Click += (s, e) => OpenDownloadsFolder();

        toggleSideButton.Text = "收起侧栏";
        toggleSideButton.Width = 84;
        toggleSideButton.Height = 30;
        toggleSideButton.Radius = 9;
        toggleSideButton.BackColor = AppleTheme.AccentSoft;
        toggleSideButton.ForeColor = AppleTheme.Accent;
        toggleSideButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        toggleSideButton.Click += (s, e) => ToggleSidebar();

        topBar.Controls.Add(appBadge);
        topBar.Controls.Add(title);
        topBar.Controls.Add(statusDot);
        topBar.Controls.Add(status);
        topBar.Controls.Add(badgePill);
        topBar.Controls.Add(openDownloadsBtn);
        topBar.Controls.Add(toggleSideButton);
        topBar.Resize += (s, e) =>
        {
            toggleSideButton.Location = new Point(topBar.ClientSize.Width - 104, 14);
            openDownloadsBtn.Location = new Point(topBar.ClientSize.Width - 196, 14);
            status.Width = Math.Max(140, openDownloadsBtn.Left - status.Left - 16);
        };
        frame.Controls.Add(topBar, 0, 0);

        // === MAIN WORKSPACE ===
        mainLayout.Dock = DockStyle.Fill;
        mainLayout.Padding = new Padding(18, 14, 18, 16);
        mainLayout.ColumnCount = 2;
        mainLayout.BackColor = AppleTheme.WindowBg;
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 304));
        frame.Controls.Add(mainLayout, 0, 1);

        // === LEFT: CONVERSATION SHEET ===
        var chatCard = new CardPanel
        {
            Dock = DockStyle.Fill,
            FillColor = AppleTheme.Surface,
            BorderColor = AppleTheme.Hairline,
            Radius = 16,
            Margin = new Padding(0, 0, 14, 0),
            Padding = new Padding(6, 8, 6, 8)
        };
        var conversation = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, BackColor = AppleTheme.Surface };
        conversation.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Drop banner
        conversation.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // Messages
        conversation.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Progress strip
        conversation.RowStyles.Add(new RowStyle(SizeType.Absolute, 142)); // Composer
        chatCard.Controls.Add(conversation);
        mainLayout.Controls.Add(chatCard, 0, 0);

        // Drop banner
        dropBanner.Dock = DockStyle.Fill;
        dropBanner.Height = 38;
        dropBanner.FillColor = AppleTheme.AccentSoft;
        dropBanner.BorderColor = Color.FromArgb(180, 214, 255);
        dropBanner.Radius = 10;
        dropBanner.Margin = new Padding(12, 10, 12, 0);
        dropBanner.Visible = false;
        dropBanner.Controls.Add(new Label
        {
            Text = "松开鼠标，立即将文件发送给手机",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = AppleTheme.Accent,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            BackColor = Color.Transparent
        });
        conversation.Controls.Add(dropBanner, 0, 0);

        // Messages area
        messages.Dock = DockStyle.Fill;
        messages.FlowDirection = FlowDirection.TopDown;
        messages.WrapContents = false;
        messages.AutoScroll = true;
        messages.Padding = new Padding(20, 16, 20, 12);
        messages.BackColor = AppleTheme.Surface;
        messages.AllowDrop = true;
        conversation.Controls.Add(messages, 0, 1);

        emptyHint.Text = "发一句话、Ctrl+V 粘贴截图，或直接把文件拖到这里";
        emptyHint.ForeColor = AppleTheme.Muted;
        emptyHint.Font = new Font("Microsoft YaHei UI", 10.5f);
        emptyHint.AutoSize = true;
        emptyHint.Margin = new Padding(12, 64, 0, 0);
        messages.Controls.Add(emptyHint);

        older.Text = "加载更早的消息";
        older.Width = 148;
        older.Height = 30;
        older.BackColor = AppleTheme.AccentSoft;
        older.ForeColor = AppleTheme.Accent;
        older.Margin = new Padding(0, 0, 0, 14);
        older.Visible = false;
        older.Click += async (sender, args) => { visibleLimit += 100; await Render(lastEntries); };
        messages.Controls.Add(older);

        // Progress strip (auto-shown during uploads/downloads)
        progressPanel.Dock = DockStyle.Fill;
        progressPanel.Height = 46;
        progressPanel.BackColor = AppleTheme.TopBarBg;
        progressPanel.Visible = false;
        progressPanel.Paint += (s, e) =>
        {
            using (var pen = new Pen(AppleTheme.Hairline))
                e.Graphics.DrawLine(pen, 0, 0, progressPanel.Width, 0);
        };
        progressLabel.AutoEllipsis = true;
        progressLabel.Font = smallFont;
        progressLabel.ForeColor = AppleTheme.Ink;
        progressLabel.BackColor = Color.Transparent;
        cancelTransferButton.Text = "取消";
        cancelTransferButton.Width = 58;
        cancelTransferButton.Height = 26;
        cancelTransferButton.Radius = 8;
        cancelTransferButton.BackColor = AppleTheme.RedSoft;
        cancelTransferButton.ForeColor = AppleTheme.Red;
        cancelTransferButton.Click += async (s, e) =>
        {
            string tid = activeTransferId;
            if (!String.IsNullOrEmpty(tid))
            {
                try { await Task.Run(() => Request("/api/transfers/" + tid + "/cancel", "POST", new byte[0])); }
                catch { }
            }
        };
        progressPanel.Controls.Add(progressLabel);
        progressPanel.Controls.Add(progressBar);
        progressPanel.Controls.Add(cancelTransferButton);
        progressPanel.Resize += (s, e) =>
        {
            int w = progressPanel.ClientSize.Width;
            cancelTransferButton.Location = new Point(Math.Max(100, w - 74), 10);
            progressLabel.SetBounds(16, 7, Math.Max(80, cancelTransferButton.Left - 28), 18);
            progressBar.SetBounds(16, 29, Math.Max(80, cancelTransferButton.Left - 28), 6);
        };
        conversation.Controls.Add(progressPanel, 0, 2);

        // === COMPOSER ===
        var composer = new Panel { Dock = DockStyle.Fill, BackColor = AppleTheme.Surface, Padding = new Padding(14, 10, 14, 12), AllowDrop = true };
        composer.Paint += (s, e) =>
        {
            using (var pen = new Pen(AppleTheme.Hairline))
                e.Graphics.DrawLine(pen, 0, 0, composer.Width, 0);
        };

        composerBoxFrame.FillColor = AppleTheme.WindowBg;
        composerBoxFrame.BorderColor = AppleTheme.InputBorder;
        composerBoxFrame.Radius = 13;

        input.Multiline = true;
        input.AcceptsReturn = true;
        input.BorderStyle = BorderStyle.None;
        input.BackColor = AppleTheme.WindowBg;
        input.ForeColor = AppleTheme.Ink;
        input.Font = bodyFont;
        input.MaxLength = 10000;
        input.ImeMode = ImeMode.On;
        input.ScrollBars = ScrollBars.Vertical;
        input.GotFocus += (s, e) => { composerBoxFrame.BorderColor = AppleTheme.Accent; composerBoxFrame.Invalidate(); };
        input.LostFocus += (s, e) => { composerBoxFrame.BorderColor = AppleTheme.InputBorder; composerBoxFrame.Invalidate(); };
        input.OnPasteIntercept = () => HandleRichClipboardPaste();
        input.TextChanged += (sender, args) =>
        {
            if (sendFailed) { sendFailed = false; send.Text = "发送"; UpdateShortcutHint(); }
        };
        input.KeyDown += async (sender, args) =>
        {
            if (args.KeyCode == Keys.Enter && input.CanSubmit && (args.Control || (enterSends.Checked && !args.Shift)))
            {
                args.SuppressKeyPress = true;
                await SendText();
            }
        };
        composerBoxFrame.Controls.Add(input);
        composer.Controls.Add(composerBoxFrame);

        attach.Enabled = false;
        send.Enabled = false;
        attach.Text = "＋  图片 / 文件";
        attach.BackColor = AppleTheme.SoftFill;
        attach.ForeColor = AppleTheme.Ink;
        attach.Height = 32;
        attach.Width = 122;
        ((QuietButton)attach).Radius = 16;
        attach.Click += async (s, e) => await SendFiles();

        send.Text = "发送";
        send.BackColor = AppleTheme.Accent;
        send.ForeColor = Color.White;
        send.Height = 32;
        send.Width = 84;
        ((QuietButton)send).Radius = 16;
        send.Click += async (s, e) => await SendText();

        enterSends.Text = "Enter 发送";
        enterSends.Checked = true;
        enterSends.AutoSize = true;
        enterSends.Font = smallFont;
        enterSends.ForeColor = AppleTheme.Muted;
        enterSends.BackColor = AppleTheme.Surface;
        enterSends.CheckedChanged += (sender, args) => UpdateShortcutHint();

        shortcutHint.Text = "Shift + Enter 换行 · 支持拖拽 / 粘贴截图";
        shortcutHint.Font = smallFont;
        shortcutHint.ForeColor = AppleTheme.Muted;
        shortcutHint.AutoSize = true;
        shortcutHint.BackColor = AppleTheme.Surface;

        composer.Controls.Add(attach);
        composer.Controls.Add(shortcutHint);
        composer.Controls.Add(enterSends);
        composer.Controls.Add(send);
        composer.Resize += (s, e) =>
        {
            int w = composer.ClientSize.Width;
            composerBoxFrame.SetBounds(14, 12, Math.Max(120, w - 28), 72);
            input.SetBounds(12, 8, Math.Max(80, composerBoxFrame.Width - 24), 56);
            attach.SetBounds(14, 94, 122, 32);
            send.SetBounds(Math.Max(150, w - 98), 94, 84, 32);
            enterSends.Location = new Point(Math.Max(148, send.Left - 92), 101);
            shortcutHint.Location = new Point(146, 102);
            int avail = enterSends.Left - shortcutHint.Left - 10;
            string fullHint = enterSends.Checked ? "Shift + Enter 换行 · 拖拽 / 贴截图" : "Ctrl + Enter 发送 · 拖拽 / 贴截图";
            string shortHint = enterSends.Checked ? "Shift + Enter 换行" : "Ctrl + Enter 发送";
            if (!sendFailed)
            {
                if (TextRenderer.MeasureText(fullHint, smallFont).Width <= avail)
                {
                    shortcutHint.Text = fullHint;
                    shortcutHint.Visible = true;
                }
                else if (TextRenderer.MeasureText(shortHint, smallFont).Width <= avail)
                {
                    shortcutHint.Text = shortHint;
                    shortcutHint.Visible = true;
                }
                else
                {
                    shortcutHint.Visible = false;
                }
            }
        };
        conversation.Controls.Add(composer, 0, 3);

        // === RIGHT: COLLAPSIBLE APPLE SIDEBAR ===
        sideHost.Dock = DockStyle.Fill;
        sideHost.BackColor = AppleTheme.WindowBg;
        var sideScroll = new SmoothFlowPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = AppleTheme.WindowBg,
            Padding = new Padding(0)
        };
        sideHost.Controls.Add(sideScroll);
        mainLayout.Controls.Add(sideHost, 1, 0);

        // Card 1: Connection & QR
        var connectCard = new CardPanel
        {
            Size = new Size(286, 10),
            MinimumSize = new Size(286, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = AppleTheme.Surface,
            BorderColor = AppleTheme.Hairline,
            Radius = 16,
            Padding = new Padding(16, 14, 16, 14),
            Margin = new Padding(0, 0, 0, 12)
        };
        var connectFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = AppleTheme.Surface,
            Location = new Point(16, 14),
            Size = new Size(254, 10),
            Margin = Padding.Empty
        };
        connectFlow.Controls.Add(new Label
        {
            Text = "连接设备",
            Font = sectionFont,
            ForeColor = AppleTheme.Ink,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        });

        var qrFrame = new CardPanel
        {
            Width = 254,
            Height = 196,
            FillColor = Color.White,
            BorderColor = AppleTheme.Hairline,
            Radius = 12,
            Margin = new Padding(0, 0, 0, 10)
        };
        qr.Size = new Size(180, 180);
        qr.Location = new Point(37, 8);
        qr.SizeMode = PictureBoxSizeMode.Zoom;
        qr.BackColor = Color.White;
        qrFrame.Controls.Add(qr);
        connectFlow.Controls.Add(qrFrame);

        address.Size = new Size(254, 38);
        address.Font = smallFont;
        address.ForeColor = AppleTheme.Ink;
        address.Cursor = Cursors.Hand;
        address.Margin = new Padding(0, 0, 0, 4);
        address.Click += (s, e) =>
        {
            string url = tunnelActive ? currentTunnelUrl : (useMeshQr && !String.IsNullOrEmpty(currentMeshUrl) ? currentMeshUrl : currentLanUrl);
            if (!String.IsNullOrEmpty(url))
            {
                try { Clipboard.SetText(url); ShowInfo("连接地址已复制"); }
                catch { }
            }
        };
        tips.SetToolTip(address, "点击复制连接地址");
        connectFlow.Controls.Add(address);

        trustInfo.Text = "手机打开近传扫码，确认后自动记住设备";
        trustInfo.Font = smallFont;
        trustInfo.ForeColor = AppleTheme.Muted;
        trustInfo.AutoSize = true;
        trustInfo.MaximumSize = new Size(254, 0);
        trustInfo.Margin = new Padding(0, 0, 0, 4);
        connectFlow.Controls.Add(trustInfo);

        approvals.AutoSize = true;
        approvals.FlowDirection = FlowDirection.TopDown;
        approvals.WrapContents = false;
        approvals.BackColor = AppleTheme.Surface;
        approvals.Margin = new Padding(0, 4, 0, 0);
        connectFlow.Controls.Add(approvals);

        connectCard.Controls.Add(connectFlow);
        sideScroll.Controls.Add(connectCard);

        // Card 2: Remote Access (Apple Toggle Row)
        var tunnelCard = new CardPanel
        {
            Size = new Size(286, 10),
            MinimumSize = new Size(286, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = AppleTheme.Surface,
            BorderColor = AppleTheme.Hairline,
            Radius = 16,
            Padding = new Padding(16, 14, 16, 14),
            Margin = new Padding(0, 0, 0, 12)
        };
        var tunnelFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = AppleTheme.Surface,
            Location = new Point(16, 14),
            Size = new Size(254, 10),
            Margin = Padding.Empty
        };
        var tunnelHeader = new Panel { Width = 254, Height = 28, BackColor = AppleTheme.Surface, Margin = new Padding(0, 0, 0, 4) };
        tunnelHeader.Controls.Add(new Label
        {
            Text = "外网访问",
            Font = sectionFont,
            ForeColor = AppleTheme.Ink,
            AutoSize = true,
            Location = new Point(0, 4)
        });
        tunnelSwitch.Location = new Point(210, 2);
        tunnelSwitch.Click += async (s, e) => await ToggleTunnel();
        tunnelHeader.Controls.Add(tunnelSwitch);
        tunnelFlow.Controls.Add(tunnelHeader);

        tunnelState.Text = "未开启 · 同一 Wi-Fi 直连";
        tunnelState.Font = smallFont;
        tunnelState.ForeColor = AppleTheme.Muted;
        tunnelState.AutoSize = true;
        tunnelState.MaximumSize = new Size(254, 0);
        tunnelFlow.Controls.Add(tunnelState);

        tunnelUrl.Font = smallFont;
        tunnelUrl.ForeColor = AppleTheme.Accent;
        tunnelUrl.AutoSize = true;
        tunnelUrl.MaximumSize = new Size(254, 0);
        tunnelUrl.Cursor = Cursors.Hand;
        tunnelUrl.Margin = new Padding(0, 4, 0, 0);
        tunnelUrl.Visible = false;
        tunnelUrl.Click += (s, e) =>
        {
            if (!String.IsNullOrEmpty(currentTunnelUrl))
            {
                try { Clipboard.SetText(currentTunnelUrl); ShowInfo("公网地址已复制"); }
                catch { }
            }
        };
        tunnelFlow.Controls.Add(tunnelUrl);

        var tunnelRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Width = 254,
            BackColor = AppleTheme.Surface,
            Margin = new Padding(0, 8, 0, 0)
        };
        tunnelSettingsButton.Text = "隧道设置";
        tunnelSettingsButton.Width = 74;
        tunnelSettingsButton.Height = 26;
        tunnelSettingsButton.Radius = 13;
        tunnelSettingsButton.Font = smallFont;
        tunnelSettingsButton.BackColor = AppleTheme.SoftFill;
        tunnelSettingsButton.ForeColor = AppleTheme.Ink;
        tunnelSettingsButton.Margin = new Padding(0, 0, 6, 0);
        tunnelSettingsButton.Click += async (s, e) => await OpenTunnelSettings();

        tunnelRetryButton.Text = "重试";
        tunnelRetryButton.Width = 54;
        tunnelRetryButton.Height = 26;
        tunnelRetryButton.Radius = 13;
        tunnelRetryButton.Font = smallFont;
        tunnelRetryButton.BackColor = AppleTheme.AccentSoft;
        tunnelRetryButton.ForeColor = AppleTheme.Accent;
        tunnelRetryButton.Margin = new Padding(0, 0, 6, 0);
        tunnelRetryButton.Visible = false;
        tunnelRetryButton.Click += async (s, e) => await StartTunnelDirect();

        meshQrButton.Text = "组网直连";
        meshQrButton.Width = 74;
        meshQrButton.Height = 26;
        meshQrButton.Radius = 13;
        meshQrButton.Font = smallFont;
        meshQrButton.BackColor = AppleTheme.GreenSoft;
        meshQrButton.ForeColor = Color.FromArgb(24, 134, 62);
        meshQrButton.Margin = Padding.Empty;
        meshQrButton.Visible = false;
        meshQrButton.Click += async (s, e) =>
        {
            useMeshQr = !useMeshQr;
            meshQrButton.BackColor = useMeshQr ? AppleTheme.Green : AppleTheme.GreenSoft;
            meshQrButton.ForeColor = useMeshQr ? Color.White : Color.FromArgb(24, 134, 62);
            meshQrButton.Text = useMeshQr ? "切回局域网" : "组网直连";
            await LoadQr();
            await RefreshState();
        };
        tunnelRow.Controls.Add(tunnelSettingsButton);
        tunnelRow.Controls.Add(tunnelRetryButton);
        tunnelRow.Controls.Add(meshQrButton);
        tunnelFlow.Controls.Add(tunnelRow);

        tunnelCard.Controls.Add(tunnelFlow);
        sideScroll.Controls.Add(tunnelCard);

        // Card 3: Quick Actions
        var actionsCard = new CardPanel
        {
            Size = new Size(286, 10),
            MinimumSize = new Size(286, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = AppleTheme.Surface,
            BorderColor = AppleTheme.Hairline,
            Radius = 16,
            Padding = new Padding(16, 14, 16, 14),
            Margin = new Padding(0)
        };
        var actionsFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = AppleTheme.Surface,
            Location = new Point(16, 14),
            Size = new Size(254, 10),
            Margin = Padding.Empty
        };

        var copyPair = new QuietButton
        {
            Text = "复制配对信息",
            Width = 254,
            Height = 32,
            Radius = 9,
            BackColor = AppleTheme.AccentSoft,
            ForeColor = AppleTheme.Accent,
            Margin = new Padding(0, 0, 0, 8)
        };
        copyPair.Click += async (s, e) =>
        {
            try
            {
                var state = await Task.Run(() => State());
                var tunnel = (Dictionary<string, object>)state["tunnel"];
                bool active = tunnel != null && tunnel.ContainsKey("active") && tunnel["active"].Equals(true);
                string config;
                if (active && !String.IsNullOrEmpty((string)tunnel["url"]))
                {
                    config = "jinchuan://pair?address=" + Uri.EscapeDataString((string)tunnel["url"]) +
                             "&tls=cloudflare&token=" + (string)state["pairToken"];
                }
                else if (useMeshQr && !String.IsNullOrEmpty(currentMeshUrl))
                {
                    config = "jinchuan://pair?address=" + Uri.EscapeDataString(currentMeshUrl) +
                             "&fingerprint=" + ((string)state["fingerprint"]).Replace(":", "") +
                             "&token=" + (string)state["pairToken"];
                }
                else
                {
                    config = "jinchuan://pair?address=" + Uri.EscapeDataString((string)state["lanUrl"]) +
                             "&fingerprint=" + ((string)state["fingerprint"]).Replace(":", "") +
                             "&token=" + (string)state["pairToken"];
                }
                Clipboard.SetText(config);
                ShowInfo(active ? "公网配对信息已复制，请仅发给自己的手机" : (useMeshQr ? "组网直连配对信息已复制" : "局域网配对信息已复制，请仅发给自己的手机"));
            }
            catch (Exception ex) { ShowError(ex); }
        };
        actionsFlow.Controls.Add(copyPair);

        var rowTwo = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Width = 254,
            Height = 32,
            Margin = Padding.Empty,
            BackColor = AppleTheme.Surface
        };
        var disconnect = new QuietButton
        {
            Text = "断开配对设备",
            Width = 123,
            Height = 32,
            Radius = 9,
            BackColor = AppleTheme.RedSoft,
            ForeColor = AppleTheme.Red,
            Margin = new Padding(0, 0, 8, 0)
        };
        disconnect.Click += async (s, e) =>
        {
            if (MessageBox.Show(this, "断开当前手机并取消自动重连信任？\n之后需要重新扫码连接。", "断开配对", MessageBoxButtons.OKCancel) != DialogResult.OK)
                return;
            try
            {
                await Task.Run(() => Request("/api/disconnect", "POST", new byte[0]));
                previous = "";
                await RefreshState();
                await LoadQr();
                ShowInfo("已断开并撤销设备信任");
            }
            catch (Exception ex) { ShowError(ex); }
        };

        var clearText = new QuietButton
        {
            Text = "清理文字记录",
            Width = 123,
            Height = 32,
            Radius = 9,
            BackColor = AppleTheme.SoftFill,
            ForeColor = AppleTheme.Ink,
            Margin = Padding.Empty
        };
        clearText.Click += async (s, e) =>
        {
            if (MessageBox.Show(this, "删除本机全部文字消息？", "清理记录", MessageBoxButtons.OKCancel) != DialogResult.OK)
                return;
            try
            {
                await Task.Run(() => Request("/api/clear-messages", "POST", new byte[0]));
                await RefreshState();
                ShowInfo("文字记录已清理");
            }
            catch (Exception ex) { ShowError(ex); }
        };
        rowTwo.Controls.Add(disconnect);
        rowTwo.Controls.Add(clearText);
        actionsFlow.Controls.Add(rowTwo);

        actionsCard.Controls.Add(actionsFlow);
        sideScroll.Controls.Add(actionsCard);

        // === DRAG & DROP SUPPORT ===
        AttachDropHandlers(this);
        AttachDropHandlers(messages);
        AttachDropHandlers(composer);
        AttachDropHandlers(composerBoxFrame);

        // === SYSTEM TRAY ===
        SetupTray();

        // === TIMERS & LIFECYCLE ===
        timer.Interval = 1200;
        timer.Tick += async (s, e) => await RefreshState();
        transferTimer.Tick += async (s, e) => await PollTransfers();
        Shown += async (s, e) =>
        {
            if (!connectStarted) await Connect();
            else ReflowMessages();
        };
        FormClosing += OnClientClosing;
        FormClosed += (s, e) =>
        {
            timer.Stop();
            transferTimer.Stop();
            resizeTimer.Stop();
            trayIcon.Visible = false;
            trayIcon.Dispose();
        };
        messages.SizeChanged += (sender, args) => { resizeTimer.Stop(); resizeTimer.Start(); };
        resizeTimer.Tick += (sender, args) =>
        {
            resizeTimer.Stop();
            ReflowMessages();
        };
    }

    public void AttachWakeEvent(EventWaitHandle handle)
    {
        wakeHandle = handle;
        var listener = new Thread(() =>
        {
            while (!exiting && wakeHandle != null)
            {
                try
                {
                    if (wakeHandle.WaitOne(500) && !exiting && !IsDisposed)
                        BeginInvoke((Action)(() => RestoreFromTray()));
                }
                catch { break; }
            }
        });
        listener.IsBackground = true;
        listener.Start();
    }

    void SetupTray()
    {
        trayIcon.Text = "近传 · 手机与电脑";
        trayIcon.Icon = Icon ?? SystemIcons.Application;
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主窗口", null, (s, e) => RestoreFromTray());
        menu.Items.Add("打开下载目录 (D 盘)", null, (s, e) => OpenDownloadsFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("彻底退出近传", null, (s, e) => ExitApplication());
        trayIcon.ContextMenuStrip = menu;
        trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        trayIcon.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
        trayIcon.Visible = true;
    }

    void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        TopMost = true;
        TopMost = false;
    }

    void OnClientClosing(object sender, FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!shownTrayHint)
            {
                shownTrayHint = true;
                try { trayIcon.ShowBalloonTip(2500, "近传仍在后台运行", "手机可继续连接与发送。右键托盘图标可彻底退出。", ToolTipIcon.Info); }
                catch { }
            }
            return;
        }
    }

    void ExitApplication()
    {
        if (exiting) return;
        exiting = true;
        timer.Stop();
        transferTimer.Stop();
        resizeTimer.Stop();
        trayIcon.Visible = false;
        try
        {
            if (connected)
                Task.Run(() => { try { Request("/api/shutdown", "POST", new byte[0]); } catch { } }).Wait(2000);
        }
        catch { }
        try { Close(); } catch { }
        Environment.Exit(0);
    }

    void OpenDownloadsFolder()
    {
        try
        {
            string dir = Directory.Exists(lastSaveDir) ? lastSaveDir : ResolveDownloadsRoot();
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    void ToggleSidebar()
    {
        sidebarCollapsed = !sidebarCollapsed;
        sideHost.Visible = !sidebarCollapsed;
        mainLayout.ColumnStyles[1].Width = sidebarCollapsed ? 0 : 304;
        toggleSideButton.Text = sidebarCollapsed ? "连接设备" : "收起侧栏";
        ReflowMessages();
    }

    void ReflowMessages()
    {
        int y = -messages.AutoScrollPosition.Y;
        messages.SuspendLayout();
        messages.AutoScroll = false;
        int targetW = Math.Max(220, messages.ClientSize.Width - messages.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 8);
        foreach (var view in messageViews.Values) view.Fit(targetW);
        messages.AutoScroll = true;
        messages.ResumeLayout(true);
        messages.AutoScrollPosition = new Point(0, y);
    }

    void AttachDropHandlers(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += (s, e) =>
        {
            if (connected && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                dropBanner.Visible = true;
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        };
        target.DragLeave += (s, e) =>
        {
            if (!ClientRectangle.Contains(PointToClient(Cursor.Position)))
                dropBanner.Visible = false;
        };
        target.DragDrop += async (s, e) =>
        {
            dropBanner.Visible = false;
            if (!connected || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;
            var files = paths.Where(p => File.Exists(p)).ToArray();
            if (files.Length == 0) { ShowInfo("暂不支持直接拖入文件夹，请选择具体文件"); return; }
            await UploadFiles(files);
        };
    }

    bool HandleRichClipboardPaste()
    {
        if (!connected) return false;
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var list = Clipboard.GetFileDropList();
                var files = new List<string>();
                foreach (string p in list) if (File.Exists(p)) files.Add(p);
                if (files.Count > 0)
                {
                    var _ = UploadFiles(files.ToArray());
                    return true;
                }
            }
            if (Clipboard.ContainsImage() && !Clipboard.ContainsText())
            {
                using (var img = Clipboard.GetImage())
                {
                    if (img != null)
                    {
                        string stagingDir = Path.Combine(dataRoot ?? ResolveDataRoot(), "Staging");
                        Directory.CreateDirectory(stagingDir);
                        string filePath = Path.Combine(stagingDir, "截图-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                        img.Save(filePath, ImageFormat.Png);
                        var _ = UploadPastedTempFile(filePath);
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    async Task UploadPastedTempFile(string tempPath)
    {
        try { await UploadFiles(new[] { tempPath }); }
        finally { try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { } }
    }

    async Task ToggleTunnel()
    {
        if (!connected || tunnelSwitch.Busy) return;
        try
        {
            tunnelSwitch.Busy = true;
            var state = await Task.Run(() => State());
            bool active = ((Dictionary<string, object>)state["tunnel"])["active"].Equals(true);
            tunnelState.Text = active ? "正在关闭外网隧道…" : "正在建立外网隧道…";
            tunnelState.ForeColor = AppleTheme.Amber;
            tunnelRetryButton.Visible = false;
            await Task.Run(() => Request("/api/tunnel", "POST", Encode(new { action = active ? "stop" : "start" })));
            await RefreshState();
            await LoadQr();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { tunnelSwitch.Busy = false; }
    }

    async Task StartTunnelDirect()
    {
        if (!connected || tunnelSwitch.Busy) return;
        try
        {
            tunnelSwitch.Busy = true;
            tunnelRetryButton.Visible = false;
            tunnelState.Text = "正在重试建立外网隧道…";
            tunnelState.ForeColor = AppleTheme.Amber;
            await Task.Run(() => Request("/api/tunnel", "POST", Encode(new { action = "start" })));
            await RefreshState();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { tunnelSwitch.Busy = false; }
    }

    async Task OpenTunnelSettings()
    {
        if (!connected) return;
        using (var dlg = new TunnelSettingsDialog(
            currentTunnelMode, currentNamedUrl, currentTunnelHasToken, currentServerPort,
            async (mode, url, token) =>
            {
                await Task.Run(() => Request("/api/tunnel/config", "POST", Encode(new { mode = mode, url = url, token = token })));
            }))
        {
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                await RefreshState();
                await LoadQr();
                ShowInfo("外网隧道设置已保存");
            }
        }
    }

    byte[] Request(string path, string method = "GET", byte[] body = null, string upload = null, string download = null)
    {
        return RequestCore(path, method, body, upload, download, null);
    }

    byte[] RequestTransfer(string path, string method, string upload, string download, string transferId)
    {
        return RequestCore(path, method, null, upload, download, transferId);
    }

    byte[] RequestCore(string path, string method, byte[] body, string upload, string download, string transferId)
    {
        using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (true)
            {
                try { pipe.Connect(1000); break; }
                catch (TimeoutException) { if (DateTime.UtcNow > deadline) throw; }
            }
            var request = new
            {
                token = pipeToken,
                path = path,
                method = method,
                body = body == null ? null : Convert.ToBase64String(body),
                upload = upload,
                download = download,
                transferId = transferId
            };
            byte[] data = Encode(request);
            var writer = new BinaryWriter(pipe, Encoding.UTF8, true);
            writer.Write(data.Length);
            writer.Write(data);
            writer.Flush();
            var reader = new BinaryReader(pipe, Encoding.UTF8, true);
            int length = reader.ReadInt32();
            if (length < 0 || length > 33554432) throw new IOException("本机响应长度无效");
            byte[] result = reader.ReadBytes(length);
            if (result.Length != length) throw new IOException("本机连接中断");
            var response = new JavaScriptSerializer { MaxJsonLength = 33554432 }.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(result));
            if (response.ContainsKey("error")) throw new IOException((string)response["error"]);
            return Convert.FromBase64String((string)response["data"]);
        }
    }

    Dictionary<string, object> State()
    {
        return new JavaScriptSerializer { MaxJsonLength = 33554432 }.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Request("/api/state")));
    }

    byte[] Encode(object value) { return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value)); }

    public async Task PrepareBeforeShowAsync()
    {
        var ensureHandle = Handle;
        if (ensureHandle != IntPtr.Zero) PerformLayout();
        await Connect();
    }

    void ReportStartup(string stage, double progress)
    {
        if (OnStartupProgress != null) OnStartupProgress(stage, progress);
    }

    async Task Connect()
    {
        if (connectStarted) return;
        connectStarted = true;
        try
        {
            ReportStartup("正在建立本地加密通道…", 0.62);
            dataRoot = ResolveDataRoot();
            string file = Path.Combine(dataRoot, "desktop-session.txt");
            string pipeFile = Path.Combine(dataRoot, "native-pipe.json");
            string url = null;
            var started = Process.GetCurrentProcess().StartTime.ToUniversalTime().AddSeconds(-2);
            for (int n = 0; n < 300; n++)
            {
                try
                {
                    var sessionInfo = new FileInfo(file);
                    var pipeInfo = new FileInfo(pipeFile);
                    if (sessionInfo.Exists && pipeInfo.Exists &&
                        sessionInfo.LastWriteTimeUtc >= started && pipeInfo.LastWriteTimeUtc >= started)
                    {
                        url = File.ReadAllText(file).Trim();
                        if (url.StartsWith("https://")) break;
                    }
                }
                catch (IOException) { }
                await Task.Delay(200);
            }
            if (url == null) throw new Exception("服务未能启动，请关闭旧版近传后重试。");
            ReportStartup("正在验证安全会话…", 0.78);
            var uri = new Uri(url);
            origin = uri.GetLeftPart(UriPartial.Authority);
            var pipeConfig = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(pipeFile));
            pipeName = (string)pipeConfig["pipe"];
            pipeToken = (string)pipeConfig["token"];
            var token = Uri.UnescapeDataString(uri.Fragment.Substring("#host=".Length));
            await Task.Run(() => Request("/api/pair", "POST", Encode(new { host = token })));
            var state = await Task.Run(() => State());
            if (!state.ContainsKey("nativeMode") || !(bool)state["nativeMode"])
                throw new Exception("请先关闭旧版近传的程序窗口，然后重新打开近传桌面版。");
            ReportStartup("正在加载配对二维码与记录…", 0.90);
            connected = true;
            await LoadQr();
            await RefreshState();
            send.Enabled = true;
            attach.Enabled = true;
            timer.Start();
            ReportStartup("已就绪", 1.0);
        }
        catch (Exception ex)
        {
            connected = false;
            ShowError(ex);
            send.Enabled = false;
            attach.Enabled = false;
            ReportStartup("启动遇到问题，正在打开主窗口…", 1.0);
        }
    }

    async Task LoadQr()
    {
        string path = (!tunnelActive && useMeshQr && !String.IsNullOrEmpty(currentMeshUrl)) ? "/api/qr.bmp?mode=mesh" : "/api/qr.bmp";
        var bytes = await Task.Run(() => Request(path));
        using (var memory = new MemoryStream(bytes))
        using (var image = Image.FromStream(memory))
        {
            var old = qr.Image;
            qr.Image = new Bitmap(image);
            if (old != null) old.Dispose();
        }
    }

    async Task PollTransfers()
    {
        if (String.IsNullOrEmpty(activeTransferId)) { transferTimer.Stop(); progressPanel.Visible = false; return; }
        try
        {
            var raw = await Task.Run(() => Request("/api/transfers"));
            var parsed = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(raw));
            var list = ((IEnumerable)parsed["transfers"]).Cast<Dictionary<string, object>>().ToArray();
            var cur = list.FirstOrDefault(x => (string)x["id"] == activeTransferId);
            if (cur != null && (string)cur["status"] == "running")
            {
                long done = Convert.ToInt64(cur["transferred"]);
                long total = Convert.ToInt64(cur["total"]);
                long speed = Convert.ToInt64(cur["speed"]);
                string dir = (string)cur["direction"] == "upload" ? "↑ 发送中" : "↓ 保存中";
                double pct = total > 0 ? Math.Min(1.0, done / (double)total) : 0.0;
                progressBar.Fraction = pct;
                progressLabel.Text = String.Format("{0}  {1}  ·  {2}% ({3} / {4})  ·  {5}/s",
                    dir, (string)cur["name"], (int)(pct * 100),
                    AppleTheme.FormatSize(done), AppleTheme.FormatSize(total), AppleTheme.FormatSize(speed));
                progressPanel.Visible = true;
            }
        }
        catch { }
    }

    async Task RefreshState()
    {
        if (refreshing || origin == null) return;
        refreshing = true;
        try
        {
            var state = await Task.Run(() => State());
            bool online = (bool)state["peerOnline"];
            var tunnel = (Dictionary<string, object>)state["tunnel"];
            bool on = (bool)tunnel["active"], starting = (bool)tunnel["starting"];
            bool retrying = tunnel.ContainsKey("retrying") && tunnel["retrying"].Equals(true);
            currentLanUrl = state.ContainsKey("lanUrl") ? (string)state["lanUrl"] : "";
            currentMeshUrl = state.ContainsKey("meshUrl") ? (string)state["meshUrl"] : "";
            if (state.ContainsKey("serverPort")) currentServerPort = Convert.ToInt32(state["serverPort"]);
            currentTunnelUrl = on ? (string)tunnel["url"] : "";
            currentTunnelMode = tunnel.ContainsKey("mode") ? (string)tunnel["mode"] : "quick";
            currentNamedUrl = tunnel.ContainsKey("namedUrl") ? (string)tunnel["namedUrl"] : "";
            currentTunnelHasToken = tunnel.ContainsKey("hasToken") && tunnel["hasToken"].Equals(true);

            bool e2eeOn = state.ContainsKey("e2eeActive") && state["e2eeActive"].Equals(true);
            statusDot.DotColor = online ? AppleTheme.Green : (starting ? AppleTheme.Amber : AppleTheme.Muted);
            string encText = e2eeOn ? " · 端到端加密 (AES-256)" : " · 局域网加密";
            status.Text = (online ? "手机在线" : "等待手机连接") + (on ? (e2eeOn ? " · 外网端到端加密" : " · 外网隧道") : encText);
            status.ForeColor = online ? Color.FromArgb(24, 134, 62) : AppleTheme.Muted;

            badgePill.Visible = on || e2eeOn;
            if (on)
            {
                badgePill.Text = currentTunnelMode == "named" ? "固定隧道 · 中继不可见" : "外网 · 中继不可见";
                badgePill.Location = new Point(Math.Min(420, status.Left + TextRenderer.MeasureText(status.Text, status.Font).Width + 10), 17);
            }
            else if (e2eeOn)
            {
                badgePill.Text = "端到端加密";
                badgePill.Location = new Point(Math.Min(420, status.Left + TextRenderer.MeasureText(status.Text, status.Font).Width + 10), 17);
            }

            if (on)
                address.Text = "公网地址（点击复制）\n" + currentTunnelUrl;
            else if (useMeshQr && !String.IsNullOrEmpty(currentMeshUrl))
                address.Text = "异地组网地址（点击复制）\n" + currentMeshUrl;
            else
                address.Text = "局域网地址（点击复制）\n" + currentLanUrl;

            tunnelSwitch.Checked = on;
            tunnelSwitch.Busy = starting;
            string tunnelError = tunnel.ContainsKey("error") ? (string)tunnel["error"] : "";
            if (on)
                tunnelState.Text = currentTunnelMode == "named" ? "已开启 · 固定隧道（永久免限流）" : "已开启 · 手机用流量也可连接";
            else if (starting)
                tunnelState.Text = retrying ? "节点繁忙，正在自动重试…" : "正在建立隧道，请稍候…";
            else if (!String.IsNullOrEmpty(tunnelError))
                tunnelState.Text = tunnelError;
            else
                tunnelState.Text = currentTunnelMode == "named" ? "固定隧道已配置 · 点击开关即可启动" : "未开启 · 同一 Wi-Fi 自动直连";

            tunnelState.ForeColor = on ? Color.FromArgb(24, 134, 62) : (starting ? AppleTheme.Amber : (String.IsNullOrEmpty(tunnelError) ? AppleTheme.Muted : AppleTheme.Red));
            tunnelUrl.Text = currentTunnelUrl;
            tunnelUrl.Visible = on;
            tunnelRetryButton.Visible = !on && !starting && !String.IsNullOrEmpty(tunnelError);
            meshQrButton.Visible = !on && !String.IsNullOrEmpty(currentMeshUrl);

            if (state.ContainsKey("trustedDevice") && state["trustedDevice"] != null)
            {
                var td = (Dictionary<string, object>)state["trustedDevice"];
                bool tdE2ee = td.ContainsKey("e2ee") && td["e2ee"].Equals(true);
                trustInfo.Text = "已记住：" + (string)td["name"] + (tdE2ee ? " · 端到端加密" : "（自动重连）");
                trustInfo.ForeColor = Color.FromArgb(24, 134, 62);
            }
            else
            {
                trustInfo.Text = "手机打开近传扫码，确认后自动记住设备";
                trustInfo.ForeColor = AppleTheme.Muted;
            }

            if (on != tunnelActive) { tunnelActive = on; await LoadQr(); }

            var requests = ((IEnumerable)state["pending"]).Cast<Dictionary<string, object>>().ToArray();
            string pendingKey = String.Join(",", requests.Select(x => (string)x["id"]));
            if ((string)approvals.Tag != pendingKey)
            {
                approvals.Controls.Clear();
                approvals.Tag = pendingKey;
                foreach (var item in requests)
                {
                    string id = (string)item["id"];
                    string devName = item.ContainsKey("name") ? (string)item["name"] : "安卓手机";
                    string sas = item.ContainsKey("sas") && !String.IsNullOrEmpty((string)item["sas"]) ? (string)item["sas"] : id.Substring(0, 6).ToUpper();
                    bool itemE2ee = item.ContainsKey("e2ee") && item["e2ee"].Equals(true);
                    var box = new CardPanel
                    {
                        Width = 254,
                        Height = 76,
                        FillColor = AppleTheme.AccentSoft,
                        BorderColor = Color.FromArgb(182, 214, 255),
                        Radius = 11,
                        Margin = new Padding(0, 4, 0, 4)
                    };
                    box.Controls.Add(new Label
                    {
                        Text = devName + (itemE2ee ? " · 端到端核对码 " : " · 核对码 ") + sas,
                        Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                        ForeColor = AppleTheme.Ink,
                        AutoEllipsis = true,
                        Location = new Point(10, 8),
                        Size = new Size(234, 20),
                        BackColor = Color.Transparent
                    });
                    var allow = new QuietButton
                    {
                        Text = "允许连接",
                        Width = 112,
                        Height = 30,
                        Radius = 8,
                        Location = new Point(10, 36),
                        BackColor = AppleTheme.Accent,
                        ForeColor = Color.White
                    };
                    allow.Click += async (s, e) =>
                    {
                        try { await Task.Run(() => Request("/api/approve/" + id, "POST", new byte[0])); await RefreshState(); }
                        catch (Exception ex) { ShowError(ex); }
                    };
                    var reject = new QuietButton
                    {
                        Text = "拒绝",
                        Width = 112,
                        Height = 30,
                        Radius = 8,
                        Location = new Point(132, 36),
                        BackColor = Color.White,
                        ForeColor = AppleTheme.Red
                    };
                    reject.Click += async (s, e) =>
                    {
                        try { await Task.Run(() => Request("/api/reject/" + id, "POST", new byte[0])); await RefreshState(); }
                        catch (Exception ex) { ShowError(ex); }
                    };
                    box.Controls.Add(allow);
                    box.Controls.Add(reject);
                    approvals.Controls.Add(box);
                }
            }

            var entries = ((IEnumerable)state["files"]).Cast<object>()
                .Concat(((IEnumerable)state["messages"]).Cast<object>())
                .Cast<Dictionary<string, object>>()
                .OrderBy(x => Convert.ToInt64(x["created"]))
                .ThenBy(x => (string)x["id"]).ToArray();
            string key = String.Join(",", entries.Select(x => (string)x["id"]));
            if (key != previous) { previous = key; await Render(entries); }
        }
        catch (Exception)
        {
            statusDot.DotColor = AppleTheme.Red;
            status.Text = "连接中断，请检查程序与网络。";
            status.ForeColor = AppleTheme.Red;
        }
        finally { refreshing = false; }
    }

    async Task Render(Dictionary<string, object>[] entries)
    {
        int version = ++renderVersion;
        lastEntries = entries;
        int previousScroll = -messages.AutoScrollPosition.Y;
        var anchor = messageViews.FirstOrDefault(pair => pair.Value.Top <= messages.Padding.Top && pair.Value.Bottom > messages.Padding.Top);
        int anchorY = anchor.Value == null ? 0 : anchor.Value.Top;
        bool atBottom = messages.DisplayRectangle.Height - previousScroll - messages.ClientSize.Height < 90;
        var visible = entries.Skip(Math.Max(0, entries.Length - visibleLimit)).ToArray();
        var ids = new HashSet<string>(visible.Select(item => (string)item["id"]));
        messages.SuspendLayout();
        try
        {
            foreach (string id in messageViews.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                var view = messageViews[id];
                messages.Controls.Remove(view);
                view.Dispose();
                messageViews.Remove(id);
                previewLoading.Remove(id);
            }
            older.Visible = entries.Length > visibleLimit;
            emptyHint.Visible = entries.Length == 0;
            int position = 2;
            int targetWidth = Math.Max(220, messages.ClientSize.Width - messages.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 8);
            foreach (var item in visible)
            {
                if (version != renderVersion) return;
                string entryId = (string)item["id"];
                MessageCard view;
                bool created = false;
                if (!messageViews.TryGetValue(entryId, out view))
                {
                    view = BuildMessage(item);
                    view.Fit(targetWidth);
                    messageViews.Add(entryId, view);
                    messages.Controls.Add(view);
                    created = true;
                }
                messages.Controls.SetChildIndex(view, position++);
                view.Fit(targetWidth);
                if (created) await Task.Delay(1);
            }
        }
        finally { messages.ResumeLayout(true); }
        if (version != renderVersion) return;
        if ((atBottom || scrollToLatest) && visible.Length > 0)
            messages.ScrollControlIntoView(messageViews[(string)visible[visible.Length - 1]["id"]]);
        else
        {
            MessageCard retained;
            if (anchor.Key != null && messageViews.TryGetValue(anchor.Key, out retained))
                previousScroll = -messages.AutoScrollPosition.Y + retained.Top - anchorY;
            messages.AutoScrollPosition = new Point(0, Math.Max(0, previousScroll));
        }
        scrollToLatest = false;
    }

    static bool IsPreviewableImage(string name)
    {
        string ext = Path.GetExtension(name ?? "").ToLowerInvariant();
        return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".gif" || ext == ".webp" || ext == ".bmp";
    }

    static bool IsAnyImage(string name)
    {
        string ext = Path.GetExtension(name ?? "").ToLowerInvariant();
        return new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif", ".avif" }.Contains(ext);
    }

    QuietButton MakeActionChip(string text, int width, Color bg, Color fg)
    {
        return new QuietButton
        {
            Text = text,
            Width = width,
            Height = 26,
            Radius = 13,
            Font = smallFont,
            BackColor = bg,
            ForeColor = fg,
            Margin = new Padding(0, 2, 6, 2)
        };
    }

    MessageCard BuildMessage(Dictionary<string, object> item)
    {
        bool mine = (string)item["source"] == "host";
        var date = DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(item["created"])).LocalDateTime;
        bool isFile = !item.ContainsKey("text");
        string value = isFile ? (string)item["name"] : (string)item["text"];
        long size = isFile && item.ContainsKey("size") ? Convert.ToInt64(item["size"]) : 0;
        var row = new MessageCard(mine, value, (mine ? "我" : "手机") + " · " + date.ToString("MM-dd HH:mm"), bodyFont, smallFont, isFile, size);

        if (isFile)
        {
            string id = (string)item["id"];
            string name = (string)item["name"];
            bool isImage = IsAnyImage(name);

            Func<Task> saveFileAction = async () =>
            {
                try { Directory.CreateDirectory(lastSaveDir); } catch { }
                using (var dialog = new SaveFileDialog { InitialDirectory = lastSaveDir, FileName = Path.GetFileName(name), OverwritePrompt = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    lastSaveDir = Path.GetDirectoryName(dialog.FileName) ?? lastSaveDir;
                    string destination = dialog.FileName;
                    string staging = destination + "." + Guid.NewGuid().ToString("N") + ".part";
                    string tid = Guid.NewGuid().ToString("N");
                    activeTransferId = tid;
                    transferTimer.Start();
                    try
                    {
                        await Task.Run(() => RequestTransfer("/api/files/" + id, "GET", null, staging, tid));
                        if (File.Exists(destination)) File.Replace(staging, destination, null);
                        else File.Move(staging, destination);
                        ShowInfo("已保存到 " + destination);
                    }
                    catch (Exception ex) { ShowError(ex); }
                    finally
                    {
                        if (activeTransferId == tid) { activeTransferId = null; transferTimer.Stop(); progressPanel.Visible = false; }
                        if (File.Exists(staging)) try { File.Delete(staging); } catch { }
                    }
                }
            };

            var save = MakeActionChip(isImage ? "保存图片" : "下载文件", 78, AppleTheme.AccentSoft, AppleTheme.Accent);
            save.Click += async (s, e) => { save.Enabled = false; try { await saveFileAction(); } finally { save.Enabled = true; } };
            row.Actions.Controls.Add(save);

            if (IsPreviewableImage(name))
            {
                var previewBtn = MakeActionChip("预览", 54, AppleTheme.SoftFill, AppleTheme.Ink);
                previewBtn.Click += async (s, e) => await OpenImageLightbox(id, name, saveFileAction);
                row.Actions.Controls.Add(previewBtn);
                row.PreviewClicked += async (s, e) => await OpenImageLightbox(id, name, saveFileAction);
                if (!String.IsNullOrEmpty(pipeName) && !previewLoading.Contains(id))
                {
                    previewLoading.Add(id);
                    var _ = LoadThumbnailAsync(id, row);
                }
            }

            var remove = MakeActionChip("移除共享文件", 96, AppleTheme.SoftFill, AppleTheme.Muted);
            remove.Click += async (s, e) =>
            {
                if (MessageBox.Show(this, "移除共享文件「" + name + "」？", "确认移除", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                try { await Task.Run(() => Request("/api/files/" + id, "DELETE")); await RefreshState(); }
                catch (Exception ex) { ShowError(ex); }
            };
            row.Actions.Controls.Add(remove);
        }
        else
        {
            string msgId = (string)item["id"];
            EventHandler copy = (sender, args) =>
            {
                try { if (value.Length > 0) Clipboard.SetText(value); ShowInfo("文字已复制"); }
                catch (Exception ex) { ShowError(ex); }
            };
            var copyButton = MakeActionChip("复制文字", 76, AppleTheme.SoftFill, AppleTheme.Ink);
            copyButton.Click += copy;
            row.Actions.Controls.Add(copyButton);

            var saveText = MakeActionChip("保存文字", 76, AppleTheme.SoftFill, AppleTheme.Ink);
            saveText.Click += async (sender, args) =>
            {
                try { Directory.CreateDirectory(lastSaveDir); } catch { }
                using (var dialog = new SaveFileDialog
                {
                    InitialDirectory = lastSaveDir,
                    FileName = "近传文字-" + date.ToString("yyyyMMdd-HHmmss") + ".txt",
                    Filter = "文本文档 (*.txt)|*.txt",
                    DefaultExt = "txt",
                    AddExtension = true,
                    OverwritePrompt = true
                })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    lastSaveDir = Path.GetDirectoryName(dialog.FileName) ?? lastSaveDir;
                    saveText.Enabled = false;
                    try { await Task.Run(() => SaveTextFile(dialog.FileName, value)); ShowInfo("文字已保存"); }
                    catch (Exception ex) { ShowError(ex); }
                    finally { saveText.Enabled = true; }
                }
            };
            row.Actions.Controls.Add(saveText);

            var menu = new ContextMenuStrip();
            var selected = menu.Items.Add("复制选中内容", null, (sender, args) =>
            {
                try { if (row.SelectedText.Length > 0) { Clipboard.SetText(row.SelectedText); ShowInfo("选中的文字已复制"); } }
                catch (Exception ex) { ShowError(ex); }
            });
            menu.Items.Add("复制整段文字", null, copy);
            menu.Items.Add("全选", null, (sender, args) => row.SelectAllText());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("删除此消息", null, async (sender, args) =>
            {
                try { await Task.Run(() => Request("/api/messages/" + msgId, "DELETE")); await RefreshState(); }
                catch (Exception ex) { ShowError(ex); }
            });
            menu.Opening += (sender, args) => selected.Enabled = row.SelectedText.Length > 0;
            row.SetTextMenu(menu);
            row.Disposed += (sender, args) => menu.Dispose();
        }

        return row;
    }

    static void ApplyExifOrientation(Image img)
    {
        const int ExifOrientationId = 0x0112;
        try
        {
            if (img == null || !img.PropertyIdList.Contains(ExifOrientationId)) return;
            var prop = img.GetPropertyItem(ExifOrientationId);
            if (prop == null || prop.Value == null || prop.Value.Length < 2) return;
            ushort orientation = BitConverter.ToUInt16(prop.Value, 0);
            RotateFlipType flip = RotateFlipType.RotateNoneFlipNone;
            switch (orientation)
            {
                case 2: flip = RotateFlipType.RotateNoneFlipX; break;
                case 3: flip = RotateFlipType.Rotate180FlipNone; break;
                case 4: flip = RotateFlipType.Rotate180FlipX; break;
                case 5: flip = RotateFlipType.Rotate90FlipX; break;
                case 6: flip = RotateFlipType.Rotate90FlipNone; break;
                case 7: flip = RotateFlipType.Rotate270FlipX; break;
                case 8: flip = RotateFlipType.Rotate270FlipNone; break;
            }
            if (flip != RotateFlipType.RotateNoneFlipNone)
                img.RotateFlip(flip);
        }
        catch { }
    }

    async Task LoadThumbnailAsync(string fileId, MessageCard card)
    {
        try
        {
            var thumb = await Task.Run(() =>
            {
                byte[] bytes = Request("/api/files/" + fileId + "?preview=1");
                using (var ms = new MemoryStream(bytes))
                using (var src = Image.FromStream(ms))
                {
                    ApplyExifOrientation(src);
                    int maxW = 240, maxH = 180;
                    double scale = Math.Min(1.0, Math.Min(maxW / (double)src.Width, maxH / (double)src.Height));
                    int w = Math.Max(1, (int)Math.Round(src.Width * scale));
                    int h = Math.Max(1, (int)Math.Round(src.Height * scale));
                    var bmp = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawImage(src, 0, 0, w, h);
                    }
                    return (Image)bmp;
                }
            });
            if (!IsDisposed && !card.IsDisposed)
            {
                int prevScroll = -messages.AutoScrollPosition.Y;
                bool wasAtBottom = messages.DisplayRectangle.Height - prevScroll - messages.ClientSize.Height < 100;
                card.SetThumbnail(thumb);
                messages.PerformLayout();
                if (wasAtBottom && lastEntries.Length > 0)
                {
                    MessageCard lastCard;
                    if (messageViews.TryGetValue((string)lastEntries[lastEntries.Length - 1]["id"], out lastCard))
                        messages.ScrollControlIntoView(lastCard);
                }
            }
            else if (thumb != null)
            {
                thumb.Dispose();
            }
        }
        catch { previewLoading.Remove(fileId); }
    }

    async Task OpenImageLightbox(string fileId, string name, Func<Task> saveAction)
    {
        if (String.IsNullOrEmpty(pipeName)) return;
        try
        {
            var full = await Task.Run(() =>
            {
                byte[] bytes = Request("/api/files/" + fileId + "?preview=1");
                using (var ms = new MemoryStream(bytes))
                using (var src = Image.FromStream(ms))
                {
                    ApplyExifOrientation(src);
                    return (Image)new Bitmap(src);
                }
            });
            using (var viewer = new ImageLightbox(name, full,
                () => { var _ = saveAction(); },
                () => { try { Clipboard.SetImage(full); ShowInfo("图片已复制到剪贴板"); } catch (Exception ex) { ShowError(ex); } }))
            {
                viewer.ShowDialog(this);
            }
        }
        catch (Exception ex) { ShowError(ex); }
    }

    internal static void SaveTextFile(string destination, string text)
    {
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            File.WriteAllText(staging, text, new UTF8Encoding(true));
            if (File.Exists(destination)) File.Replace(staging, destination, null);
            else File.Move(staging, destination);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    async Task SendText()
    {
        string text = input.Text;
        if (!connected || sending || String.IsNullOrWhiteSpace(text)) return;
        sending = true;
        sendFailed = false;
        send.Enabled = false;
        send.Text = "发送中";
        UpdateShortcutHint();
        if (messageText != text) { messageText = text; messageId = Guid.NewGuid().ToString("N"); }
        try
        {
            await Task.Run(() => Request("/api/messages", "POST", Encode(new { id = messageId, text = text })));
            if (input.Text == text) input.Clear();
            messageText = null;
            scrollToLatest = true;
            await RefreshState();
        }
        catch (Exception ex)
        {
            sendFailed = true;
            ShowError(ex);
            shortcutHint.Text = "发送失败，内容已保留，请点击重试";
            shortcutHint.ForeColor = AppleTheme.Red;
        }
        finally
        {
            sending = false;
            send.Enabled = true;
            send.Text = sendFailed ? "重试" : "发送";
        }
    }

    async Task SendFiles()
    {
        using (var dialog = new OpenFileDialog { Multiselect = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await UploadFiles(dialog.FileNames);
        }
    }

    async Task UploadFiles(string[] filePaths)
    {
        if (!connected || filePaths == null || filePaths.Length == 0) return;
        attach.Enabled = false;
        try
        {
            foreach (string file in filePaths)
            {
                if (!File.Exists(file)) continue;
                string fileName = Path.GetFileName(file);
                string tid = Guid.NewGuid().ToString("N");
                activeTransferId = tid;
                progressLabel.Text = "↑ 准备发送 " + fileName + "…";
                progressBar.Fraction = 0;
                progressPanel.Visible = true;
                transferTimer.Start();
                try
                {
                    await Task.Run(() => RequestTransfer("/api/upload?name=" + Uri.EscapeDataString(fileName), "POST", file, null, tid));
                    scrollToLatest = true;
                    await RefreshState();
                    ShowInfo("已发送 " + fileName);
                }
                finally
                {
                    if (activeTransferId == tid) { activeTransferId = null; transferTimer.Stop(); progressPanel.Visible = false; }
                }
            }
        }
        catch (Exception ex) { ShowError(ex); }
        finally { attach.Enabled = true; }
    }

    void UpdateShortcutHint()
    {
        shortcutHint.Text = enterSends.Checked ? "Shift + Enter 换行 · 支持拖拽 / 粘贴截图" : "Ctrl + Enter 发送 · 支持拖拽 / 粘贴截图";
        shortcutHint.ForeColor = AppleTheme.Muted;
    }

    void ShowInfo(string message)
    {
        status.Text = message;
        status.ForeColor = Color.FromArgb(24, 134, 62);
        tips.SetToolTip(status, message);
    }

    void ShowError(Exception error)
    {
        status.Text = error.Message;
        status.ForeColor = AppleTheme.Red;
        tips.SetToolTip(status, error.Message);
    }
}
