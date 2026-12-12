using System;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace FoodBuffOverlay
{
    internal sealed class PartyForm : Form
    {
        private struct PartyRow
        {
            public string Name;
            public string Text;
            public FoodBuffDisplay Display;
        }

        private FoodBuffDisplay[] pending = Array.Empty<FoodBuffDisplay>();
        private PartyRow[] rows = Array.Empty<PartyRow>();
        private readonly StringBuilder description = new StringBuilder();
        private bool hasMissing;
        private string language;
        private bool fitting;
        private const int VerticalMargin = 12;
        private readonly PluginSettings settings;
        private bool locked;
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        public PartyForm(PluginSettings settings)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(1, 2, 3);
            TransparencyKey = BackColor;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            ShowInTaskbar = false;
            Opacity = settings.PartyOpacityPercent / 100d;
            TopMost = true;
            this.settings = settings;
            locked = settings.PartyLocked;
            SetRosterSize(1);
            var saved = new Point(settings.PartyLeft, settings.PartyTop);
            Location = Screen.AllScreens.Any(s => s.WorkingArea.Contains(saved)) ? saved : Screen.PrimaryScreen.WorkingArea.Location;
            SizeChanged += (s, e) =>
            {
                if (fitting || locked || !Visible || rows.Length == 0) return;
                settings.PartyWidth = Width;
                settings.PartyRowHeight = Math.Max(24, Math.Min(90, (Height - VerticalMargin) / rows.Length));
            };
            MouseDown += StartDrag;
            LocationChanged += (s,e) =>
            {
                if (Visible && !locked) { settings.PartyLeft = Left; settings.PartyTop = Top; }
            };
        }
        private void StartDrag(object sender, MouseEventArgs e)
        {
            if (locked || e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x08000080; if (locked) p.ExStyle |= 0x20; return p; }
        }
        private void SetRosterSize(int count)
        {
            fitting = true;
            try
            {
                MinimumSize = new Size(180, VerticalMargin + count * 24);
                MaximumSize = new Size(620, VerticalMargin + count * 90);
                Size = new Size(settings.PartyWidth, VerticalMargin + count * settings.PartyRowHeight);
            }
            finally { fitting = false; }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x84 && !locked)
            {
                var raw = message.LParam.ToInt64();
                var point = PointToClient(new Point((short)raw, (short)(raw >> 16)));
                int hit = OverlayForm.ResizeHit(point, ClientSize);
                if (hit != 0) { message.Result = new IntPtr(hit); return; }
            }
            base.WndProc(ref message);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (rows.Length == 0) return;
            OverlayForm.PaintFrame(e.Graphics, ClientSize, hasMissing, locked);
            int height = (ClientSize.Height - VerticalMargin) / rows.Length;
            using (var font = new Font(Localization.FontFamily(language), Math.Max(9f, Math.Min(18f, height * .37f)), FontStyle.Bold))
            {
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = rows[i];
                    int right = Math.Min(ClientSize.Width / 2, TextRenderer.MeasureText(e.Graphics, row.Text, font).Width + 4);
                    int y = VerticalMargin / 2 + i * height;
                    var color = row.Display.Condition == FoodBuffCondition.Missing ? Color.FromArgb(255, 100, 106)
                        : row.Display.Condition == FoodBuffCondition.Expiring ? Color.FromArgb(255, 184, 72) : Color.Wheat;
                    TextRenderer.DrawText(e.Graphics, row.Name, font, new Rectangle(15, y, Width - right - 31, height), Color.FloralWhite, flags);
                    TextRenderer.DrawText(e.Graphics, row.Text, font, new Rectangle(Width - right - 12, y, right, height), color, flags | TextFormatFlags.Right);
                }
            }
        }

        public void RefreshRows(FfxivDataSource source, FoodBuffLogTracker tracker)
        {
            var opacity = settings.PartyOpacityPercent / 100d;
            if (Opacity != opacity) Opacity = opacity;
            bool changed = locked != settings.PartyLocked;
            if (changed)
            {
                locked = settings.PartyLocked;
                if (IsHandleCreated)
                {
                    var style = GetWindowLong(Handle, -20);
                    SetWindowLong(Handle, -20, locked ? style | 0x20 : style & ~0x20);
                }
            }
            if (!settings.PartyPreview && (!settings.PartyOverlay || source.Party.Count == 0 || (settings.PartyDutyOnly && !source.InDuty)))
            {
                if (Visible) Hide();
                return;
            }
            // Test the entire roster before formatting any text. Most ticks have no warning.
            var sample = source.Party.Count == 0;
            int count = sample ? 2 : source.Party.Count;
            if (pending.Length != count) pending = new FoodBuffDisplay[count];
            if (sample)
            {
                pending[0] = new FoodBuffDisplay(settings.PartyWarningMinutes >= 12 ? FoodBuffCondition.Expiring : FoodBuffCondition.Active, 719);
                pending[1] = new FoodBuffDisplay(FoodBuffCondition.Missing);
            }
            var now = DateTime.UtcNow;
            bool warning = false;
            for (int i = 0; i < source.Party.Count; i++)
            {
                var member = source.Party[i];
                pending[i] = tracker.ResolveMemberAt(member.Item3, member.Item1, now, settings.PartyWarningMinutes);
                warning |= pending[i].IsWarning;
            }
            if (!settings.PartyPreview && !warning)
            {
                if (Visible) Hide();
                return;
            }
            if (rows.Length != count)
            {
                SetRosterSize(count);
                rows = new PartyRow[count];
            }
            var languageChanged = language != settings.DisplayLanguage;
            language = settings.DisplayLanguage;
            hasMissing = false;
            for (int i = 0; i < count; i++)
            {
                var name = sample ? (i == 0 ? "Player A" : "Player B") : source.Party[i].Item2;
                var display = pending[i];
                hasMissing |= display.Condition == FoodBuffCondition.Missing;
                ref var row = ref rows[i];
                if (!languageChanged && row.Text != null && row.Name == name &&
                    row.Display.Condition == display.Condition && row.Display.Seconds == display.Seconds) continue;
                row.Name = name;
                row.Display = display;
                row.Text = display.Condition == FoodBuffCondition.Unavailable ? "—" : display.Condition == FoodBuffCondition.Missing
                    ? Localization.Get(language, "OverlayMissing") : OverlayForm.FormatRemaining(display.Seconds);
                changed = true;
            }
            if (changed)
            {
                description.Clear();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) description.AppendLine();
                    description.Append(rows[i].Name).Append(' ').Append(rows[i].Text);
                }
                AccessibleDescription = description.ToString();
                Invalidate();
            }
            if (!Visible) Show();
        }
    }
}
