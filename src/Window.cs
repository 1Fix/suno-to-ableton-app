#if WINDOW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace SunoToAbleton
{
    /// <summary>Colours, fonts and shapes that all parts of the window share. Sizes are in pixels at 100% and grow with the screen's scaling.</summary>
    static class Look
    {
        public static float Scale = 1;
        public static readonly Color Back = Color.FromArgb(23, 24, 27), Card = Color.FromArgb(32, 34, 38), Raised = Color.FromArgb(46, 49, 55), Line = Color.FromArgb(78, 83, 92),
            Text = Color.FromArgb(242, 243, 245), Soft = Color.FromArgb(168, 174, 184), Amber = Color.FromArgb(255, 177, 61), Teal = Color.FromArgb(79, 209, 181), Blue = Color.FromArgb(120, 175, 255), Red = Color.FromArgb(255, 122, 112);

        static readonly HashSet<string> installed = new HashSet<string>(new InstalledFontCollection().Families.Select(f => f.Name));
        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        public static int Px(double size) { return (int)Math.Round(size * Scale); }

        public static Font Font(float size, bool bold = false)
        {
            string key = size + (bold ? "b" : "") + Scale;
            Font f;
            if (fonts.TryGetValue(key, out f)) return f;
            string name = installed.Contains("Segoe UI") ? "Segoe UI" : installed.Contains("Inter") ? "Inter" : FontFamily.GenericSansSerif.Name;
            bool semi = bold && installed.Contains(name + " Semibold");
            return fonts[key] = new Font(semi ? name + " Semibold" : name, size * Scale, bold && !semi ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2 * Scale, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float radius, Color c)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var p = Round(r, radius)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Outline(Graphics g, RectangleF r, float radius, Color c, float width = 1, bool dashed = false)
        {
            r.Inflate(-width * Scale / 2, -width * Scale / 2);
            using (var p = Round(r, radius)) using (var pen = new Pen(c, width * Scale)) { if (dashed) pen.DashPattern = new[] { 5f, 4f }; g.DrawPath(pen, p); }
        }

        public static void Write(Graphics g, string text, Font font, Color c, Rectangle r, TextFormatFlags how = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis)
        {
            TextRenderer.DrawText(g, text, font, r, c, how | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        public static int Width(string text, Font font) { return TextRenderer.MeasureText(text, font, new Size(9999, 999), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width; }

        public static void Tick(Graphics g, float x, float y, float size, Color c)
        {
            using (var pen = new Pen(c, 2 * Scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(x + size * 0.22f, y + size * 0.52f), new PointF(x + size * 0.43f, y + size * 0.72f), new PointF(x + size * 0.78f, y + size * 0.30f) });
        }

        public static void Smooth(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; }
    }

    /// <summary>A flat, rounded button.</summary>
    class Pill : Button
    {
        readonly bool main;
        bool over, down;

        public Pill(string text, bool main, Action click)
        {
            this.main = main;
            Text = text;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Click += (s, e) => click();
        }

        public int Wanted { get { return Look.Width(Text, Look.Font(14, main)) + Look.Px(36); } }

        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Look.Smooth(g);
            Color c = main ? Look.Amber : Look.Raised;
            if (!Enabled) c = Look.Card; else if (down) c = ControlPaint.Dark(c, 0.02f); else if (over) c = ControlPaint.Light(c, main ? 0.35f : 0.12f);
            var r = new RectangleF(0, 0, Width, Height);
            Look.Fill(g, r, 8, c);
            if (Focused && ShowFocusCues) Look.Outline(g, r, 8, Look.Text, 2);
            Look.Write(g, Text, Look.Font(14, main), !Enabled ? Look.Soft : main ? Look.Back : Look.Text, ClientRectangle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>An on/off switch with a line that says what it does.</summary>
    class Switch : CheckBox
    {
        readonly string note;

        public Switch(string text, string note)
        {
            Text = text; this.note = note;
            AccessibleDescription = note;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Look.Smooth(g);
            int w = Look.Px(38), h = Look.Px(22), text = Width - w - Look.Px(12);
            Look.Write(g, Text, Look.Font(14, true), Enabled ? Look.Text : Look.Soft, new Rectangle(0, 0, text, Look.Px(22)));
            Look.Write(g, note, Look.Font(12), Look.Soft, new Rectangle(0, Look.Px(22), text, Height - Look.Px(22)), TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            var r = new RectangleF(Width - w, 0, w, h);
            Look.Fill(g, r, 11, !Checked ? Look.Raised : Enabled ? Look.Amber : Look.Line);
            if (!Checked) Look.Outline(g, r, 11, Look.Line);
            if (Focused && ShowFocusCues) Look.Outline(g, r, 11, Look.Text, 2);
            float d = Look.Px(16), x = Checked ? r.Right - d - Look.Px(3) : r.X + Look.Px(3);
            using (var b = new SolidBrush(Checked ? Look.Back : Look.Soft)) g.FillEllipse(b, x, Look.Px(3), d, d);
        }
    }

    /// <summary>A field that opens a list to pick from: one item, or several with ticks.</summary>
    class Picker : Button
    {
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly bool several;
        bool leaving;
        public event Action Picked;
        /// <summary>What the last line of the list does, for a list that the user can add to.</summary>
        public Action More;
        /// <summary>Opens something else than the usual list.</summary>
        public Action Instead;
        /// <summary>The colour of a dot before what was picked.</summary>
        public Func<string, Color> Dot;

        public Picker(string name, bool several, string[] items)
        {
            this.several = several;
            AccessibleName = name;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            menu.Renderer = new Dark();
            menu.Font = Look.Font(14);
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;
            Fill(items);
            menu.Closing += (s, e) => e.Cancel = several && !leaving && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked;
            Click += (s, e) => { if (Instead != null) Instead(); else Open(); };
        }

        /// <summary>Puts new items in the list and keeps what was picked, where it is still there.</summary>
        public void Fill(string[] items) { Fill(items, new KeyValuePair<string, string>[0], ""); }

        /// <summary>The same, with the best ones first, under a title and with a word on why.</summary>
        public void Fill(string[] items, KeyValuePair<string, string>[] best, string title)
        {
            string[] picked = Values;
            menu.Items.Clear();
            Action<string> head = t => menu.Items.Add(new ToolStripMenuItem(t.Replace("&", "&&")) { Enabled = false });
            if (best.Length > 0) head(title);
            foreach (string text in best.Select(b => b.Key).Concat(items.Where(i => best.All(b => b.Key != i))))
            {
                if (best.Length > 0 && menu.Items.Count == best.Length + 1) head("All the others");
                string why = best.Where(b => b.Key == text).Select(b => ", " + b.Value).FirstOrDefault() ?? "";
                var item = new ToolStripMenuItem((text + why).Replace("&", "&&")) { ForeColor = Look.Text, Tag = text };
                item.Click += (s, e) =>
                {
                    if (several) item.Checked = !item.Checked; else Value = (string)item.Tag;
                    Invalidate();
                    Picked?.Invoke();
                    if (several) BeginInvoke((Action)(() => { if (!menu.Visible) Open(); })); // for more ticks
                };
                menu.Items.Add(item);
            }
            Values = picked;
            if (More == null) return;
            var more = new ToolStripMenuItem("+ Add your own...") { ForeColor = Look.Amber };
            more.Click += (s, e) => { leaving = true; menu.Close(); leaving = false; BeginInvoke(More); };
            menu.Items.Add(more);
        }

        void Open() { menu.MinimumSize = new Size(Width, 0); menu.Show(this, new Point(0, Height)); }

        IEnumerable<ToolStripMenuItem> Items { get { return menu.Items.Cast<ToolStripMenuItem>(); } }
        public string[] Values { get { return Items.Where(i => i.Checked).Select(i => (string)i.Tag).ToArray(); } set { foreach (var i in Items) i.Checked = value.Contains((string)i.Tag); Invalidate(); } }
        public string Value
        {
            get { return Values.FirstOrDefault() ?? ""; }
            set { Values = new[] { value }; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Look.Smooth(g);
            var r = new RectangleF(0, 0, Width, Height);
            Look.Fill(g, r, 8, Look.Raised);
            if (Focused && ShowFocusCues) Look.Outline(g, r, 8, Look.Text, 2);
            string[] picked = Values;
            string text = picked.Length == 0 ? (several ? "None" : "Pick one") : picked.Length == 1 ? picked[0] : picked.Length + " picked";
            int dot = Dot != null && picked.Length == 1 ? Look.Px(18) : 0;
            if (dot > 0) using (var b = new SolidBrush(Dot(text))) g.FillEllipse(b, Look.Px(13), Height / 2f - Look.Px(5), Look.Px(10), Look.Px(10));
            Look.Write(g, text, Look.Font(Look.Width(text, Look.Font(14)) > Width - Look.Px(28) - dot ? 12 : 14), picked.Length == 0 ? Look.Soft : Look.Text, new Rectangle(Look.Px(12) + dot, 0, Width - Look.Px(38) - dot, Height));
            float x = Width - Look.Px(22), y = Height / 2f - Look.Px(2), d = Look.Px(5);
            using (var pen = new Pen(Look.Soft, 2 * Look.Scale) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLines(pen, new[] { new PointF(x, y), new PointF(x + d, y + d), new PointF(x + 2 * d, y) });
        }

        class Dark : ToolStripProfessionalRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Look.Raised); }
            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { using (var p = new Pen(Look.Line)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) { using (var b = new SolidBrush(e.Item.Selected ? Look.Line : Look.Raised)) e.Graphics.FillRectangle(b, new Rectangle(1, 0, e.Item.Width - 2, e.Item.Height)); }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                // Windows would draw a heading in dark grey, which is hard to read on dark.
                if (e.Item.Enabled) base.OnRenderItemText(e);
                else TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, Look.Soft, e.TextFormat);
            }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { Look.Smooth(e.Graphics); float d = e.Item.Height * 0.7f; Look.Tick(e.Graphics, Look.Px(4), (e.Item.Height - d) / 2, d, Look.Amber); }
        }
    }

    /// <summary>The list of genres: a card for each family in its own colour, with a box to search them all.</summary>
    class GenreList : Form
    {
        class Card { public string Name; public Color Colour; public string[] Genres; public Rectangle Box; }

        readonly PromptBook book;
        readonly string now;
        readonly TextBox find = new TextBox();
        readonly Canvas page;
        readonly Pill more;
        readonly int pad = Look.Px(16), gap = Look.Px(10), row = Look.Px(26), head = Look.Px(32), top = Look.Px(64), foot = Look.Px(10), wide = Look.Px(284);
        List<Card> cards = new List<Card>();
        string over = "";
        int scroll, tall;
        bool gone;
        public Action<string> Picked;
        public Action More;
        public DateTime ClosedAt;

        public GenreList(PromptBook book, string now)
        {
            this.book = book; this.now = now;
            Text = "Genre";
            BackColor = Look.Line; ForeColor = Look.Text; Font = Look.Font(14);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false; KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Padding = new Padding(1);
            page = new Canvas(Draw) { BackColor = Look.Card, Dock = DockStyle.Fill, AccessibleName = "Genres by family" };
            Controls.Add(page);
            Window.Box(find, "Search the genres");
            more = new Pill("+ Add your own", false, () => { Dismiss(); More?.Invoke(); });
            page.Controls.Add(find); page.Controls.Add(more);
            int width = 3 * wide + 2 * gap + 2 * pad;
            more.SetBounds(width - pad - more.Wanted, pad, more.Wanted, Look.Px(34));
            find.SetBounds(pad + Look.Px(12), pad + (Look.Px(34) - find.PreferredHeight) / 2, Look.Px(300), find.PreferredHeight);
            Arrange(find.Text);
            ClientSize = new Size(width + 2, Math.Min(top + tall + pad, Screen.PrimaryScreen.WorkingArea.Height - Look.Px(20)) + 2);
            find.TextChanged += (s, e) => { scroll = 0; Arrange(find.Text); over = find.Text.Trim() == "" ? "" : cards.SelectMany(c => c.Genres).OrderBy(n => n.IndexOf(find.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) < 0).FirstOrDefault() ?? ""; page.Invalidate(); };
            page.MouseMove += (s, e) => { string at = At(e.Location); page.Cursor = at == "" ? Cursors.Default : Cursors.Hand; if (at != over && at != "") { over = at; page.Invalidate(); } };
            page.MouseClick += (s, e) => { string at = At(e.Location); if (at != "") Pick(at); };
            MouseWheel += (s, e) => ScrollTo(scroll - Math.Sign(e.Delta) * 3 * row);
            Deactivate += (s, e) => Dismiss();
            Shown += (s, e) => find.Focus();
        }

        void Dismiss() { if (gone) return; gone = true; ClosedAt = DateTime.Now; Close(); }
        void Pick(string name) { Dismiss(); Picked?.Invoke(name); }
        void ScrollTo(int to) { scroll = Math.Max(0, Math.Min(to, top + tall + pad - page.Height)); page.Invalidate(); }
        public void Find(string text) { find.Text = text; }

        /// <summary>Puts each family in the column that is shortest so far. Only what fits the search stays.</summary>
        void Arrange(string looked)
        {
            string[] words = looked.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] all = book.Names("genre");
            cards = book.Names("family").Concat(new[] { PromptBook.OwnFamily }).Select(f => new Card
            {
                Name = f, Colour = ColorTranslator.FromHtml(book.Colour(f)),
                Genres = all.Where(g => book.Family(g) == f && words.All(x => (g + " " + f).IndexOf(x, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToArray()
            }).Where(c => c.Genres.Length > 0).ToList();
            var ends = new int[3];
            foreach (Card c in cards)
            {
                int at = Array.IndexOf(ends, ends.Min()), high = head + c.Genres.Length * row + foot;
                c.Box = new Rectangle(pad + at * (wide + gap), top + ends[at], wide, high);
                ends[at] += high + gap;
            }
            tall = Math.Max(0, ends.Max() - gap);
        }

        Rectangle Row(Card c, int i) { return new Rectangle(c.Box.X + Look.Px(6), c.Box.Y - scroll + head + i * row, c.Box.Width - Look.Px(12), row); }

        string At(Point p)
        {
            if (p.Y < top - gap) return "";
            foreach (Card c in cards) for (int i = 0; i < c.Genres.Length; i++) if (Row(c, i).Contains(p)) return c.Genres[i];
            return "";
        }

        static Color Mix(Color a, Color b, double much) { return Color.FromArgb((int)(a.R + (b.R - a.R) * much), (int)(a.G + (b.G - a.G) * much), (int)(a.B + (b.B - a.B) * much)); }

        void Draw(Graphics g, Rectangle r)
        {
            foreach (Card c in cards)
            {
                Rectangle box = c.Box; box.Y -= scroll;
                Color back = Mix(Look.Card, c.Colour, 0.09);
                Look.Fill(g, box, 10, back);
                Look.Write(g, c.Name, Look.Font(13, true), c.Colour, new Rectangle(box.X + Look.Px(14), box.Y + Look.Px(3), box.Width - Look.Px(20), head - Look.Px(3)));
                for (int i = 0; i < c.Genres.Length; i++)
                {
                    Rectangle at = Row(c, i);
                    bool chosen = c.Genres[i] == now;
                    if (chosen || c.Genres[i] == over) Look.Fill(g, at, 6, Mix(back, c.Colour, chosen ? 0.32 : 0.16));
                    if (c.Genres[i] == over && find.TextLength > 0) Look.Outline(g, at, 6, c.Colour); // what Enter picks
                    Look.Write(g, c.Genres[i], Look.Font(Look.Width(c.Genres[i], Look.Font(14)) > at.Width - Look.Px(12) ? 13 : 14), Look.Text, new Rectangle(at.X + Look.Px(8), at.Y, at.Width - Look.Px(10), at.Height));
                }
            }
            using (var b = new SolidBrush(Look.Card)) g.FillRectangle(b, 0, 0, r.Width, top - gap / 2); // over what was scrolled up
            Look.Fill(g, new RectangleF(pad, pad, more.Left - pad - gap, Look.Px(34)), 8, Look.Raised);
            Look.Write(g, "Type to search, for example piano or 1992", Look.Font(12), Look.Soft, new Rectangle(find.Right, pad, more.Left - gap - Look.Px(12) - find.Right, Look.Px(34)), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            if (cards.Count == 0) Look.Write(g, "No genre fits that. You can add it yourself.", Look.Font(14), Look.Soft, new Rectangle(pad, top, r.Width - 2 * pad, Look.Px(32)));
        }

        protected override bool ProcessCmdKey(ref Message m, Keys key)
        {
            if (key == Keys.Escape) { Dismiss(); return true; }
            var all = cards.SelectMany(c => c.Genres).ToList();
            if (key == Keys.Enter && find.Focused) { if (over != "" && all.Contains(over)) Pick(over); return true; }
            if ((key == Keys.Down || key == Keys.Up) && all.Count > 0)
            {
                int at = all.IndexOf(over == "" ? now : over);
                over = all[at < 0 ? 0 : Math.Max(0, Math.Min(all.Count - 1, at + (key == Keys.Down ? 1 : -1)))];
                Card on = cards.First(c => c.Genres.Contains(over));
                Rectangle r = Row(on, Array.IndexOf(on.Genres, over));
                if (r.Top < top) ScrollTo(scroll - (top - r.Top)); else if (r.Bottom > page.Height - pad) ScrollTo(scroll + r.Bottom - page.Height + pad);
                find.AccessibleDescription = over;
                page.Invalidate();
                return true;
            }
            return base.ProcessCmdKey(ref m, key);
        }
    }

    /// <summary>The form for a genre, mood, voice or extra of the user's own.</summary>
    class OwnForm : Form
    {
        readonly PromptBook book;
        readonly string kind;
        readonly OwnChoice[] mine;
        readonly Canvas page;
        readonly Picker which, key, mood, like;
        readonly TextBox name = new TextBox(), words = new TextBox(), pace = new TextBox(), exclude = new TextBox();
        readonly Pill save, remove, cancel;
        readonly List<Action<Graphics>> drawn = new List<Action<Graphics>>();
        string before, wrong = "";
        /// <summary>The name that was saved, or nothing if one was removed.</summary>
        public string Made;

        const string New = "A new one", Any = "None of these";
        static readonly Dictionary<string, string[]> Hints = new Dictionary<string, string[]>
        {
            { "genre", new[] { "The sounds you want, with commas between them", "For example: shuffled drums, warm wobbly bass, bright organ stabs" } },
            { "mood", new[] { "How it should feel, in a few words", "For example: late summer evening, warm and a little sad" } },
            { "voice", new[] { "What the voice is like", "For example: raspy female, close and quiet, long echo" } },
            { "extra", new[] { "What it should sound like", "For example: rain on a window, far away church bells" } },
            { "binaural", new[] { "The pulses and how they move, with commas between them", "For example: 10 Hz alpha pulse, slow circles around the head" } }
        };

        public OwnForm(PromptBook book, string kind, string picked, string moodNow, string keyNow)
        {
            this.book = book; this.kind = kind;
            mine = book.Mine(kind);
            Text = "Add your own " + (kind == "mood" ? "feeling" : kind == "binaural" ? "binaural version" : kind);
            BackColor = Look.Card; ForeColor = Look.Text; Font = Look.Font(14);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            page = new Canvas((g, r) => drawn.ForEach(d => d(g))) { BackColor = Look.Card, Dock = DockStyle.Fill };
            Controls.Add(page);

            which = new Picker("Which one", false, new[] { New }.Concat(mine.Select(o => o.Name)).ToArray());
            key = new Picker("Key", false, Window.KeyNames.Union(new[] { keyNow }).Union(mine.Select(o => o.Key)).Where(k => k != "").ToArray());
            mood = new Picker("Feeling", false, book.Names("mood"));
            like = new Picker("Closest to", false, new[] { Any }.Concat(book.Names("mood").Except(mine.Select(o => o.Name))).ToArray());
            Window.Box(name, "Name"); Window.Box(words, Hints[kind][0]); Window.Box(pace, "Tempo in BPM"); Window.Box(exclude, "Leave out");
            name.MaxLength = 40; words.MaxLength = 300; pace.MaxLength = 3; exclude.MaxLength = 200;
            words.Multiline = true;
            save = new Pill("Save", true, Save);
            remove = new Pill("Remove", false, Remove);
            cancel = new Pill("Cancel", false, () => DialogResult = DialogResult.Cancel);
            CancelButton = cancel; AcceptButton = save;

            int pad = Look.Px(24), wide = Look.Px(432), high = Look.Px(32), half = (wide - Look.Px(10)) / 2, right = pad + half + Look.Px(10), y = Look.Px(42);
            Action<string, int, int, int> label = (t, x, top, w) => drawn.Add(g => Look.Write(g, t, Look.Font(12, true), Look.Soft, new Rectangle(x, top - Look.Px(20), w, Look.Px(18))));
            Action<Control, int, int, int, int> put = (c, x, top, w, tall) =>
            {
                page.Controls.Add(c);
                var t = c as TextBox;
                if (t == null) { c.SetBounds(x, top, w, tall); return; }
                drawn.Add(g => Look.Fill(g, new RectangleF(x, top, w, tall), 8, Look.Raised));
                t.SetBounds(x + Look.Px(10), top + (t.Multiline ? Look.Px(7) : (tall - t.PreferredHeight) / 2), w - Look.Px(20), t.Multiline ? tall - Look.Px(12) : t.PreferredHeight);
            };
            int step = Look.Px(60);
            if (mine.Length > 0) { label("Add a new one, or change one of yours", pad, y, wide); put(which, pad, y, wide, high); y += step; }
            label("Name", pad, y, wide); put(name, pad, y, wide, high); y += step;
            if (kind == "genre")
            {
                label("Tempo (BPM)", pad, y, half); put(pace, pad, y, half, high);
                label("Key", right, y, half); put(key, right, y, half, high); y += step;
                label("Feeling it starts with", pad, y, wide); put(mood, pad, y, wide, high); y += step;
            }
            label(Hints[kind][0], pad, y, wide); put(words, pad, y, wide, Look.Px(68));
            int hint = y + Look.Px(72);
            drawn.Add(g => Look.Write(g, Hints[kind][1], Look.Font(12), Look.Soft, new Rectangle(pad, hint, wide, Look.Px(18))));
            y += Look.Px(120);
            if (kind == "mood") { label("Closest to, so the instruments change to fit it too", pad, y, wide); put(like, pad, y, wide, high); y += step; }
            else { label("Leave out, if there's anything you don't want", pad, y, wide); put(exclude, pad, y, wide, high); y += step; }
            int said = y - Look.Px(22);
            drawn.Add(g => Look.Write(g, wrong, Look.Font(13), Look.Red, new Rectangle(pad, said, wide, Look.Px(36)), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak));
            y += Look.Px(20);
            put(save, pad, y, save.Wanted, high); put(cancel, save.Right + Look.Px(8), y, cancel.Wanted, high); put(remove, pad + wide - remove.Wanted, y, remove.Wanted, high);
            ClientSize = new Size(wide + 2 * pad, y + high + Look.Px(20));

            Action take = () =>
            {
                OwnChoice o = mine.FirstOrDefault(x => x.Name == which.Value);
                before = o == null ? null : o.Name;
                remove.Visible = o != null;
                o = o ?? new OwnChoice { Key = keyNow, Mood = moodNow };
                name.Text = o.Name; words.Text = o.Words; pace.Text = o.Bpm; exclude.Text = o.Exclude; key.Value = o.Key; mood.Value = o.Mood; like.Value = o.Like == "" ? Any : o.Like;
                wrong = ""; page.Invalidate();
            };
            which.Value = mine.Any(o => o.Name == picked) ? picked : New;
            which.Picked += take;
            take();
            Shown += (s, e) => name.Focus();
        }

        void Save()
        {
            Try(() => Made = book.Save(new OwnChoice { Kind = kind, Name = name.Text, Words = words.Text, Bpm = pace.Text, Key = kind == "genre" ? key.Value : "", Mood = kind == "genre" ? mood.Value : "", Exclude = exclude.Text, Like = like.Value == Any ? "" : like.Value }, before));
        }

        void Remove()
        {
            if (MessageBox.Show(this, "Remove \"" + before + "\" from your list?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes) Try(() => book.Remove(kind, before));
        }

        void Try(Action work)
        {
            try { work(); DialogResult = DialogResult.OK; return; }
            catch (ArgumentException x) { wrong = x.Message; }
            catch (IOException x) { wrong = "It couldn't be saved. " + x.Message; }
            catch (UnauthorizedAccessException x) { wrong = "It couldn't be saved. " + x.Message; }
            page.Invalidate();
        }

        public void Example(OwnChoice o) { name.Text = o.Name; words.Text = o.Words; pace.Text = o.Bpm; exclude.Text = o.Exclude; }
    }

    /// <summary>A list of the user's Suno workspaces to pick one from, with a box to search it.</summary>
    class SpaceForm : Form
    {
        readonly TextBox find = new TextBox();
        readonly ListBox list = new ListBox();
        readonly Canvas page;
        readonly Pill use, cancel;
        SunoSpace[] all = new SunoSpace[0];
        string said = "Asking Suno for your workspaces...";
        /// <summary>The picked workspace. The one without an id stands for none.</summary>
        public SunoSpace Chosen;

        public SpaceForm(SunoSpace now)
        {
            Chosen = now;
            Text = "Suno workspace for new songs";
            BackColor = Look.Card; ForeColor = Look.Text; Font = Look.Font(14);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int pad = Look.Px(24), wide = Look.Px(400), high = Look.Px(32), top = Look.Px(42), listTop = Look.Px(116), tall = Look.Px(360), foot = listTop + tall + Look.Px(16);
            page = new Canvas((g, r) =>
            {
                Look.Write(g, "Type part of the name", Look.Font(12, true), Look.Soft, new Rectangle(pad, top - Look.Px(20), wide, Look.Px(18)));
                Look.Fill(g, new RectangleF(pad, top, wide, high), 8, Look.Raised);
                Look.Write(g, said, Look.Font(13), Look.Soft, new Rectangle(pad, top + high + Look.Px(4), wide, Look.Px(36)), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }) { BackColor = Look.Card, Dock = DockStyle.Fill };
            Controls.Add(page);
            Window.Box(find, "Type part of the name");
            list.AccessibleName = "Your Suno workspaces";
            list.BorderStyle = BorderStyle.None; list.BackColor = Look.Card; list.ForeColor = Look.Text;
            list.DrawMode = DrawMode.OwnerDrawFixed; list.ItemHeight = Look.Px(36); list.IntegralHeight = false;
            use = new Pill("Use this one", true, () => { Chosen = (SunoSpace)list.SelectedItem; DialogResult = DialogResult.OK; });
            cancel = new Pill("Cancel", false, () => DialogResult = DialogResult.Cancel);
            page.Controls.AddRange(new Control[] { find, list, use, cancel });
            find.SetBounds(pad + Look.Px(10), top + (high - find.PreferredHeight) / 2, wide - Look.Px(20), find.PreferredHeight);
            list.SetBounds(pad, listTop, wide, tall);
            use.SetBounds(pad, foot, use.Wanted, high); cancel.SetBounds(use.Right + Look.Px(8), foot, cancel.Wanted, high);
            ClientSize = new Size(wide + 2 * pad, foot + high + Look.Px(20));
            AcceptButton = use; CancelButton = cancel;
            list.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                var at = (SunoSpace)list.Items[e.Index];
                Rectangle r = e.Bounds;
                using (var b = new SolidBrush(Look.Card)) e.Graphics.FillRectangle(b, r);
                Look.Smooth(e.Graphics);
                if ((e.State & DrawItemState.Selected) != 0) Look.Fill(e.Graphics, r, 8, Look.Raised);
                int count = Look.Px(90);
                Look.Write(e.Graphics, at.Id == "" ? "No workspace" : at.Name, Look.Font(14), Look.Text, new Rectangle(r.X + Look.Px(12), r.Y, r.Width - count - Look.Px(24), r.Height));
                if (at.Id != "") Look.Write(e.Graphics, at.Songs + (at.Songs == 1 ? " song" : " songs"), Look.Font(12), Look.Soft, new Rectangle(r.Right - count - Look.Px(8), r.Y, count, r.Height), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            };
            list.SelectedIndexChanged += (s, e) => { use.Enabled = list.SelectedItem != null; use.Invalidate(); };
            list.DoubleClick += (s, e) => use.PerformClick();
            find.TextChanged += (s, e) => Fill();
            find.KeyDown += (s, e) =>
            {
                int to = list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.Up ? -1 : 0);
                if (e.KeyCode != Keys.Down && e.KeyCode != Keys.Up) return;
                if (to >= 0 && to < list.Items.Count) list.SelectedIndex = to;
                e.Handled = true;
            };
            Fill();
            Shown += (s, e) => find.Focus();
        }

        public void Say(string t) { said = t; page.Invalidate(); }
        public void Take(List<SunoSpace> found) { all = found.ToArray(); Fill(); Say(all.Length == 0 ? "You have no workspaces in Suno yet." : "Songs you send from now on go there. The number tells apart ones with the same name."); }

        void Fill()
        {
            string[] looked = find.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var fit = all.Where(s => looked.All(l => s.Name.IndexOf(l, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
            if (looked.Length == 0) fit.Insert(0, new SunoSpace());
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(fit.ToArray());
            int at = fit.FindIndex(s => s.Id == Chosen.Id);
            list.SelectedIndex = fit.Count == 0 ? -1 : looked.Length > 0 || at < 0 ? 0 : at;
            list.EndUpdate();
            use.Enabled = fit.Count > 0 && all.Length > 0; use.Invalidate();
        }

        public void Example(string t) { find.Text = t; }
    }

    /// <summary>Finds a song to make a cover of: one of the user's own, one they liked, or one from a Suno link.</summary>
    class CoverForm : Form
    {
        readonly TextBox find = new TextBox();
        readonly ListBox list = new ListBox();
        readonly Canvas page;
        readonly Pill look, use, listen, none, cancel;
        readonly System.Windows.Forms.Timer pause = new System.Windows.Forms.Timer { Interval = 700 };
        string said = "", asked;
        /// <summary>Looks for songs with some words. The answer comes back through Take or Say.</summary>
        public Action<string> Search;
        /// <summary>The picked song, or null for no cover.</summary>
        public SunoSong Chosen;

        public CoverForm(bool has)
        {
            Text = "Make a cover or remix of a song";
            BackColor = Look.Card; ForeColor = Look.Text; Font = Look.Font(14);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int pad = Look.Px(24), wide = Look.Px(560), high = Look.Px(32), top = Look.Px(42), listTop = Look.Px(116), tall = Look.Px(360), foot = listTop + tall + Look.Px(16);
            look = new Pill("Search", false, () => Ask());
            int box = wide - look.Wanted - Look.Px(8);
            page = new Canvas((g, r) =>
            {
                Look.Write(g, "Type part of the title or style, or paste a Suno link", Look.Font(12, true), Look.Soft, new Rectangle(pad, top - Look.Px(20), wide, Look.Px(18)));
                Look.Fill(g, new RectangleF(pad, top, box, high), 8, Look.Raised);
                Look.Write(g, said, Look.Font(13), Look.Soft, new Rectangle(pad, top + high + Look.Px(4), wide, Look.Px(36)), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }) { BackColor = Look.Card, Dock = DockStyle.Fill };
            Controls.Add(page);
            Window.Box(find, "Type part of the title or style, or paste a Suno link");
            find.MaxLength = 200;
            list.AccessibleName = "Songs to make a cover of";
            list.BorderStyle = BorderStyle.None; list.BackColor = Look.Card; list.ForeColor = Look.Text;
            list.DrawMode = DrawMode.OwnerDrawFixed; list.ItemHeight = Look.Px(36); list.IntegralHeight = false;
            use = new Pill("Use this song", true, () => { Chosen = list.SelectedItem as SunoSong; if (Chosen != null) DialogResult = DialogResult.OK; });
            listen = new Pill("Listen", false, () => Window.Listen(list.SelectedItem as SunoSong));
            none = new Pill("No cover", false, () => { Chosen = null; DialogResult = DialogResult.OK; }) { Visible = has };
            cancel = new Pill("Cancel", false, () => DialogResult = DialogResult.Cancel);
            page.Controls.AddRange(new Control[] { find, look, list, use, listen, none, cancel });
            find.SetBounds(pad + Look.Px(10), top + (high - find.PreferredHeight) / 2, box - Look.Px(20), find.PreferredHeight);
            look.SetBounds(pad + wide - look.Wanted, top, look.Wanted, high);
            list.SetBounds(pad, listTop, wide, tall);
            int x = pad;
            foreach (Pill p in new[] { use, listen }.Concat(has ? new[] { none } : new Pill[0]).Concat(new[] { cancel })) { p.SetBounds(x, foot, p.Wanted, high); x += p.Wanted + Look.Px(8); }
            ClientSize = new Size(wide + 2 * pad, foot + high + Look.Px(20));
            CancelButton = cancel;
            list.DrawItem += (s, e) => { if (e.Index >= 0) Window.DrawSong(e, (SunoSong)list.Items[e.Index]); };
            list.SelectedIndexChanged += (s, e) => Ready();
            list.DoubleClick += (s, e) => use.PerformClick();
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) use.PerformClick(); };
            find.TextChanged += (s, e) => { pause.Stop(); pause.Start(); };
            pause.Tick += (s, e) => Ask();
            find.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (find.Text.Trim() == asked) use.PerformClick(); else Ask(); }
                int to = list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.Up ? -1 : 0);
                if (e.KeyCode != Keys.Down && e.KeyCode != Keys.Up) return;
                if (to >= 0 && to < list.Items.Count) list.SelectedIndex = to;
                e.Handled = true;
            };
            Ready();
            Shown += (s, e) => { find.Focus(); Ask(); };
            FormClosed += (s, e) => pause.Dispose();
        }

        void Ready() { use.Enabled = listen.Enabled = list.SelectedItem != null; use.Invalidate(); listen.Invalidate(); }

        void Ask()
        {
            pause.Stop();
            string text = find.Text.Trim();
            if (text == asked) return;
            asked = text;
            list.Items.Clear(); Ready();
            Say("Looking for songs...");
            Search?.Invoke(text);
        }

        public void Say(string t) { said = t; page.Invalidate(); }
        /// <summary>Shows what was found, unless the user has typed something else since.</summary>
        public void Take(string text, List<SunoSong> found)
        {
            if (text != asked) return;
            list.Items.Clear();
            list.Items.AddRange(found.ToArray());
            if (found.Count > 0) list.SelectedIndex = 0;
            Ready();
            Say(found.Count == 0 ? "No songs found. For a song by someone else, like it in Suno or paste its link here." : "Your own songs come first, then ones by others that you liked.");
        }
        public void Trouble(string text, string why) { if (text != asked) return; asked = null; Say(why); } // so that Search tries again
        public void Example(string t) { find.Text = asked = t; pause.Stop(); }
    }

    /// <summary>Asks how long a song should become, and from where Suno should carry it on.</summary>
    class LongerForm : Form
    {
        readonly TextBox length = new TextBox(), start = new TextBox();
        readonly Canvas page;
        readonly SunoSong song;
        string wrong = "";
        /// <summary>Both in seconds.</summary>
        public int Target, From;

        public LongerForm(SunoSong song, double original)
        {
            this.song = song;
            Text = "Make the song longer";
            BackColor = Look.Card; ForeColor = Look.Text; Font = Look.Font(14);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int pad = Look.Px(24), wide = Look.Px(420), high = Look.Px(32), box = Look.Px(90), first = Look.Px(116), second = Look.Px(176), foot = Look.Px(262);
            // A cover aims for its original. The ending is left out, or it would come in the middle.
            int from = (int)Math.Max(1, song.Seconds - 25), most = from + SunoLibrary.MostAdded;
            length.Text = Window.Clock(Math.Min(most, original > song.Seconds + 5 ? Math.Ceiling(original) : song.Seconds + 120));
            start.Text = Window.Clock(from);
            page = new Canvas((g, r) =>
            {
                Look.Write(g, song.Title == "" ? "Untitled" : song.Title, Look.Font(18, true), Look.Text, new Rectangle(pad, Look.Px(18), wide, Look.Px(28)));
                Look.Write(g, "It's " + Window.Clock(song.Seconds) + " now" + (original > 0 ? ", and the original is " + Window.Clock(original) : "") + ". One go can take it to " + Window.Clock(most) + ".", Look.Font(13), Look.Soft, new Rectangle(pad, Look.Px(48), wide, Look.Px(22)));
                foreach (var line in new[] { new { y = first, t = "How long should it be?", about = "Minutes and seconds, such as 6:13" }, new { y = second, t = "Carry on from", about = "Before the ending, so it doesn't end in the middle" } })
                {
                    Look.Write(g, line.t, Look.Font(14, true), Look.Text, new Rectangle(pad, line.y - Look.Px(4), wide - box - Look.Px(10), Look.Px(22)));
                    Look.Write(g, line.about, Look.Font(12), Look.Soft, new Rectangle(pad, line.y + Look.Px(18), wide - box - Look.Px(10), Look.Px(18)));
                    Look.Fill(g, new RectangleF(pad + wide - box, line.y, box, high), 8, Look.Raised);
                }
                Look.Write(g, wrong == "" ? "You're asked again before it uses credits." : wrong, Look.Font(13), wrong == "" ? Look.Soft : Look.Red, new Rectangle(pad, second + Look.Px(44), wide, Look.Px(36)), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }) { BackColor = Look.Card, Dock = DockStyle.Fill };
            Controls.Add(page);
            Window.Box(length, "How long it should be"); Window.Box(start, "Carry on from");
            var go = new Pill("Make it longer", true, Take);
            var cancel = new Pill("Cancel", false, () => DialogResult = DialogResult.Cancel);
            page.Controls.AddRange(new Control[] { length, start, go, cancel });
            length.SetBounds(pad + wide - box + Look.Px(12), first + (high - length.PreferredHeight) / 2, box - Look.Px(24), length.PreferredHeight);
            start.SetBounds(pad + wide - box + Look.Px(12), second + (high - start.PreferredHeight) / 2, box - Look.Px(24), start.PreferredHeight);
            go.SetBounds(pad, foot, go.Wanted, high); cancel.SetBounds(go.Right + Look.Px(8), foot, cancel.Wanted, high);
            ClientSize = new Size(wide + 2 * pad, foot + high + Look.Px(20));
            AcceptButton = go; CancelButton = cancel;
        }

        void Take()
        {
            Target = PromptBook.Seconds(length.Text); From = PromptBook.Seconds(start.Text);
            wrong = Target == 0 || From == 0 ? "Type minutes and seconds, such as 6:13." : From > song.Seconds ? "Carry on from a point inside the song." : Target <= song.Seconds ? "It's " + Window.Clock(song.Seconds) + " already. Type more than that."
                : Target - From > SunoLibrary.MostAdded ? "That's too much for one go. The most is " + Window.Clock(From + SunoLibrary.MostAdded) + ". You can do it again after." : Target - From < SunoLibrary.LeastAdded ? "Suno adds 15 seconds or more. Carry on from an earlier point." : "";
            if (wrong == "") DialogResult = DialogResult.OK; else page.Invalidate();
        }
    }

    /// <summary>A percentage to drag, with its name and value above it.</summary>
    class Slider : Control
    {
        int value;
        bool dragging;
        /// <summary>What a double-click goes back to.</summary>
        public Func<int> Usual;
        /// <summary>When the user moves it.</summary>
        public event Action Moved;

        public Slider(string name, string about)
        {
            Text = name;
            AccessibleName = name; AccessibleDescription = about; AccessibleRole = AccessibleRole.Slider;
            Cursor = Cursors.Hand;
            TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }

        int Knob { get { return Look.Px(14); } }
        void To(int v) { v = Math.Max(0, Math.Min(100, v)); if (v == value) return; Value = v; Moved?.Invoke(); }
        void At(int x) { To((int)Math.Round((x - Knob / 2.0) * 100 / Math.Max(1, Width - Knob))); }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); if (e.Clicks > 1) { dragging = false; if (Usual != null) To(Usual()); return; } dragging = true; if (e.Y >= Look.Px(18)) At(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) At(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); dragging = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int by = e.KeyCode == Keys.Right || e.KeyCode == Keys.Up ? 1 : e.KeyCode == Keys.Left || e.KeyCode == Keys.Down ? -1 : e.KeyCode == Keys.PageUp ? 10 : e.KeyCode == Keys.PageDown ? -10 : e.KeyCode == Keys.Home ? -100 : e.KeyCode == Keys.End ? 100 : 0;
            if (by == 0) return;
            To(value + by);
            e.Handled = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Look.Smooth(g);
            int number = Look.Px(40), line = Look.Px(18);
            Look.Write(g, Text, Look.Font(12, true), Look.Soft, new Rectangle(0, 0, Width - (Enabled ? number : 0), line));
            if (Enabled) Look.Write(g, value + "%", Look.Font(12, true), Look.Text, new Rectangle(Width - number, 0, number, line), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            float y = line + Look.Px(2) + Knob / 2f, tall = Look.Px(4), x = Knob / 2f + (Width - Knob) * value / 100f;
            Look.Fill(g, new RectangleF(0, y - tall / 2, Width, tall), 2, Look.Raised);
            if (!Enabled) return;
            Look.Fill(g, new RectangleF(0, y - tall / 2, Math.Max(tall, x), tall), 2, Look.Amber);
            using (var b = new SolidBrush(Look.Amber)) g.FillEllipse(b, x - Knob / 2f, y - Knob / 2f, Knob, Knob);
            if (Focused) using (var p = new Pen(Look.Text, 2 * Look.Scale)) g.DrawEllipse(p, x - Knob / 2f + 1, y - Knob / 2f + 1, Knob - 2, Knob - 2);
        }
    }

    /// <summary>A panel that is drawn by a function.</summary>
    class Canvas : Panel
    {
        readonly Action<Graphics, Rectangle> draw;

        public Canvas(Action<Graphics, Rectangle> draw)
        {
            this.draw = draw;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Look.Smooth(e.Graphics);
            draw(e.Graphics, ClientRectangle);
        }
    }

    class Window : Form
    {
        enum State { Start, Prompt, Songs, Working, Done, Failed }

        /// <summary>A job's steps, the words its progress lines start with, and how far along each one ends.</summary>
        class Job { public string Title, About; public string[] Steps; public string[][] Words; public double[] Ends; }

        static readonly Job Building = new Job
        {
            Title = "Building your Ableton project", About = "This takes about two or three minutes. ",
            Steps = new[] { "Read Suno's files", "Find the tempo and the first beat", "Rebuild each part from its own sound", "Try your own sounds", "Write the Ableton project" },
            Words = new[] { new[] { "Looking through the files", "Reading" }, new[] { "Finding" }, new[] { "Rebuilding" }, new[] { "Looking through your", "Trying" }, new[] { "Writing", "Done" } },
            Ends = new[] { 0.15, 0.2, 0.6, 0.92, 1 }
        };
        static readonly Job Mastering = new Job
        {
            Title = "Mastering your song", About = "It uses the version you last saved in Ableton. ",
            Steps = new[] { "Read your song", "Play every track", "Match the tone to Suno's version", "Set the loudness", "Save the master" },
            Words = new[] { new[] { "Reading" }, new[] { "Playing" }, new[] { "Comparing", "Checking the tone", "Shaping" }, new[] { "Setting" }, new[] { "Saving", "Done" } },
            Ends = new[] { 0.05, 0.45, 0.6, 0.95, 1 }
        };

        static readonly Job MasteringFile = new Job
        {
            Title = "Mastering your song", About = "It uses the file just as you exported it. ",
            Steps = new[] { "Read your song", "Shape the tone", "Set the loudness", "Save the master" },
            Words = new[] { new[] { "Reading" }, new[] { "Comparing", "Checking the tone", "Shaping" }, new[] { "Setting" }, new[] { "Saving", "Done" } },
            Ends = new[] { 0.1, 0.35, 0.95, 1 }
        };

        static readonly Job Listing = new Job
        {
            Title = "Opening your Suno songs", About = "",
            Steps = new[] { "Sign in to Suno", "List your songs" },
            Words = new[] { new[] { "Signing" }, new[] { "Listing" } },
            Ends = new[] { 0.5, 1 }
        };
        static readonly Job Making = new Job
        {
            Title = "Making your song in Suno", About = "If you stop, Suno still makes and charges for it. ",
            Steps = new[] { "Sign in to Suno", "Send your prompt", "Suno makes two versions" },
            Words = new[] { new[] { "Signing" }, new[] { "Sending" }, new[] { "Making" } },
            Ends = new[] { 0.05, 0.15, 1 }
        };
        static readonly Job Adding = new Job
        {
            Title = "Making your song longer", About = "If you stop, Suno still makes and charges for it. ",
            Steps = new[] { "Sign in to Suno", "Send the song", "Suno makes the new part, twice", "Join each one to the song" },
            Words = new[] { new[] { "Signing" }, new[] { "Sending" }, new[] { "Making" }, new[] { "Joining" } },
            Ends = new[] { 0.05, 0.1, 0.8, 1 }
        };
        static readonly Job Finding = new Job
        {
            Title = "Getting the song ready", About = "Nothing is spent yet. ",
            Steps = new[] { "Sign in to Suno", "Read the song's words and length" },
            Words = new[] { new[] { "Signing" }, new[] { "Reading" } },
            Ends = new[] { 0.3, 1 }
        };
        static readonly Job Getting = new Job
        {
            Title = "Getting your song from Suno", About = "After this it builds the Ableton project. ",
            Steps = new[] { "Find its stems, or have Suno make them", "Download the stems and the full song", "Get the MIDI" },
            Words = new[] { new[] { "Looking", "Splitting" }, new[] { "Downloading" }, new[] { "Getting the MIDI", "No MIDI" } },
            Ends = new[] { 0.2, 0.8, 1 }
        };

        readonly Canvas main, side, list;
        readonly Panel listArea = new Panel();
        readonly Pill folder, files, suno, get, find, song, back, signOut, last, lastMaster, stop, open, master, show, details, again, retry, sounds, noSounds;
        readonly Switch even, fade, tidy;
        readonly Picker target;
        static readonly string[] Programs = { "Ableton Live", "Logic Pro", "REAPER", "Any other program" };
        Target For { get { return (Target)Math.Max(0, Array.IndexOf(Programs, target.Value)); } }
        readonly TextBox bpm = new TextBox(), words = new TextBox();
        readonly PromptBook book = new PromptBook();
        readonly Pill prompt, copyLyrics, copyStyle, copyExclude, savePrompt, openPrompt, sendPrompt, listen, leavePrompt, cover, coverThis, unsung, onSite, longer;
        readonly Slider weird, close, near;
        SunoSong source; // the song to make a cover of
        string sourceWords = "";
        readonly Picker genre, key, mood, voice, length, extras, binaural, arrangement, model;
        readonly TextBox pace = new TextBox(), title = new TextBox(), own = new TextBox(), sing = new TextBox(), lyrics = new TextBox(), style = new TextBox(), exclude = new TextBox();
        string settings = "";
        bool filling;
        readonly ListBox songs = new ListBox();
        readonly Pill space;
        SunoSpace into = new SunoSpace();
        readonly SunoLibrary library;
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 100 };
        readonly bool pictures;

        State state;
        Job job = Building;
        string soundsFolder, lastSet, now = "", problem = "";
        Result result;
        volatile bool stopping;
        int step;
        double progress;
        DateTime started;
        bool dragging;

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string name, string list);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

        public static void Open(string[] inputs)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Look.Scale = g.DpiX / 96;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var w = new Window(false);
            if (inputs.Length > 0) w.Shown += (s, e) => w.Convert(inputs);
            Application.Run(w);
        }

        Window(bool pictures)
        {
            this.pictures = pictures;
            Text = "Suno to Ableton " + Version + ", " + Built;
            BackColor = Look.Back;
            ForeColor = Look.Text;
            Font = Look.Font(14);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Look.Px(920), Look.Px(680));
            MinimumSize = new Size(Look.Px(800), Look.Px(670));
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico")) try { Icon = new Icon(s); } catch (Exception) { }

            main = new Canvas(DrawMain) { BackColor = Look.Card };
            side = new Canvas(DrawSide) { BackColor = Look.Back };
            list = new Canvas(DrawParts) { BackColor = Look.Card };
            listArea.AutoScroll = true;
            listArea.BackColor = Look.Card;
            listArea.Controls.Add(list);

            folder = Button("Choose a folder", true, ChooseFolder);
            files = Button("Choose files", false, ChooseFiles);
            library = new SunoLibrary(() => stopping);
            suno = Button("Get from Suno", false, () => ListSongs(""));
            get = Button("Get and build", true, GetSong);
            find = Button("Search", false, () => ListSongs(words.Text));
            back = Button("Back", false, () => Go(State.Start));
            signOut = Button("Sign out", false, () => { library.SignOut(); songs.Items.Clear(); Go(State.Start); });
            Box(words, "Search your Suno songs");
            words.MaxLength = 200;
            words.KeyDown += (s, e) => { if (e.KeyCode != Keys.Enter) return; e.SuppressKeyPress = true; find.PerformClick(); };
            songs.AccessibleName = "Your Suno songs";
            songs.BorderStyle = BorderStyle.None;
            songs.BackColor = Look.Card;
            songs.ForeColor = Look.Text;
            songs.DrawMode = DrawMode.OwnerDrawFixed;
            songs.ItemHeight = Look.Px(40);
            songs.IntegralHeight = false;
            songs.DrawItem += (s, e) => { if (e.Index >= 0) DrawSong(e, (SunoSong)songs.Items[e.Index]); };
            songs.SelectedIndexChanged += (s, e) => { get.Enabled = coverThis.Enabled = longer.Enabled = songs.SelectedItem != null; get.Invalidate(); coverThis.Invalidate(); longer.Invalidate(); };
            songs.DoubleClick += (s, e) => get.PerformClick();
            songs.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) get.PerformClick(); };
            prompt = Button("Write a Suno prompt", false, () => Go(State.Prompt));
            genre = new Picker("Genre", false, book.Names("genre"));
            key = new Picker("Key", false, KeyNames);
            mood = new Picker("Make me feel", false, book.Names("mood"));
            voice = new Picker("Voice", false, book.Names("voice"));
            length = new Picker("Length", false, new[] { "3 min", "4 min", "5 min", "6 min", "7 min", "8 min" });
            extras = new Picker("Extras", true, book.Names("extra"));
            binaural = new Picker("Binaural", false, book.Names("binaural")) { Value = "None" };
            arrangement = new Picker("Arrangement", false, book.Names("arrangement")) { Value = "Usual" };
            model = new Picker("Suno model", false, PromptBook.Models) { Value = PromptBook.Models[0] };
            foreach (TextBox t in new[] { own, sing, lyrics, style, exclude }) { t.Multiline = true; t.AcceptsReturn = t == sing || t == lyrics || t == own; }
            lyrics.ScrollBars = style.ScrollBars = ScrollBars.Vertical;
            Box(pace, "Tempo in BPM"); Box(title, "Title"); Box(own, "Anything else, in your own words"); Box(sing, "Words to sing"); Box(lyrics, "Lyrics"); Box(style, "Style"); Box(exclude, "Exclude");
            lyrics.Font = style.Font = exclude.Font = own.Font = sing.Font = Look.Font(13);
            pace.MaxLength = 6; title.MaxLength = 80; own.MaxLength = 200;
            copyLyrics = CopyButton(lyrics); copyStyle = CopyButton(style); copyExclude = CopyButton(exclude);
            savePrompt = Button("Save", false, SavePrompt);
            openPrompt = Button("Open saved", false, OpenPrompt);
            sendPrompt = Button("Send to Suno", true, SendPrompt);
            listen = Button("Listen", false, () => Listen(songs.SelectedItem as SunoSong));
            cover = Button("Choose a song...", false, PickCover);
            coverThis = Button("Cover", false, () => { var s = songs.SelectedItem as SunoSong; if (s != null) TakeCover(s); });
            longer = Button("Longer", false, MakeLonger);
            weird = new Slider("Weirdness", "Low stays close to what you expect, high goes experimental") { Usual = () => Usual("weirdness") };
            close = new Slider("Style Influence", "How closely Suno follows the Style text") { Usual = () => Usual("influence") };
            near = new Slider("Audio Influence", "How close a cover stays to its song") { Usual = () => int.Parse(PromptBook.UsualAudio), Value = int.Parse(PromptBook.UsualAudio), Enabled = false };
            foreach (Slider s in new[] { weird, close, near }) s.Moved += () => { settings = book.Write(Wish()).Settings; main.Invalidate(); };
            space = Button("Workspace: none", false, PickSpace);
            leavePrompt = Button("Back", false, () => Go(State.Start));
            for (int i = 0; i < 3; i++)
            {
                int at = i;
                Boxes[at].TextChanged += (s, e) => { if (!filling) { byHand[at] = true; undo[at] = null; ShowRewrites(); } main.Invalidate(); };
                rewrite[at] = Button("Rewrite", false, () => Rewrite(at));
            }
            genre.Value = book.Names("genre")[0]; voice.Value = book.Names("voice")[0]; length.Value = "5 min";
            TakeGenre();
            genre.Picked += TakeGenre;
            genre.Dot = name => ColorTranslator.FromHtml(book.Colour(book.Family(name)));
            genre.Instead = OpenGenres;
            mood.Picked += TakeMood;
            foreach (Picker p in new[] { key, voice, length, extras, binaural, arrangement, model }) p.Picked += WritePrompt;
            foreach (string k in new[] { "genre", "mood", "voice", "extra", "binaural" }) { string kind = k; ListOf(kind).More = () => AddOwn(kind); FillList(kind); }
            if (book.Unread) note = "Some of your own choices couldn't be read";
            foreach (TextBox t in new[] { pace, own, sing }) t.TextChanged += (s, e) => WritePrompt();
            main.Controls.AddRange(PromptParts);
            main.Controls.AddRange(rewrite);
            song = Button("Master a WAV", false, ChooseSong);
            last = Button("Open", false, () => Start(Newest(lastSet)));
            lastMaster = Button("Master", false, () => Convert(new[] { Newest(lastSet) }));
            stop = Button("Stop", false, Stop);
            open = Button("Open in Ableton", true, () => Start(Elsewhere && result.Target != Target.Reaper ? Path.Combine(result.ProjectFolder, "How to open it.txt") : result.SetFile));
            master = Button("Master", false, () => Convert(new[] { Newest(result.SetFile) }));
            show = Button("Show in folder", false, () => Process.Start("explorer.exe", "/select,\"" + result.SetFile + "\""));
            details = Button("Full details", false, () => Start(Path.Combine(result.ProjectFolder, "What was built.txt")));
            again = Button("Do another song", false, () => Go(State.Start));
            retry = Button("Try again", true, () => Go(before));
            unsung = Button("Make it instrumental", false, MakeInstrumental);
            onSite = Button("Open it in Suno", false, () =>
            {
                Process.Start("https://suno.com/song/" + Uri.EscapeDataString(source.Id));
                note = "Copy the texts into Suno's boxes";
                Go(State.Prompt);
            });
            main.Controls.AddRange(new Control[] { folder, files, suno, song, words, find, songs, get, listen, coverThis, longer, back, signOut, last, lastMaster, stop, open, master, show, details, again, retry, unsung, onSite, listArea });

            target = new Picker("Make it for", false, Programs) { Value = Programs[0] };
            even = new Switch("Steady drums", "Even out the loudness of the hits, like a metronome");
            fade = new Switch("Fade out at the end", "Over the last 8 bars, in Ableton and REAPER");
            tidy = new Switch("Leave out faint noise", "Skips parts you can't hear, and the spare drums");
            sounds = Button("Choose folder", false, ChooseSounds);
            noSounds = Button("Remove", false, () => { UseSounds(null); File.Delete(Remembered); });
            Box(bpm, "Tempo in BPM");
            bpm.MaxLength = 6;
            side.Controls.AddRange(new Control[] { prompt, target, even, fade, tidy, sounds, noSounds, bpm });
            side.MouseDown += (s, e) => { if (e.Y >= tempoTop && e.X > side.Width - Look.Px(80) && e.Y < tempoTop + Look.Px(36)) bpm.Focus(); };
            foreach (Control c in new Control[] { lyrics, style, songs, listArea }) c.HandleCreated += (s, e) => { try { SetWindowTheme(((Control)s).Handle, "DarkMode_Explorer", null); } catch (Exception) { } }; // dark scroll bars, where Windows has them
            Controls.AddRange(new Control[] { main, side });

            even.Checked = tidy.Checked = true;
            if (!pictures) LoadSettings();
            foreach (Switch s in new[] { even, fade, tidy }) s.CheckedChanged += (o, e) => SaveSettings();
            target.Picked += () => { SaveSettings(); Named(); };
            Named();

            clock.Tick += (s, e) => { progress += (job.Ends[step] - progress) * 0.008; main.Invalidate(); };
            AllowDrop = !pictures;
            DragEnter += (s, e) => { bool ok = state != State.Working && e.Data.GetDataPresent(DataFormats.FileDrop); e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None; if (ok) Drag(true); };
            DragLeave += (s, e) => Drag(false);
            DragDrop += (s, e) => { Drag(false); var paths = (string[])e.Data.GetData(DataFormats.FileDrop); BeginInvoke((Action)(() => Convert(paths))); };
            Activated += (s, e) => { if (state == State.Start && lastSet != Newest(lastSet)) Go(State.Start); }; // back from Ableton, with the song saved under a new name
            FormClosing += (s, e) => stopping = true; // the work stops by itself and clears up what it had made so far
            Go(State.Start);
        }

        /// <summary>Puts the chosen program in the words on the screen.</summary>
        void Named()
        {
            string what = For == Target.Ableton ? "Ableton project" : For == Target.Logic ? "Logic Pro folder" : For == Target.Reaper ? "REAPER project" : "folder for any program";
            Building.Title = "Building your " + what;
            Building.Steps[4] = "Write the " + what;
            Getting.About = "After this it builds the " + what + ". ";
            main.Invalidate(); side.Invalidate();
        }

        // ---- The prompt screen

        Control[] PromptParts { get { return new Control[] { cover, genre, pace, key, mood, voice, length, extras, binaural, arrangement, model, title, own, sing, lyrics, copyLyrics, style, copyStyle, exclude, copyExclude, weird, close, near, sendPrompt, space, savePrompt, openPrompt, leavePrompt }; } }

        Pill CopyButton(TextBox from)
        {
            Pill b = null;
            var back = new System.Windows.Forms.Timer { Interval = 1500 };
            back.Tick += (s, e) => { back.Stop(); b.Text = "Copy"; };
            return b = Button("Copy", false, () => { if (from.Text == "") return; Clipboard.SetText(from.Text); b.Text = "Copied"; back.Stop(); back.Start(); });
        }

        static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }
        /// <summary>When this version was made, by the clock of the PC that built it.</summary>
        static string Built { get { return DateTime.Parse(Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "Built").Value, CultureInfo.InvariantCulture).ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture); } }

        public static readonly string[] KeyNames = new[] { "minor", "major" }.SelectMany(m => "A Bb B C C# D Eb E F F# G Ab".Split(' ').Select(n => n + " " + m)).ToArray();

        void FillList(string kind) { ListOf(kind).Fill(book.Names(kind)); }
        Picker ListOf(string kind) { return kind == "genre" ? genre : kind == "mood" ? mood : kind == "voice" ? voice : kind == "binaural" ? binaural : extras; }

        /// <summary>Opens the form for the user's own choices, and picks what they add there.</summary>
        void AddOwn(string kind)
        {
            Picker list = ListOf(kind);
            using (var f = new OwnForm(book, kind, list.Values.LastOrDefault() ?? "", mood.Value, key.Value))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                foreach (string k in new[] { "genre", "mood", "voice", "extra", "binaural" }) FillList(k);
                if (f.Made != null) list.Values = kind == "extra" ? list.Values.Concat(new[] { f.Made }).ToArray() : new[] { f.Made };
                else if (kind != "extra" && list.Value == "") list.Value = kind == "mood" ? book.Default(genre.Value, "mood") : book.Names(kind)[0];
                note = f.Made != null ? "\"" + f.Made + "\" is in your list" : "Removed from your list";
                if (kind == "genre") TakeGenre(); else if (kind == "mood") TakeMood(); else WritePrompt();
            }
        }

        GenreList genres;

        void OpenGenres()
        {
            if (genres != null && (!genres.IsDisposed || DateTime.Now - genres.ClosedAt < TimeSpan.FromMilliseconds(250))) return; // the click that closed it
            genres = new GenreList(book, genre.Value);
            genres.Picked = name => { genre.Value = name; TakeGenre(); };
            genres.More = () => AddOwn("genre");
            Point at = PointToScreen(new Point((ClientSize.Width - genres.Width) / 2, genre.Top + main.Top - Look.Px(8)));
            Rectangle room = Screen.FromControl(this).WorkingArea;
            genres.Location = new Point(Math.Max(room.Left, Math.Min(at.X, room.Right - genres.Width)), Math.Max(room.Top, Math.Min(at.Y, room.Bottom - genres.Height)));
            genres.Show(this);
        }

        int Usual(string slider) { int p; return int.TryParse(book.Default(genre.Value, slider), out p) ? p : 50; }

        /// <summary>A genre brings its own tempo, key, mood, Weirdness and Style Influence.</summary>
        void TakeGenre()
        {
            filling = true;
            pace.Text = book.Default(genre.Value, "bpm");
            mood.Value = book.Default(genre.Value, "mood");
            SetKey(book.Default(genre.Value, "key"));
            weird.Value = Usual("weirdness"); close.Value = Usual("influence");
            filling = false;
            WritePrompt();
        }

        /// <summary>Picks a key, in a list that has the ones that suit the mood first.</summary>
        void SetKey(string to)
        {
            key.Fill(KeyNames.Union(new[] { to }).Where(k => k != "").ToArray(), book.Keys(mood.Value), "Best for " + mood.Value);
            key.Value = to;
        }

        /// <summary>A mood brings its best key, unless the one that was picked suits it too.</summary>
        void TakeMood()
        {
            var best = book.Keys(mood.Value);
            bool keep = best.Length == 0 || best.Any(b => b.Key == key.Value);
            note = keep ? "" : "Key is now " + best[0].Key + ", to suit " + mood.Value;
            SetKey(keep ? key.Value : best[0].Key);
            WritePrompt();
        }

        PromptWish Wish()
        {
            int bpm;
            bool good = int.TryParse(pace.Text.Trim(), out bpm) && bpm >= 20 && bpm <= 300; // otherwise the genre's own
            return new PromptWish { Genre = genre.Value, Bpm = good ? bpm.ToString() : book.Default(genre.Value, "bpm"), Key = key.Value, Mood = mood.Value, Voice = voice.Value, Binaural = binaural.Value, Arrangement = arrangement.Value, Model = model.Value, Weirdness = weird.Value.ToString(), Influence = close.Value.ToString(), Audio = near.Value.ToString(), Cover = source == null ? "" : source.Id, CoverTitle = source == null ? "" : source.Title, Extras = extras.Values, Title = title.Text.Trim(), Own = own.Text, Words = sing.Text, Minutes = length.Value[0] - '0' };
        }

        void WritePrompt()
        {
            if (filling) return;
            PromptText fresh = book.Write(Wish());
            string[] texts = Texts(fresh);
            for (int i = 0; i < 3; i++) if (Boxes[i].Text == texts[i]) byHand[i] = false;
            undo = new string[3];
            Show(fresh, byHand);
            if (byHand.Any(b => b)) note = "Your edits are kept";
        }

        // ---- The three boxes on the right. One that the user changed by hand stays as it is, until they press Rewrite.

        bool[] byHand = new bool[3];
        string[] undo = new string[3];
        readonly Pill[] rewrite = new Pill[3];
        TextBox[] Boxes { get { return new[] { lyrics, style, exclude }; } }
        static string[] Texts(PromptText p) { return new[] { p.Lyrics, p.Style, p.Exclude }.Select(t => t.Replace("\r", "").Replace("\n", "\r\n")).ToArray(); }

        void ShowRewrites()
        {
            for (int i = 0; i < 3; i++)
            {
                rewrite[i].Text = undo[i] != null ? "Undo" : "Rewrite";
                rewrite[i].Visible = state == State.Prompt && (byHand[i] || undo[i] != null);
            }
        }

        /// <summary>Writes one box new, or brings back what was in it before that.</summary>
        void Rewrite(int at)
        {
            string was = undo[at] == null ? Boxes[at].Text : null;
            filling = true;
            Boxes[at].Text = undo[at] ?? Texts(book.Write(Wish()))[at];
            filling = false;
            byHand[at] = was == null;
            undo[at] = was;
            note = was == null ? "Your edits are back" : "Written new. Undo brings yours back";
            ShowRewrites();
            main.Invalidate();
        }

        void Show(PromptText p, bool[] keep = null)
        {
            string[] texts = Texts(p);
            bool was = filling;
            filling = true;
            for (int i = 0; i < 3; i++) if (keep == null || !keep[i]) Boxes[i].Text = texts[i];
            filling = was;
            settings = p.Settings;
            ShowRewrites();
            main.Invalidate();
        }

        static readonly string[] Heads3 = { "Lyrics", "Style", "Exclude" };
        static string Saved { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Suno prompts"); } }

        /// <summary>Keeps the prompt as a text file on this PC, never over an earlier one.</summary>
        void SavePrompt()
        {
            string folder = Saved, name = SunoExport.Clean(title.Text.Trim() == "" ? genre.Value + " prompt" : title.Text), file;
            Directory.CreateDirectory(folder);
            for (int n = 1; File.Exists(file = Path.Combine(folder, name + (n == 1 ? "" : " " + n) + ".txt")); n++) { }
            File.WriteAllText(file, new PromptText { Wish = Wish(), Lyrics = lyrics.Text, Style = style.Text, Exclude = exclude.Text, Settings = settings, Edited = string.Join(", ", Heads3.Where((h, i) => byHand[i])) }.All.Replace("\n", "\r\n"), new System.Text.UTF8Encoding(true));
            note = "Saved in Documents, Suno prompts";
            main.Invalidate();
        }

        void OpenPrompt()
        {
            Directory.CreateDirectory(Saved);
            using (var d = new OpenFileDialog { InitialDirectory = Saved, Filter = "Saved prompts|*.txt" })
                if (d.ShowDialog(this) == DialogResult.OK) TakePrompt(d.FileName);
        }

        /// <summary>Brings back a saved prompt: the choices that made it, and the text as it was left.</summary>
        void TakePrompt(string file)
        {
            PromptText p = PromptText.Read(File.ReadAllText(file));
            filling = true;
            if (book.Names("genre").Contains(p.Wish.Genre)) genre.Value = p.Wish.Genre;
            if (book.Names("voice").Contains(p.Wish.Voice)) voice.Value = p.Wish.Voice;
            pace.Text = p.Wish.Bpm; mood.Value = p.Wish.Mood; SetKey(p.Wish.Key); extras.Values = p.Wish.Extras; length.Value = Math.Max(3, Math.Min(8, p.Wish.Minutes)) + " min"; binaural.Value = p.Wish.Binaural == "" ? "None" : p.Wish.Binaural; arrangement.Value = p.Wish.Arrangement == "" ? "Usual" : p.Wish.Arrangement; model.Value = PromptBook.Models.Contains(p.Wish.Model) ? p.Wish.Model : PromptBook.Models[0];
            title.Text = p.Wish.Title; own.Text = p.Wish.Own.Replace("\n", "\r\n"); sing.Text = p.Wish.Words.Replace("\n", "\r\n");
            Func<string, int, int> set = (name, usual) => { Match m = Regex.Match(p.Settings, name + @": (\d+)"); return m.Success ? int.Parse(m.Groups[1].Value) : usual; };
            weird.Value = set("Weirdness", Usual("weirdness")); close.Value = set("Style Influence", Usual("influence")); near.Value = set("Audio Influence", near.Usual());
            sourceWords = "";
            SetCover(p.Wish.Cover == "" ? null : new SunoSong { Id = p.Wish.Cover, Title = p.Wish.CoverTitle });
            filling = false;
            // Files from before 0.10 don't say what was changed by hand, so there all that this version would write differently counts.
            string[] now = Texts(book.Write(Wish())), then = Texts(p);
            byHand = Heads3.Select((h, i) => p.Edited != null ? p.Edited.Split(',').Any(x => x.Trim() == h) : now[i].Trim() != then[i].Trim()).ToArray();
            undo = new string[3];
            Show(p);
            bool gone = genre.Value != p.Wish.Genre || voice.Value != p.Wish.Voice || mood.Value != p.Wish.Mood || binaural.Value != (p.Wish.Binaural == "" ? "None" : p.Wish.Binaural) || extras.Values.Length < p.Wish.Extras.Length;
            note = gone ? "Opened. It uses a choice that isn't in your list, so the text stays until you pick something" : "Opened " + Path.GetFileName(file);
        }
        string note = "";

        int Half { get { return (promptWide - Look.Px(10)) / 2; } }
        int promptWide, outLeft, styleTop, excludeTop, slidersTop, settingsTop, wordsTop;

        void ArrangePrompt(int w, int h)
        {
            int pad = Look.Px(24), step = Look.Px(53), high = Look.Px(32), inner = Look.Px(10);
            promptWide = Look.Px(290); outLeft = pad + promptWide + Look.Px(24);
            int right = pad + Half + inner, y = Look.Px(84);
            Action<TextBox, int, int, int, int> box = (t, x, top, w1, tall) => Put(t, x + inner, top + (t.Multiline ? Look.Px(7) : (tall - t.PreferredHeight) / 2), w1 - 2 * inner, t.Multiline ? tall - Look.Px(12) : t.PreferredHeight);
            Put(cover, pad, y, promptWide, high); y += step;
            Put(genre, pad, y, promptWide, high); y += step;
            box(pace, pad, y, Look.Px(60), high); Put(key, pad + Look.Px(70), y, Look.Px(130), high); Put(length, pad + Look.Px(210), y, Look.Px(80), high); y += step;
            Put(mood, pad, y, Half, high); Put(voice, right, y, Half, high); y += step;
            Put(extras, pad, y, Half, high); Put(binaural, right, y, Half, high); y += step;
            Put(arrangement, pad, y, Half, high); Put(model, right, y, Half, high); y += step;
            box(title, pad, y, promptWide, high); y += step;
            box(own, pad, y, promptWide, Look.Px(50)); y += Look.Px(71);
            wordsTop = y; box(sing, pad, y, promptWide, h - pad - y);

            int wide = w - outLeft - pad, copy = Look.Px(76), small = Look.Px(28);
            settingsTop = h - pad - Look.Px(34);
            slidersTop = settingsTop - Look.Px(46);
            excludeTop = slidersTop - Look.Px(36) - Look.Px(46);
            int each = (wide - Look.Px(40)) / 3;
            for (int i = 0; i < 3; i++) Put(new[] { weird, close, near }[i], outLeft + i * (each + Look.Px(20)), slidersTop, each, Look.Px(36));
            styleTop = excludeTop - Look.Px(36) - Look.Px(132);
            box(lyrics, outLeft, Look.Px(84), wide, styleTop - Look.Px(36) - Look.Px(84));
            box(style, outLeft, styleTop, wide, Look.Px(132));
            box(exclude, outLeft, excludeTop, wide, Look.Px(46));
            Put(copyLyrics, w - pad - copy, Look.Px(84) - small - Look.Px(4), copy, small);
            Put(copyStyle, w - pad - copy, styleTop - small - Look.Px(4), copy, small);
            Put(copyExclude, w - pad - copy, excludeTop - small - Look.Px(4), copy, small);
            for (int i = 0; i < 3; i++) Put(rewrite[i], w - pad - 2 * copy - Look.Px(8), new[] { copyLyrics, copyStyle, copyExclude }[i].Top, copy, small);
            Put(leavePrompt, w - pad - leavePrompt.Wanted, Look.Px(14), leavePrompt.Wanted, high);
            Put(openPrompt, leavePrompt.Left - Look.Px(8) - openPrompt.Wanted, Look.Px(14), openPrompt.Wanted, high);
            Put(savePrompt, openPrompt.Left - Look.Px(8) - savePrompt.Wanted, Look.Px(14), savePrompt.Wanted, high);
            Put(sendPrompt, w - pad - sendPrompt.Wanted, settingsTop, sendPrompt.Wanted, high);
            Put(space, outLeft, settingsTop, Math.Min(space.Wanted, wide - sendPrompt.Wanted - Look.Px(8)), high);
        }

        void DrawPrompt(Graphics g, Rectangle r)
        {
            int pad = Look.Px(24), right = pad + Half + Look.Px(10), wide = r.Width - outLeft - pad;
            Look.Write(g, "Write a Suno prompt", Look.Font(22, true), Look.Text, new Rectangle(pad, Look.Px(12), promptWide, Look.Px(36)));
            bool many = note == "" && book.Crowded(Wish());
            Look.Write(g, many ? "Many options: the genre may get lost" : note == "" ? "Pick on the left, edit on the right" : note, Look.Font(13), many ? Look.Amber : Look.Soft, new Rectangle(outLeft, Look.Px(14), savePrompt.Left - outLeft - Look.Px(10), Look.Px(32)));
            Action<string, int, int> label = (t, x, top) => Look.Write(g, t, Look.Font(12, true), Look.Soft, new Rectangle(x, top - Look.Px(20), t.Length > 20 ? promptWide : Half, Look.Px(18)));
            Action<int, int, int, int> back = (x, top, w, h) => Look.Fill(g, new RectangleF(x, top, w, h), 8, Look.Raised);
            int y = cover.Top, step = Look.Px(53), high = Look.Px(32);
            label("Cover or remix", pad, y); y += step;
            label("Genre", pad, y); y += step;
            label("BPM", pad, y); back(pad, y, Look.Px(60), high); label("Key", pad + Look.Px(70), y); label("Length", pad + Look.Px(210), y); y += step;
            label("Make me feel", pad, y); label("Voice", right, y); y += step;
            label("Extras", pad, y); label("Binaural", right, y); y += step;
            label("Arrangement", pad, y); label("Suno model", right, y); y += step;
            label("Title", pad, y); back(pad, y, promptWide, high); y += step;
            label("Anything else", pad, y); back(pad, y, promptWide, Look.Px(50));
            label(voice.Value == "Instrumental" ? "Words to sing (pick a voice first)" : !book.Sings(voice.Value) ? "Words to sing (this voice has no words)" : book.OwnWords(voice.Value) ? "Words to sing (empty: the voice's own)" : book.Default(genre.Value, "hook") != "" ? "Words to sing (empty: the style's own)" : "Words to sing, empty line between verses", pad, wordsTop); back(pad, wordsTop, promptWide, r.Height - pad - wordsTop);
            Action<string, int, TextBox, int, int> made = (t, top, box, tall, most) =>
            {
                back(outLeft, top, wide, tall);
                Look.Write(g, t, Look.Font(14, true), Look.Amber, new Rectangle(outLeft, top - Look.Px(30), Look.Px(70), Look.Px(26)));
                if (most > 0) Look.Write(g, box.TextLength.ToString("#,0", CultureInfo.InvariantCulture) + " of " + most.ToString("#,0", CultureInfo.InvariantCulture) + (box.TextLength > most ? ", too long for Suno" : ""), Look.Font(12), box.TextLength > most ? Look.Red : Look.Soft, new Rectangle(outLeft + Look.Px(72), top - Look.Px(30), Look.Px(220), Look.Px(26)));
            };
            made("Lyrics", Look.Px(84), lyrics, styleTop - Look.Px(36) - Look.Px(84), PromptBook.MostLyrics);
            made("Style", styleTop, style, Look.Px(132), PromptBook.MostStyle);
            made("Exclude", excludeTop, exclude, Look.Px(46), 0);
            Look.Write(g, "Settings", Look.Font(14, true), Look.Amber, new Rectangle(outLeft, slidersTop - Look.Px(30), Look.Px(80), Look.Px(26)));
            Look.Write(g, "Variety: 0    " + length.Value + (source == null ? "    Audio Influence is for covers" : ""), Look.Font(12), Look.Text, new Rectangle(outLeft + Look.Px(80), slidersTop - Look.Px(30), wide - Look.Px(80), Look.Px(26)));
        }

        public static void Box(TextBox box, string name)
        {
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Look.Raised;
            box.ForeColor = Look.Text;
            box.Font = Look.Font(14);
            box.AccessibleName = name;
        }

        Pill Button(string text, bool primary, Action click)
        {
            return new Pill(text, primary, () => { try { click(); } catch (Exception x) { MessageBox.Show(this, x.Message, "Suno to Ableton"); } });
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4); } catch (Exception) { } // a dark title bar, where Windows has one
        }

        void Drag(bool on) { dragging = on; main.Invalidate(); }
        static void Start(string file)
        {
            if (!File.Exists(file)) throw new FileNotFoundException("Can't find " + file + ". It may have been moved or renamed.");
            Process.Start(file);
        }

        // ---- Laying out and drawing

        /// <summary>Whether the finished song is for a program other than Ableton.</summary>
        bool Elsewhere { get { return result != null && !result.IsMaster && result.Target != Target.Ableton; } }

        void Go(State s)
        {
            state = s;
            lastSet = Newest(lastSet);
            bool mastered = s == State.Done && result.IsMaster;
            open.Text = mastered ? "Play the master" : Elsewhere ? result.Target == Target.Reaper ? "Open in REAPER" : "How to open it" : "Open in Ableton";
            folder.Visible = files.Visible = suno.Visible = song.Visible = s == State.Start;
            foreach (Control c in PromptParts) c.Visible = s == State.Prompt;
            ShowRewrites();
            side.Visible = s != State.Prompt;
            words.Visible = find.Visible = songs.Visible = get.Visible = listen.Visible = coverThis.Visible = longer.Visible = back.Visible = signOut.Visible = s == State.Songs;
            last.Visible = lastMaster.Visible = s == State.Start && lastSet != null;
            stop.Visible = s == State.Working;
            open.Visible = show.Visible = again.Visible = listArea.Visible = s == State.Done;
            details.Visible = s == State.Done && !mastered;
            master.Visible = details.Visible && !Elsewhere;
            retry.Visible = s == State.Failed;
            retry.Text = before == State.Prompt ? "Back to the prompt" : "Try again";
            unsung.Visible = s == State.Failed && refused;
            onSite.Visible = unsung.Visible && source != null;
            foreach (Control c in side.Controls) c.Enabled = s != State.Working;
            clock.Enabled = s == State.Working && !pictures;
            Arrange();
            Control first = s == State.Start ? folder : s == State.Prompt ? genre : s == State.Songs ? (songs.Items.Count > 0 ? songs : (Control)words) : s == State.Working ? stop : s == State.Done ? open : retry;
            if (!pictures && first.CanFocus) first.Focus();
        }

        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); if (main != null) Arrange(); }

        static void Put(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); }

        void Arrange()
        {
            if (retry == null || bpm.Parent == null || ClientSize.Width < 10) return;
            int gap = Look.Px(20), sideWidth = Look.Px(270), high = Look.Px(38);
            Put(side, ClientSize.Width - sideWidth - gap, gap, sideWidth, ClientSize.Height - 2 * gap);
            Put(main, gap, gap, ClientSize.Width - (state == State.Prompt ? 2 * gap : sideWidth + 3 * gap), ClientSize.Height - 2 * gap);
            if (state == State.Prompt) { ArrangePrompt(main.Width, main.Height); main.Invalidate(); return; }
            int w = main.Width, h = main.Height, pad = Look.Px(28);

            int both = folder.Wanted + files.Wanted + suno.Wanted + Look.Px(20), middle = DropBox.Top + DropBox.Height / 2;
            Put(folder, (w - both) / 2, middle + Look.Px(70), folder.Wanted, high);
            Put(files, (w - both) / 2 + folder.Wanted + Look.Px(10), middle + Look.Px(70), files.Wanted, high);
            Put(suno, files.Right + Look.Px(10), middle + Look.Px(70), suno.Wanted, high);
            Put(song, (w - song.Wanted) / 2, middle + Look.Px(152), song.Wanted, high);
            Put(signOut, w - pad - signOut.Wanted, Look.Px(26), signOut.Wanted, Look.Px(34));
            Put(find, w - pad - find.Wanted, Look.Px(80), find.Wanted, Look.Px(36));
            Put(words, pad + Look.Px(12), Look.Px(89), find.Left - pad - Look.Px(32), words.PreferredHeight);
            Put(songs, pad, Look.Px(130), w - 2 * pad, h - Look.Px(130) - high - pad - Look.Px(36));
            Put(get, pad, h - pad - high, get.Wanted, high);
            Put(listen, get.Right + Look.Px(8), h - pad - high, listen.Wanted, high);
            Put(coverThis, listen.Right + Look.Px(8), h - pad - high, coverThis.Wanted, high);
            Put(longer, coverThis.Right + Look.Px(8), h - pad - high, longer.Wanted, high);
            Put(back, longer.Right + Look.Px(8), h - pad - high, back.Wanted, high);
            Put(lastMaster, w - pad - lastMaster.Wanted, h - Look.Px(56), lastMaster.Wanted, high);
            Put(last, lastMaster.Left - Look.Px(8) - last.Wanted, h - Look.Px(56), last.Wanted, high);
            Put(stop, pad, h - pad - high, Math.Max(stop.Wanted, Look.Px(110)), high);
            Put(retry, pad, h - pad - high, retry.Wanted, high);
            Put(unsung, retry.Right + Look.Px(8), h - pad - high, unsung.Wanted, high);
            Put(onSite, unsung.Right + Look.Px(8), h - pad - high, onSite.Wanted, high);

            int x = pad;
            foreach (Pill b in new[] { open, master, show, details }) if (b == open || b == show || result == null || !result.IsMaster && (b == details || !Elsewhere)) { Put(b, x, h - pad - high, b.Wanted, high); x += b.Wanted + Look.Px(8); }
            Put(again, w - pad - again.Wanted, Look.Px(26), again.Wanted, Look.Px(34));
            Put(listArea, pad, Look.Px(118), w - 2 * pad, h - Look.Px(118) - high - pad - Look.Px(14));
            int rows = result == null ? 0 : result.Parts.Count, row = rows == 0 ? 0 : Math.Max(Look.Px(34), Math.Min(Look.Px(44), listArea.Height / rows));
            bool scrolls = rows * row > listArea.Height;
            Put(list, 0, listArea.AutoScrollPosition.Y, listArea.Width - (scrolls ? SystemInformation.VerticalScrollBarWidth + Look.Px(6) : 0), rows * row);

            Put(target, 0, Look.Px(92), side.Width, Look.Px(36));
            int y = Look.Px(174);
            foreach (Switch s in new[] { even, fade, tidy }) { Put(s, 0, y, side.Width, Look.Px(58)); y += Look.Px(68); }
            soundsTop = y + Look.Px(8);
            Put(sounds, 0, soundsTop + Look.Px(50), sounds.Wanted, Look.Px(34));
            Put(noSounds, sounds.Wanted + Look.Px(8), soundsTop + Look.Px(50), noSounds.Wanted, Look.Px(34));
            tempoTop = soundsTop + Look.Px(104);
            Put(prompt, 0, side.Height - high, side.Width, high);
            Put(bpm, side.Width - Look.Px(68), tempoTop + Look.Px(9), Look.Px(56), bpm.PreferredHeight);
            main.Invalidate(); side.Invalidate(); list.Invalidate();
        }
        int soundsTop, tempoTop;

        Rectangle DropBox { get { int pad = Look.Px(20); return new Rectangle(pad, pad, main.Width - 2 * pad, main.Height - 2 * pad - (lastSet != null ? Look.Px(56) : 0)); } }

        void DrawMain(Graphics g, Rectangle r)
        {
            g.Clear(Look.Back);
            Look.Fill(g, r, 14, Look.Card);
            int pad = Look.Px(28), wide = r.Width - 2 * pad;
            var middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            if (state == State.Start)
            {
                Rectangle box = DropBox;
                if (dragging) Look.Fill(g, box, 10, Color.FromArgb(52, 47, 38));
                Look.Outline(g, box, 10, dragging ? Look.Amber : Look.Line, dragging ? 2 : 1.5f, true);
                int cy = box.Top + box.Height / 2, cx = box.Left + box.Width / 2, size = Look.Px(64);
                // Sound waves turning into notes.
                float[] waves = { 14, 34, 24, 44, 18 };
                for (int i = 0; i < waves.Length; i++) Look.Fill(g, new RectangleF(cx - Look.Px(64) + i * Look.Px(11), cy - Look.Px(92) - Look.Px(waves[i]) / 2f, Look.Px(5), Look.Px(waves[i])), 3, Look.Amber);
                int[][] notes = { new[] { 8, -112, 26 }, new[] { 26, -98, 34 }, new[] { 8, -84, 18 }, new[] { 38, -70, 26 } };
                foreach (int[] n in notes) Look.Fill(g, new RectangleF(cx + Look.Px(n[0]), cy + Look.Px(n[1]), Look.Px(n[2]), Look.Px(9)), 3, Look.Teal);
                Look.Write(g, dragging ? "Let go to start" : "Drop your Suno song here", Look.Font(24, true), Look.Text, new Rectangle(box.Left, cy - Look.Px(44), box.Width, Look.Px(38)), middle);
                Look.Write(g, "Stems as a folder, a zip or files, with the MIDI if you have it.", Look.Font(14), Look.Soft, new Rectangle(box.Left, cy - Look.Px(2), box.Width, Look.Px(24)), middle);
                Look.Write(g, "To master, drop your Ableton file, or use a WAV you exported:", Look.Font(14), Look.Soft, new Rectangle(box.Left, cy + Look.Px(120), box.Width, Look.Px(24)), middle);
                if (lastSet != null)
                    Look.Write(g, "Last song: " + Path.GetFileNameWithoutExtension(lastSet), Look.Font(14), Look.Text, new Rectangle(pad, r.Height - Look.Px(56), last.Left - pad - Look.Px(12), Look.Px(38)));
            }
            else if (state == State.Prompt) DrawPrompt(g, r);
            else if (state == State.Songs)
            {
                Look.Write(g, "Your Suno songs", Look.Font(24, true), Look.Text, new Rectangle(pad, Look.Px(24), signOut.Left - pad - Look.Px(12), Look.Px(38)));
                Look.Fill(g, new RectangleF(pad, Look.Px(80), find.Left - pad - Look.Px(8), Look.Px(36)), 8, Look.Raised);
                Look.Write(g, songs.Items.Count == 0 ? "No songs found." : hint != "" ? hint : "You're asked first if it costs anything.", Look.Font(13), Look.Soft, new Rectangle(pad, back.Top - Look.Px(28), wide, Look.Px(22)));
            }
            else if (state == State.Working)
            {
                Look.Write(g, stopping ? "Stopping..." : job.Title, Look.Font(24, true), Look.Text, new Rectangle(pad, Look.Px(24), wide, Look.Px(38)));
                TimeSpan spent = pictures ? TimeSpan.FromSeconds(38) : DateTime.Now - started;
                Look.Write(g, stopping ? "Clearing up what was made so far." : job.About + Clock(spent.TotalSeconds) + " so far.", Look.Font(14), Look.Soft, new Rectangle(pad, Look.Px(62), wide, Look.Px(24)));
                var bar = new RectangleF(pad, Look.Px(104), wide, Look.Px(8));
                Look.Fill(g, bar, 4, Look.Raised);
                Look.Fill(g, new RectangleF(bar.X, bar.Y, (float)Math.Max(bar.Height, bar.Width * progress), bar.Height), 4, Look.Amber);
                int y = Look.Px(140), d = Look.Px(24);
                for (int i = 0; i < job.Steps.Length; i++)
                {
                    if (job == Building && i == 3 && soundsFolder == null && !pictures) continue;
                    bool done = i < step, current = i == step;
                    var dot = new RectangleF(pad, y, d, d);
                    if (done) { Look.Fill(g, dot, 12, Look.Teal); Look.Tick(g, dot.X, dot.Y, d, Look.Back); }
                    else Look.Outline(g, dot, 12, current ? Look.Amber : Look.Line, 2);
                    if (current) Look.Fill(g, new RectangleF(pad + d / 3f, y + d / 3f, d / 3f, d / 3f), 4, Look.Amber);
                    Look.Write(g, job.Steps[i], Look.Font(15, current), done || current ? Look.Text : Look.Soft, new Rectangle(pad + Look.Px(38), y, wide - Look.Px(38), d));
                    if (current) Look.Write(g, now, Look.Font(13), Look.Soft, new Rectangle(pad + Look.Px(38), y + Look.Px(25), wide - Look.Px(38), Look.Px(20)));
                    y += Look.Px(current ? 62 : 42);
                }
            }
            else if (state == State.Done)
            {
                Look.Write(g, result.Song, Look.Font(24, true), Look.Text, new Rectangle(pad, Look.Px(24), wide - again.Width - Look.Px(12), Look.Px(38)));
                int x = pad;
                foreach (string t in result.IsMaster ? new[] { "Mastered", Clock(result.Seconds), "Loudness " + result.Loudness.ToString("0", CultureInfo.InvariantCulture) + " LUFS", "Highest peak " + result.TruePeak.ToString("0", CultureInfo.InvariantCulture) + " dB" } : new[] { result.Bpm.ToString("0.##", CultureInfo.InvariantCulture) + " BPM", result.Key ?? "Key not clear", Clock(result.Seconds), result.Parts.Count(p => p.Kind == Kind.Midi) + " parts as MIDI" })
                {
                    int w = Look.Width(t, Look.Font(13, true)) + Look.Px(22);
                    var chip = new Rectangle(x, Look.Px(72), w, Look.Px(28));
                    Look.Fill(g, chip, 14, Look.Raised);
                    Look.Write(g, t, Look.Font(13, true), Look.Text, chip, middle);
                    x += w + Look.Px(8);
                }
            }
            else
            {
                Look.Write(g, "That didn't work", Look.Font(24, true), Look.Red, new Rectangle(pad, Look.Px(24), wide, Look.Px(38)));
                Look.Write(g, problem, Look.Font(15), Look.Text, new Rectangle(pad, Look.Px(78), wide, r.Height - Look.Px(170)), TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            }
        }

        /// <summary>Plays a song on its page in the browser.</summary>
        public static void Listen(SunoSong s) { if (s != null && Regex.IsMatch(s.Page ?? "", @"^https://suno\.com/")) Process.Start(s.Page); }

        public static void DrawSong(DrawItemEventArgs e, SunoSong s)
        {
            Graphics g = e.Graphics;
            bool chosen = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(Look.Card)) g.FillRectangle(b, e.Bounds);
            Look.Smooth(g);
            if (chosen) Look.Fill(g, new RectangleF(e.Bounds.X, e.Bounds.Y + 1, e.Bounds.Width, e.Bounds.Height - 2), 8, Look.Raised);
            int pad = Look.Px(12), right = e.Bounds.Right - pad, time = Look.Px(50), day = Look.Px(100);
            Look.Write(g, (s.Title == "" ? "Untitled" : s.Title) + (s.By == "" ? "" : "  by " + s.By), Look.Font(14, chosen), Look.Text, new Rectangle(e.Bounds.X + pad, e.Bounds.Y, right - time - day - e.Bounds.X - 2 * pad, e.Bounds.Height));
            DateTime made;
            if (DateTime.TryParse(s.Made, CultureInfo.InvariantCulture, DateTimeStyles.None, out made)) Look.Write(g, made.ToString("d MMM yyyy", CultureInfo.InvariantCulture), Look.Font(13), Look.Soft, new Rectangle(right - time - day, e.Bounds.Y, day, e.Bounds.Height));
            Look.Write(g, Clock(s.Seconds), Look.Font(13), Look.Soft, new Rectangle(right - time, e.Bounds.Y, time, e.Bounds.Height), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }

        void DrawParts(Graphics g, Rectangle r)
        {
            if (result == null || result.Parts.Count == 0) return;
            int row = r.Height / result.Parts.Count, tag = Look.Px(74), name = Look.Px(130);
            for (int i = 0; i < result.Parts.Count; i++)
            {
                PartMade p = result.Parts[i];
                int y = i * row;
                if (i > 0) using (var pen = new Pen(Look.Raised, Look.Px(1))) g.DrawLine(pen, 0, y, r.Width, y);
                Color c = p.Kind == Kind.Midi || p.Kind == Kind.Played ? Look.Teal : p.Kind == Kind.Audio ? Look.Blue : p.Kind == Kind.Part ? Look.Amber : Look.Soft;
                var box = new Rectangle(0, y + (row - Look.Px(22)) / 2, tag, Look.Px(22));
                Look.Fill(g, box, 6, Color.FromArgb(38, c));
                Look.Write(g, p.Kind == Kind.Midi ? "MIDI" : p.Kind == Kind.Audio ? "Audio" : p.Kind == Kind.Played ? "In" : p.Kind == Kind.Part ? "Partly" : "Left out", Look.Font(12, true), c, box, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                Look.Write(g, p.Name, Look.Font(14, true), p.Kind == Kind.LeftOut ? Look.Soft : Look.Text, new Rectangle(tag + Look.Px(14), y, name, row));
                int from = p.Name == "" ? tag + Look.Px(14) : tag + Look.Px(20) + name;
                Look.Write(g, p.Note, Look.Font(13), Look.Soft, new Rectangle(from, y, r.Width - from, row));
            }
        }

        void DrawSide(Graphics g, Rectangle r)
        {
            Look.Write(g, "Suno to Ableton", Look.Font(20, true), Look.Text, new Rectangle(0, Look.Px(4), r.Width, Look.Px(30)));
            Look.Write(g, "Version " + Version + ", " + Built, Look.Font(13), Look.Soft, new Rectangle(0, Look.Px(34), r.Width, Look.Px(20)));
            Look.Write(g, "Make it for", Look.Font(13, true), Look.Amber, new Rectangle(0, Look.Px(66), r.Width, Look.Px(20)));
            Look.Write(g, "Options", Look.Font(13, true), Look.Amber, new Rectangle(0, Look.Px(144), r.Width, Look.Px(20)));
            Look.Write(g, "My sounds", Look.Font(14, true), Look.Text, new Rectangle(0, soundsTop, r.Width, Look.Px(22)));
            Look.Write(g, soundsFolder ?? "Splice or other packs, for the drum kits and swaps", Look.Font(12), Look.Soft, new Rectangle(0, soundsTop + Look.Px(22), r.Width, Look.Px(20)), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | (soundsFolder == null ? TextFormatFlags.EndEllipsis : TextFormatFlags.PathEllipsis));
            Look.Write(g, "Tempo (BPM)", Look.Font(14, true), Look.Text, new Rectangle(0, tempoTop, r.Width - Look.Px(90), Look.Px(20)));
            Look.Write(g, "Leave empty to find it", Look.Font(12), Look.Soft, new Rectangle(0, tempoTop + Look.Px(20), r.Width - Look.Px(90), Look.Px(18)));
            Look.Fill(g, new RectangleF(r.Width - Look.Px(80), tempoTop, Look.Px(80), Look.Px(36)), 8, Look.Raised);
        }

        internal static string Clock(double seconds) { return (int)(seconds / 60) + ":" + ((int)seconds % 60).ToString("00"); }

        // ---- What is remembered between runs

        static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Suno to Ableton"); } }
        static string Remembered { get { return Path.Combine(Folder, "sounds folder.txt"); } }
        static string Settings { get { return Path.Combine(Folder, "settings.txt"); } }

        void LoadSettings()
        {
            try
            {
                if (File.Exists(Remembered)) UseSounds(File.ReadAllText(Remembered).Trim());
                if (File.Exists(Settings))
                    foreach (string line in File.ReadAllLines(Settings))
                    {
                        int i = line.IndexOf('=');
                        if (i < 0) continue;
                        string key = line.Substring(0, i), value = line.Substring(i + 1);
                        if (key == "steady drums") even.Checked = value == "yes";
                        else if (key == "fade out") fade.Checked = value == "yes";
                        else if (key == "leave out noise") tidy.Checked = value == "yes";
                        else if (key == "make it for" && Programs.Contains(value)) target.Value = value;
                        else if (key == "workspace" && value.Contains("|")) { into = new SunoSpace { Id = value.Split('|')[0], Name = value.Substring(value.IndexOf('|') + 1) }; ShowSpace(); }
                        else if (key == "last song" && File.Exists(value)) lastSet = value;
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            UseSounds(soundsFolder);
        }

        void SaveSettings()
        {
            if (pictures) return;
            Func<bool, string> say = on => on ? "yes" : "no";
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(Settings, new[] { "steady drums=" + say(even.Checked), "fade out=" + say(fade.Checked), "leave out noise=" + say(tidy.Checked), "make it for=" + target.Value, "workspace=" + into.Id + "|" + into.Name, "last song=" + lastSet });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void UseSounds(string path)
        {
            soundsFolder = path != null && Directory.Exists(path) ? path : null;
            sounds.Text = soundsFolder == null ? "Choose folder" : "Change";
            noSounds.Visible = soundsFolder != null;
            Arrange();
        }

        // ---- Choosing and converting

        void ChooseFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick the folder that holds your Suno stems", ShowNewFolderButton = false })
                if (d.ShowDialog(this) == DialogResult.OK) Convert(new[] { d.SelectedPath });
        }

        void ChooseFiles()
        {
            using (var d = new OpenFileDialog { Multiselect = true, Filter = "Suno files or an Ableton song|*.zip;*.wav;*.mp3;*.mid;*.midi;*.als" })
                if (d.ShowDialog(this) == DialogResult.OK) Convert(d.FileNames);
        }

        void ChooseSong()
        {
            using (var d = new OpenFileDialog { Title = "Pick the song you exported from Ableton", Filter = "A finished song|*.wav;*.mp3" })
                if (d.ShowDialog(this) == DialogResult.OK) Convert(new[] { d.FileName }, true);
        }

        void ChooseSounds()
        {
            string splice = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Splice");
            using (var d = new FolderBrowserDialog { Description = "Pick the folder that holds your Splice sounds or other sample packs", ShowNewFolderButton = false, SelectedPath = soundsFolder ?? (Directory.Exists(splice) ? splice : "") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                UseSounds(d.SelectedPath);
                Directory.CreateDirectory(Folder);
                File.WriteAllText(Remembered, d.SelectedPath);
            }
        }

        /// <summary>The Live Set saved last in the same project, since songs get saved under new names while they are worked on.</summary>
        static string Newest(string set)
        {
            if (set == null || !Directory.Exists(Path.GetDirectoryName(set) ?? "")) return set;
            try { return new DirectoryInfo(Path.GetDirectoryName(set)).GetFiles("*.als").Where(f => !f.Name.EndsWith(" - Suno original.als")).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).FirstOrDefault() ?? set; }
            catch (IOException) { return set; }
            catch (UnauthorizedAccessException) { return set; }
        }

        void Stop() { stopping = true; stop.Enabled = false; main.Invalidate(); }

        State before = State.Start; // where a failed job was started
        bool refused; // because of the words
        void Fail(string why, State from = State.Start, bool words = false) { problem = why; before = from; refused = words; Go(State.Failed); }

        void Convert(string[] inputs, bool finished = false)
        {
            if (state == State.Working) return;
            var options = new Options { Target = For, Sounds = soundsFolder, FadeOut = fade.Checked, UnevenDrums = !even.Checked, KeepSpares = !tidy.Checked, Stopped = () => stopping };
            string typed = bpm.Text.Trim().Replace(',', '.');
            Job what = finished ? MasteringFile : inputs.Any(f => f.EndsWith(".als", StringComparison.OrdinalIgnoreCase)) ? Mastering : Building;
            if (what == Mastering && inputs.Length > 1) { Fail("Drop one Ableton song at a time to master it."); return; }
            if (what == Building && typed != "" && (!double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out options.Bpm) || options.Bpm < 20 || options.Bpm > 999))
            {
                Fail("The tempo box needs a number between 20 and 999, or nothing.");
                return;
            }
            Run(what, say => what != Building ? Master.Run(inputs[0], options, say) : Converter.Run(inputs, options, say), made =>
            {
                result = made;
                foreach (string m in made.Missing) made.Parts.Add(new PartMade { Name = "", Kind = Kind.LeftOut, Note = m });
                if (!finished && !Elsewhere) lastSet = made.IsMaster ? Path.GetFullPath(inputs[0]) : made.SetFile;
                SaveSettings();
                Go(State.Done);
                if (!ContainsFocus) Activate();
            }, State.Start);
        }

        // ---- Songs from Suno

        void ListSongs(string query)
        {
            words.Text = query;
            Run(Listing, say =>
            {
                SignIn(say);
                say("Listing your songs...");
                return library.Songs(query);
            }, List, State.Start);
        }

        void SignIn(Action<string> say)
        {
            // Suno can ask for it later too, when something needs a permission that the user hasn't given yet.
            library.Browse = page => { say("Signing in: say yes on Suno's page in your browser. This goes on by itself."); Process.Start(page); };
            if (!library.SignedIn) library.SignIn();
        }

        string hint = ""; // under the song list

        void List(List<SunoSong> found) { List(found, ""); }
        void List(List<SunoSong> found, string tip)
        {
            hint = tip;
            songs.Items.Clear();
            songs.Items.AddRange(found.ToArray());
            get.Enabled = coverThis.Enabled = longer.Enabled = false;
            if (found.Count > 0) songs.SelectedIndex = 0;
            Go(State.Songs);
            if (!ContainsFocus) Activate();
        }

        /// <summary>Has Suno make the song, then shows the versions, ready to listen to or to build in Ableton.</summary>
        void SendPrompt()
        {
            if (lyrics.TextLength > PromptBook.MostLyrics || style.TextLength > PromptBook.MostStyle) throw new InvalidOperationException("The Lyrics or Style text is too long for Suno. Shorten it first.");
            PromptWish w = Wish();
            if (w.Title == "") w.Title = source == null ? w.Genre : CoverName(w);
            var p = new PromptText { Wish = w, Lyrics = lyrics.Text, Style = style.Text, Exclude = exclude.Text, Settings = settings };
            note = "";
            double wanted = source != null && source.Seconds > 0 ? source.Seconds : w.Minutes * 60;
            Run(Making, say => { SignIn(say); return library.Make(p, into, say, Agreed); }, made => { words.Text = w.Title; List(made, made.Any(s => s.Seconds < wanted - 20) ? "Shorter than you wanted? Pick one and press Longer." : ""); }, State.Prompt);
        }

        /// <summary>Goes back to the prompt without a singer. Nothing is sent yet.</summary>
        void MakeInstrumental()
        {
            voice.Value = "Instrumental";
            WritePrompt();
            if (byHand[0]) Rewrite(0); // edited lyrics would still hold the words; Undo brings them back
            note = "Instrumental now, no words are sent";
            Go(State.Prompt);
        }

        /// <summary>Asks how long the song should be, and has Suno add to it.</summary>
        void MakeLonger()
        {
            var song = songs.SelectedItem as SunoSong;
            if (song == null) return;
            Run(Finding, say => { SignIn(say); say("Reading the song..."); return new[] { library.OriginalLength(song) }; }, original =>
            {
                Go(State.Songs);
                int from, target;
                using (var f = new LongerForm(song, original[0]))
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    from = f.From; target = f.Target;
                }
                Run(Adding, say => { SignIn(say); return library.Longer(song, from, target, into, say, Agreed); }, made => List(made, made.Any(s => s.Seconds < target - 20) ? "Still too short? Pick one and press Longer again." : ""), State.Songs);
            }, State.Songs);
        }

        /// <summary>A cover's title when the user gave none, no longer than a title may be.</summary>
        static string CoverName(PromptWish w)
        {
            string end = " (" + w.Genre + " cover)";
            return (w.CoverTitle.Length + end.Length > 80 ? w.CoverTitle.Substring(0, Math.Max(0, 80 - end.Length)).TrimEnd() : w.CoverTitle) + end;
        }

        /// <summary>Lets the user find a song to make a cover of.</summary>
        void PickCover()
        {
            stopping = false;
            SunoSong chosen;
            using (var f = new CoverForm(source != null))
            using (var wake = new AutoResetEvent(false))
            {
                Action<Action> later = a => { try { f.BeginInvoke(a); } catch (InvalidOperationException) { } }; // it was closed
                string wanted = null;
                bool closed = false; // apart from stopping, which the next job sets back
                f.Search = text => { Volatile.Write(ref wanted, text); wake.Set(); };
                library.Forget();
                // One search at a time. What was typed meanwhile is looked for next.
                var asking = new Thread(() =>
                {
                    while (!Volatile.Read(ref closed))
                    {
                        string text = Interlocked.Exchange(ref wanted, null);
                        if (text == null) { try { wake.WaitOne(200); } catch (ObjectDisposedException) { } continue; }
                        try
                        {
                            bool signed = library.SignedIn;
                            SignIn(t => later(() => f.Say(t)));
                            if (!signed) later(() => { f.Say("Looking for songs..."); f.Activate(); });
                            List<SunoSong> found = library.Coverable(text);
                            later(() => f.Take(text, found));
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception x) { later(() => f.Trouble(text, x.Message)); }
                    }
                }) { IsBackground = true };
                f.Shown += (s, e) => asking.Start();
                DialogResult said = f.ShowDialog(this);
                stopping = true;
                Volatile.Write(ref closed, true);
                asking.Join(3000);
                if (said != DialogResult.OK) return;
                chosen = f.Chosen;
            }
            if (chosen != null) { TakeCover(chosen); return; }
            if (sourceWords != "" && sing.Text == sourceWords) sing.Text = "";
            sourceWords = "";
            SetCover(null);
            note = "No cover: this makes a new song";
            WritePrompt();
        }

        /// <summary>Gets the song's words and length from Suno, and opens the prompt screen for a cover of it.</summary>
        void TakeCover(SunoSong song)
        {
            State from = state;
            Run(Finding, say => { SignIn(say); say("Reading the song..."); return library.One(song.Id); }, found => UseCover(found), from);
        }

        void UseCover(SunoSong song)
        {
            string words = PromptBook.SungWords(song.Lyrics).Replace("\n", "\r\n");
            filling = true;
            // Suno sings none of the song's words unless they are sent along. Words that the user typed themselves stay.
            bool take = sing.Text.Trim() == "" || sing.Text == sourceWords;
            if (take) { sing.Text = words; sourceWords = words; }
            length.Value = Math.Max(3, Math.Min(SunoLibrary.MostMinutes, (int)Math.Ceiling(song.Seconds / 60 - 0.1))) + " min";
            filling = false;
            SetCover(song);
            WritePrompt();
            note = words == "" || !take ? "Pick the style for your cover" : book.Sings(voice.Value) ? "The song's words are in Words to sing" : "Pick a voice to sing its words";
            Go(State.Prompt);
            if (!ContainsFocus) Activate();
        }

        void SetCover(SunoSong song)
        {
            source = song;
            cover.Text = song == null ? "Choose a song..." : song.Title == "" ? "Untitled" : song.Title;
            near.Enabled = song != null;
            Making.Steps[1] = song == null ? "Send your prompt" : "Send your cover";
            cover.Invalidate(); main.Invalidate();
        }

        /// <summary>Lets the user pick the Suno workspace that new songs go into.</summary>
        void PickSpace()
        {
            stopping = false;
            using (var f = new SpaceForm(into))
            {
                Action<Action> later = a => { try { f.BeginInvoke(a); } catch (InvalidOperationException) { } }; // it was closed
                var asking = new Thread(() =>
                {
                    try
                    {
                        SignIn(t => later(() => f.Say(t)));
                        later(() => f.Say("Asking Suno for your workspaces..."));
                        List<SunoSpace> found = library.Spaces();
                        later(() => { f.Take(found); f.Activate(); });
                    }
                    catch (Exception x) { later(() => f.Say(x.Message)); }
                }) { IsBackground = true };
                f.Shown += (s, e) => asking.Start();
                DialogResult said = f.ShowDialog(this);
                stopping = true;
                asking.Join(3000);
                if (said != DialogResult.OK) return;
                into = f.Chosen;
            }
            ShowSpace(); SaveSettings();
        }

        void ShowSpace()
        {
            space.Text = "Workspace: " + (into.Id == "" ? "none" : into.Name);
            if (state == State.Prompt) Arrange();
            space.Invalidate(); main.Invalidate();
        }

        void GetSong()
        {
            var song = songs.SelectedItem as SunoSong;
            if (song == null) return;
            string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Suno to Ableton");
            Run(Getting, say => library.Fetch(song, home, say, Agreed), files => Convert(new[] { files }), State.Songs);
        }

        /// <summary>Asks before anything is spent. Closing the window or the question means no.</summary>
        bool Agreed(string question)
        {
            try { return (bool)Invoke((Func<bool>)(() => MessageBox.Show(this, question, "Suno to Ableton", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)); }
            catch (InvalidOperationException) { return false; }
        }

        // ---- Working in the background

        void Run<T>(Job what, Func<Action<string>, T> work, Action<T> done, State stopped) where T : class
        {
            if (state == State.Working) return;
            job = what;
            stopping = false; stop.Enabled = true;
            step = 0; progress = 0; now = ""; started = DateTime.Now;
            Go(State.Working);
            // Not a background thread: when the window is closed half way, it still gets to clear up after itself.
            new Thread(() =>
            {
                T made = null; Exception wrong = null;
                Action<string> say = t => Later(() => Say(t));
                try { made = work(say); }
                catch (Exception e) { wrong = e; }
                Later(() =>
                {
                    if (wrong is OperationCanceledException) { Go(stopped); return; }
                    if (made == null) { Fail(wrong.Message, stopped, wrong is WordsRefused); return; }
                    state = State.Start; // so that the next job can begin
                    done(made);
                });
            }).Start();
        }

        void Later(Action a) { try { BeginInvoke(a); } catch (InvalidOperationException) { } } // the window was closed

        void Say(string t)
        {
            now = t;
            int at = Array.FindIndex(job.Words, words => words.Any(t.StartsWith));
            if (at > step) { step = at; progress = Math.Max(progress, job.Ends[at - 1]); }
            main.Invalidate();
        }

        // ---- Pictures of the window, to check how it looks without a screen

        public static void Pictures(string folder)
        {
            Look.Scale = 2;
            Directory.CreateDirectory(folder);
            using (var w = new Window(true))
            {
                w.ShowInTaskbar = false;
                w.StartPosition = FormStartPosition.Manual;
                w.Location = new Point(-10000, -10000);
                w.Show();
                w.soundsFolder = @"D:\Sounds";
                w.sounds.Text = "Change";
                w.lastSet = "Glass Harbour 14.als";
                w.Go(State.Start); w.Picture(folder, "1 start");
                w.step = 2; w.progress = 0.41; w.now = "Rebuilding Bass from its own sounds...";
                w.Go(State.Working); w.Picture(folder, "2 working");
                w.result = new Result { Song = "Glass Harbour", Bpm = 133, Key = "A minor", Seconds = 363 };
                foreach (string p in new[] { "Lead Vocals|1|Suno's own recording", "Drums|0|close to the original", "Bass|0|close to the original", "Guitar|0|close to the original", "Keyboard|0|close to the original", "Strings|0|close to the original", "Synth|0|close to the original", "Percussion|1|only where it can be heard", "Brass|2|only faint noise under the song", "Other|2|only faint noise under the song" })
                {
                    string[] f = p.Split('|');
                    w.result.Parts.Add(new PartMade { Name = f[0], Kind = (Kind)int.Parse(f[1]), Note = f[2] });
                }
                w.Go(State.Done); w.Picture(folder, "3 done");
                w.result.Target = Target.Logic; w.target.Value = Programs[1]; w.Named(); w.Go(State.Done); w.Picture(folder, "13 done for Logic");
                w.result.Target = Target.Reaper; w.target.Value = Programs[2]; w.Named(); w.Go(State.Done); w.Picture(folder, "14 done for REAPER");
                w.result.Target = Target.Ableton; w.target.Value = Programs[0]; w.Named();
                w.job = Mastering; w.step = 1; w.progress = 0.28; w.now = "Playing Keyboard...";
                w.Go(State.Working); w.Picture(folder, "4 mastering");
                w.result = new Result { Song = "Glass Harbour Final", IsMaster = true, Seconds = 361, Loudness = -10, TruePeak = -1.05 };
                foreach (string p in new[] { "Drums", "Bass", "Guitar", "Keyboard", "Strings" }) w.result.Parts.Add(new PartMade { Name = p, Kind = Kind.Played, Note = "just as in your song" });
                w.result.Parts.Add(new PartMade { Name = "Synth", Kind = Kind.Part, Note = "without its extra effects" });
                w.result.Parts.Add(new PartMade { Name = "", Kind = Kind.LeftOut, Note = "EQ Eight on Synth is not in it." });
                w.Go(State.Done); w.Picture(folder, "5 mastered");
                w.songs.Items.AddRange(new[] { new SunoSong { Title = "Glass Harbour", Made = "2026-11-05", Seconds = 361 }, new SunoSong { Title = "Paper Lanterns", Made = "2026-10-21", Seconds = 214 }, new SunoSong { Title = "Slow Comet", Made = "2026-10-02", Seconds = 187 } });
                w.songs.SelectedIndex = 0;
                w.Go(State.Songs); w.Picture(folder, "7 songs");
                w.genre.Value = "Darkside jungle"; w.TakeGenre(); w.voice.Value = "Ragga MC"; w.extras.Values = new[] { "Healing tones", "Deep space layers" }; w.model.Value = PromptBook.Models[3]; w.binaural.Value = "Uplifting"; w.WritePrompt();
                w.into = new SunoSpace { Id = "1", Name = "Night drives", Songs = 10 }; w.ShowSpace();
                w.Go(State.Prompt); w.Picture(folder, "9 prompt");
                using (var f = new SpaceForm(w.into) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = w.Location })
                {
                    f.Take(new List<SunoSpace> { new SunoSpace { Id = "2", Name = "Everything else", Songs = 214 }, w.into, new SunoSpace { Id = "3", Name = "Demos", Songs = 38 }, new SunoSpace { Id = "4", Name = "Demos", Songs = 1 } });
                    f.Show(); Picture(f, folder, "16 workspace");
                }
                using (var f = new CoverForm(true) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = w.Location })
                {
                    f.Show(); f.Example("glass");
                    f.Take("glass", new List<SunoSong> { new SunoSong { Title = "Glass Harbour", Made = "2026-11-05", Seconds = 361 }, new SunoSong { Title = "Glass Rooms", By = "someone", Made = "2026-10-21", Seconds = 214 } });
                    Picture(f, folder, "18 choose a cover");
                }
                using (var f = new LongerForm(new SunoSong { Title = "Glass Harbour (Hard techno cover)", Seconds = 202 }, 361) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = w.Location }) { f.Show(); Picture(f, folder, "21 longer"); }
                w.UseCover(new SunoSong { Id = "5", Title = "Glass Harbour", Seconds = 361, Lyrics = "[Verse]\nMade-up words for a picture\nOne more line\n\n[Chorus]\nAnd the chorus" }); w.near.Value = 65; w.Picture(folder, "19 cover");
                foreach (string look in new[] { "", "italian" })
                    using (var f = new GenreList(w.book, w.genre.Value) { Location = w.Location })
                    {
                        f.Find(look);
                        f.Show(); Picture(f, folder, look == "" ? "15 genres" : "17 genres found");
                    }
                w.style.Text += " Edited."; w.arrangement.Value = "With a chorus"; w.WritePrompt(); w.Picture(folder, "12 edited"); w.Rewrite(1);
                using (var f = new OwnForm(w.book, "genre", "", "Uplifting", "A minor") { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = w.Location })
                {
                    f.Example(new OwnChoice { Name = "UK garage", Bpm = "132", Words = "shuffled drums, warm wobbly bass, chopped vocals", Exclude = "heavy guitars" });
                    f.Show(); Picture(f, folder, "11 add your own");
                }
                w.job = Making; w.step = 2; w.progress = 0.5; w.now = "Making your song: 0 of 2 finished...";
                w.Go(State.Working); w.Picture(folder, "10 making");
                w.job = Getting; w.step = 1; w.progress = 0.46; w.now = "Downloading Synth (6 of 13)...";
                w.Go(State.Working); w.Picture(folder, "8 getting");
                w.Fail("Suno's check took the lyrics for copyrighted ones, so it made no song. That can happen with your own songs too.\n\nThe words it was sent:\n\nMade-up words for a picture\nOne more line\n\nYou can change them, or make it instrumental. Or make this cover on Suno's own site: the prompt screen has the text to copy and the slider values.\n\nIt cost no credits.", State.Prompt, true); w.Picture(folder, "20 words refused");
                w.Fail("Can't work out the tempo. Type the song's BPM in the box and try again."); w.Picture(folder, "6 problem");
            }
        }

        void Picture(string folder, string name) { Picture(this, folder, name); }
        static void Picture(Form w, string folder, string name)
        {
            Application.DoEvents();
            using (var all = new Bitmap(w.ClientSize.Width, w.ClientSize.Height))
            {
                using (Graphics g = Graphics.FromImage(all)) { g.Clear(w.BackColor); Draw(g, w, Point.Empty); }
                all.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            }
        }

        static void Draw(Graphics g, Control parent, Point at)
        {
            foreach (Control c in parent.Controls)
            {
                if (!c.Visible || c.Width < 1 || c.Height < 1) continue;
                using (var one = new Bitmap(c.Width, c.Height)) { c.DrawToBitmap(one, new Rectangle(Point.Empty, c.Size)); g.DrawImageUnscaled(one, at.X + c.Left, at.Y + c.Top); }
                Draw(g, c, new Point(at.X + c.Left, at.Y + c.Top));
            }
        }
    }
}
#endif
