using System;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace CodeImp.DoomBuilder.Windows
{
    // Interface colors only: never change map or texture rendering preferences.
    public static class InterfaceTheme
    {
        private static MainForm main;
        private static Timer timer;
        private static bool dark;
        private static int uiThread;
        private static bool OnUIThread { get { return System.Threading.Thread.CurrentThread.ManagedThreadId == uiThread; } }
        public static bool Dark { get { return dark; } }
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        private static void ApplyCaption(Form form, bool enabled)
        {
            if (!OnUIThread || form.InvokeRequired || !form.IsHandleCreated) return;
            try
            {
                int value = enabled ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, 20, ref value, 4) != 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref value, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        internal static readonly Color Surface = Color.FromArgb(37, 37, 38);
        internal static readonly Color Text = Color.FromArgb(230, 230, 230);
        // Single palette for interface chrome, not map or content colors.
        internal static readonly Color Border = Color.FromArgb(90, 90, 94);
        internal static readonly Color Hover = Color.FromArgb(65, 65, 68);
        internal static readonly Color Raised = Color.FromArgb(48, 48, 50);
        internal static readonly Color Selected = Color.FromArgb(55, 55, 58);
        internal static readonly Color Pressed = Color.FromArgb(70, 70, 74);
        internal static readonly Color DisabledText = Color.FromArgb(150, 150, 150);
        internal static readonly Color CategoryText = Color.FromArgb(105, 175, 240);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        internal static extern int SetWindowTheme(IntPtr hwnd, string app, string id);
        private static readonly Dictionary<TabPage, bool> pageStyles = new Dictionary<TabPage, bool>();
        private static readonly HashSet<Control> nativeControls = new HashSet<Control>();
        private static void NativeTheme(Control c, bool enabled)
        {
            if (!OnUIThread || c.InvokeRequired || !c.IsHandleCreated) return;
            try { SetWindowTheme(c.Handle, enabled ? (c is VScrollBar && c.Parent is CodeImp.DoomBuilder.Controls.ButtonsNumericTextbox ? "" : "DarkMode_Explorer") : null, enabled && c is VScrollBar && c.Parent is CodeImp.DoomBuilder.Controls.ButtonsNumericTextbox ? "" : null); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        private static readonly Dictionary<DataGridView, Color[]> gridColors = new Dictionary<DataGridView, Color[]>();
        private static readonly Dictionary<Control, Color[]> originals = new Dictionary<Control, Color[]>();
        private static readonly Dictionary<Button, FlatStyle> flatStyles = new Dictionary<Button, FlatStyle>();
        private static readonly Dictionary<Button, Color[]> flatColors = new Dictionary<Button, Color[]>();
        private static readonly Dictionary<ComboBox, FlatStyle> comboStyles = new Dictionary<ComboBox, FlatStyle>();
        private static readonly Dictionary<ButtonBase, bool> buttonStyles = new Dictionary<ButtonBase, bool>();
        private static readonly Dictionary<ToolStrip, ToolStripRenderer> renderers = new Dictionary<ToolStrip, ToolStripRenderer>();
        internal static int Preference { get { return Math.Max(0, Math.Min(2, General.Settings.ReadSetting("interfacetheme", 0))); } }
        internal static void SetPreference(int value)
        {
            General.Settings.WriteSetting("interfacetheme", value);
            Refresh();
        }
        private static bool IsDark()
        {
            if (SystemInformation.HighContrast) return false;
            if (Preference != 0) return Preference == 2;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key != null && object.Equals(key.GetValue("AppsUseLightTheme", 1), 0);
            }
            catch { return false; }
        }
        internal static void Start(MainForm form)
        {
            main = form;
            uiThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            timer = new Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { Refresh(); };
            form.FormClosed += delegate { timer.Stop(); timer.Dispose(); foreach (DarkFrame frame in frames.Values) frame.Detach(); frames.Clear(); originals.Clear(); renderers.Clear(); buttonStyles.Clear(); flatStyles.Clear(); flatColors.Clear(); comboStyles.Clear(); main = null; };
            Refresh();
            timer.Start();
        }
        private static void Refresh()
        {
            if (!OnUIThread || main == null || main.IsDisposed || main.Disposing) return;
            bool next = IsDark();
            if (next == dark)
            {
                if (dark)
                {
                    // Forget disposed dynamic controls before discovering newly added ones.
                    foreach (Control control in new List<Control>(originals.Keys))
                        if (control.IsDisposed) originals.Remove(control);
                    foreach (ButtonBase button in new List<ButtonBase>(buttonStyles.Keys))
                        if (button.IsDisposed) buttonStyles.Remove(button);
                    foreach (Button push in new List<Button>(flatStyles.Keys))
                        if (push.IsDisposed) { flatStyles.Remove(push); flatColors.Remove(push); }
                    foreach (ComboBox combo in new List<ComboBox>(comboStyles.Keys))
                        if (combo.IsDisposed) comboStyles.Remove(combo);
                    foreach (ToolStrip strip in new List<ToolStrip>(renderers.Keys))
                        if (strip.IsDisposed) renderers.Remove(strip);
                    foreach (Control c in new List<Control>(frames.Keys))
                        if (c.IsDisposed) { frames[c].Detach(); frames.Remove(c); }
                    foreach (DataGridView grid in new List<DataGridView>(gridColors.Keys)) if (grid.IsDisposed) gridColors.Remove(grid);
                    nativeControls.RemoveWhere(delegate(Control c) { return c.IsDisposed; });
                    foreach (TabPage page in new List<TabPage>(pageStyles.Keys)) if (page.IsDisposed) pageStyles.Remove(page);
                    ApplyWindows();
                }
                return;
            }
            dark = next;
            foreach (Form form in Application.OpenForms) ApplyCaption(form, dark);
            if (dark) ApplyWindows();
            else
            {
                foreach (KeyValuePair<DataGridView, Color[]> pair in gridColors)
                    if (!pair.Key.IsDisposed) { pair.Key.BackgroundColor = pair.Value[0]; pair.Key.DefaultCellStyle.BackColor = pair.Value[1]; pair.Key.DefaultCellStyle.ForeColor = pair.Value[2]; pair.Key.GridColor = pair.Value[3]; }
                gridColors.Clear();
                foreach (var editor in new List<CodeImp.DoomBuilder.Controls.ScriptEditorControl>(themedEditors)) if (!editor.IsDisposed) editor.RefreshThemeStyle();
                themedEditors.Clear();
                foreach (KeyValuePair<Control, Color[]> pair in originals)
                    if (!pair.Key.IsDisposed) { pair.Key.BackColor = pair.Value[0]; pair.Key.ForeColor = pair.Value[1]; if (pair.Key is ThemeTabControl) ((ThemeTabControl)pair.Key).DrawMode = TabDrawMode.Normal; }
                foreach (KeyValuePair<Button, FlatStyle> pair in flatStyles)
                    if (!pair.Key.IsDisposed) { pair.Key.FlatStyle = pair.Value; pair.Key.FlatAppearance.BorderColor = flatColors[pair.Key][0]; pair.Key.FlatAppearance.MouseOverBackColor = flatColors[pair.Key][1]; pair.Key.FlatAppearance.MouseDownBackColor = flatColors[pair.Key][2]; }
                foreach (KeyValuePair<ComboBox, FlatStyle> pair in comboStyles)
                    if (!pair.Key.IsDisposed) pair.Key.FlatStyle = pair.Value;
                foreach (KeyValuePair<ButtonBase, bool> pair in buttonStyles)
                    if (!pair.Key.IsDisposed) pair.Key.UseVisualStyleBackColor = pair.Value;
                foreach (KeyValuePair<ToolStrip, ToolStripRenderer> pair in renderers)
                    if (!pair.Key.IsDisposed) { pair.Key.Renderer = pair.Value; pair.Key.Invalidate(true); }
                foreach (KeyValuePair<TabPage, bool> pair in pageStyles) if (!pair.Key.IsDisposed) pair.Key.UseVisualStyleBackColor = pair.Value;
                foreach (Control c in nativeControls) if (!c.IsDisposed)
                {
                    NativeTheme(c, false);
                    CodeImp.DoomBuilder.Controls.ResourceListView resources = c as CodeImp.DoomBuilder.Controls.ResourceListView;
                    if (resources != null) resources.RefreshThemeColors();
                }
                foreach (DarkFrame frame in frames.Values) frame.Detach();
                frames.Clear();
                pageStyles.Clear(); nativeControls.Clear();
                originals.Clear(); renderers.Clear(); buttonStyles.Clear(); flatStyles.Clear(); flatColors.Clear(); comboStyles.Clear();
            }
            main.PerformLayout();
            main.Invalidate(true);
            main.Update();
        }
        private static void ApplyWindows()
        {
            // Modal dialogs run their own message loop, so the theme timer also
            // discovers dialogs and plugin windows while the main form is disabled.
            List<Form> forms = new List<Form>();
            foreach (Form form in Application.OpenForms) forms.Add(form);
            if (!forms.Contains(main)) forms.Add(main);
            foreach (Form form in forms) ApplyWindow(form);
        }
        public static void ApplyWindow(Form form)
        {
            if (!OnUIThread || !dark || form.IsDisposed || form.Disposing || form.InvokeRequired) return;
            ApplyCaption(form, true);
            Apply(form);
        }
        // Repaint the existing non-client frame without changing its style or size.
        private static readonly Dictionary<Control, DarkFrame> frames = new Dictionary<Control, DarkFrame>();
        internal static void RefreshViewportFrame(Control c)
        {
            DarkFrame frame;
            if (Dark && frames.TryGetValue(c, out frame)) frame.PaintFrame();
        }
        private static void ApplyFrame(Control c)
        {
            if (!(c is ComboBox || (c is VScrollBar && c.Parent is CodeImp.DoomBuilder.Controls.ButtonsNumericTextbox) || c is TextBoxBase || c is TreeView || c is ListView || c is ListBox ||
                  c is CodeImp.DoomBuilder.Controls.RenderTargetControl)) return;
            if (!frames.ContainsKey(c)) frames.Add(c, new DarkFrame(c));
        }
        private sealed class DarkFrame : NativeWindow
        {
            private readonly Control control;
            [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hwnd);
            [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
            [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
            [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
            [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
            [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
            [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
            internal DarkFrame(Control c)
            {
                control = c;
                c.HandleCreated += Created;
                c.HandleDestroyed += Destroyed;
                if (c.IsHandleCreated) Created(c, EventArgs.Empty);
            }
            private void Created(object sender, EventArgs e)
            {
                AssignHandle(control.Handle);
                RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x401);
            }
            private void Destroyed(object sender, EventArgs e) { if (Handle != IntPtr.Zero) ReleaseHandle(); }
            internal void Detach()
            {
                control.HandleCreated -= Created;
                control.HandleDestroyed -= Destroyed;
                IntPtr hwnd = Handle;
                if (hwnd != IntPtr.Zero)
                {
                    ReleaseHandle();
                    RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, 0x401);
                }
            }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                // The floating docker can expose the viewport without a non-client paint.
                if (m.Msg == 0x0F || m.Msg == 0x200 || m.Msg == 0x2A3 || m.Msg == 0x201 || m.Msg == 0x202 || m.Msg == 0x0A || m.Msg == 0x47) PaintArrows();
                bool viewport = control is CodeImp.DoomBuilder.Controls.RenderTargetControl;
                if (!Dark || Handle == IntPtr.Zero ||
                    (m.Msg != 0x85 && m.Msg != 0x86 &&
                     !(viewport && (m.Msg == 0x0F || m.Msg == 0x47)))) return;
                PaintFrame();
            }
            private void PaintArrows()
            {
                if (!Dark || Handle == IntPtr.Zero) return;
                bool combo = control is ComboBox;
                bool spin = control is VScrollBar && control.Parent is CodeImp.DoomBuilder.Controls.ButtonsNumericTextbox;
                if (!combo && !spin) return;
                using (Graphics g = Graphics.FromHwnd(Handle))
                {
                    Rectangle r = control.ClientRectangle;
                    if (combo)
                    {
                        int w = Math.Min(r.Width, SystemInformation.VerticalScrollBarWidth);
                        using (Pen border = new Pen(Border)) g.DrawRectangle(border, 0, 0, r.Width - 1, r.Height - 1);
                        DrawArrow(g, new Rectangle(control.RightToLeft == RightToLeft.Yes ? 1 : r.Width - w - 1, 1, w, r.Height - 2), false);
                    }
                    else
                    {
                        int h = r.Height / 2;
                        DrawArrow(g, new Rectangle(0, 0, r.Width, h), true);
                        DrawArrow(g, new Rectangle(0, h, r.Width, r.Height - h), false);
                    }
                }
            }
            private void DrawArrow(Graphics g, Rectangle r, bool up)
            {
                if (r.Width < 4 || r.Height < 4) return;
                Point mouse = control.PointToClient(Control.MousePosition);
                Color bg = control.Enabled && r.Contains(mouse) ? Hover : Raised;
                using (Brush b = new SolidBrush(bg)) g.FillRectangle(b, r);
                using (Pen p = new Pen(Border)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                int x = r.X + r.Width / 2, y = r.Y + r.Height / 2;
                int a = Math.Max(2, Math.Min(r.Width, r.Height) / 4);
                using (Brush b = new SolidBrush(control.Enabled ? Text : DisabledText))
                    g.FillPolygon(b, new Point[] { new Point(x-a, y+(up ? a/2 : -a/2)), new Point(x+a, y+(up ? a/2 : -a/2)), new Point(x, y+(up ? -a/2 : a/2)) });
            }
            internal void PaintFrame()
            {
                if (!Dark || Handle == IntPtr.Zero || control is ComboBox || control is VScrollBar) return;
                RECT window, client;
                Point origin = Point.Empty;
                if (!GetWindowRect(Handle, out window) || !GetClientRect(Handle, out client) ||
                    !ClientToScreen(Handle, ref origin)) return;
                int width = window.Right - window.Left, height = window.Bottom - window.Top;
                int edge = Math.Min(origin.X - window.Left, origin.Y - window.Top);
                if (edge <= 0 || width <= edge * 2 || height <= edge * 2) return;
                IntPtr dc = GetWindowDC(Handle);
                if (dc == IntPtr.Zero) return;
                try
                {
                    using (Graphics g = Graphics.FromHdc(dc))
                    using (Brush b = new SolidBrush(Border))
                    {
                        g.FillRectangle(b, 0, 0, width, edge);
                        g.FillRectangle(b, 0, height - edge, width, edge);
                        g.FillRectangle(b, 0, edge, edge, height - edge * 2);
                        g.FillRectangle(b, width - edge, edge, edge, height - edge * 2);
                    }
                }
                finally { ReleaseDC(Handle, dc); }
            }
        }
        private static readonly HashSet<Control> observed = new HashSet<Control>();
        private static void Observe(Control c)
        {
            if (!observed.Add(c)) return;
            c.ControlAdded += ChildAdded;
            c.HandleCreated += ControlHandleCreated;
            c.Disposed += ControlDisposed;
        }
        private static void ChildAdded(object sender, ControlEventArgs e)
        {
            if (OnUIThread && Dark) Apply(e.Control);
        }
        private static void ControlHandleCreated(object sender, EventArgs e)
        {
            if (!OnUIThread) return;
            Control c = (Control)sender;
            nativeControls.Remove(c);
            if (Dark)
            {
                Form form = c as Form;
                if (form != null) ApplyCaption(form, true);
                Apply(c);
            }
        }
        private static void ControlDisposed(object sender, EventArgs e)
        {
            Control c = (Control)sender;
            c.ControlAdded -= ChildAdded;
            c.HandleCreated -= ControlHandleCreated;
            c.Disposed -= ControlDisposed;
            observed.Remove(c);
        }
        private static readonly HashSet<CodeImp.DoomBuilder.Controls.ScriptEditorControl> themedEditors = new HashSet<CodeImp.DoomBuilder.Controls.ScriptEditorControl>();
        private static Color OriginalColor(Control c, string property, Color value)
        {
            // Inherited colors must remain inherited when returning to light mode.
            var descriptor = System.ComponentModel.TypeDescriptor.GetProperties(c)[property];
            return descriptor != null && !descriptor.ShouldSerializeValue(c) ? Color.Empty : value;
        }
        private static void Apply(Control c)
        {
            if (!OnUIThread || c.IsDisposed || c.Disposing || c.InvokeRequired) return;
            var editor = c as CodeImp.DoomBuilder.Controls.ScriptEditorControl;
            if (editor != null)
            {
                if (editor.IsHandleCreated && themedEditors.Add(editor))
                {
                    editor.Disposed += delegate { themedEditors.Remove(editor); };
                    editor.RefreshThemeStyle();
                }
                return;
            }
            ApplyFrame(c);
            DataGridView grid = c as DataGridView;
            if (grid != null && !gridColors.ContainsKey(grid))
            {
                gridColors.Add(grid, new Color[] { grid.BackgroundColor, grid.DefaultCellStyle.BackColor, grid.DefaultCellStyle.ForeColor, grid.GridColor });
                grid.BackgroundColor = Surface;
                grid.DefaultCellStyle.BackColor = Surface;
                grid.DefaultCellStyle.ForeColor = Text;
                grid.GridColor = Border;
            }
            // Leave custom drawing surfaces and color-coded information panels alone.
            if (c is CodeImp.DoomBuilder.Controls.RenderTargetControl ||
                c is CodeImp.DoomBuilder.Controls.PixelPreviewPanel ||
                c is CodeImp.DoomBuilder.Controls.ScriptEditorControl) return;
            if ((c.Parent is CodeImp.DoomBuilder.Controls.ColorControlSector || c.Parent is CodeImp.DoomBuilder.Controls.ColorControl) && c is Panel) return;
            Observe(c);
            if (c is ScrollBar || c is TrackBar || c is ComboBox || c is TreeView || c is ListView || c is ListBox || c is NumericUpDown || c is ProgressBar || (c.Parent is NumericUpDown))
            {
                if (c.IsHandleCreated && nativeControls.Add(c)) NativeTheme(c, true);
                if (c is VScrollBar && c.Parent is CodeImp.DoomBuilder.Controls.ButtonsNumericTextbox) c.Invalidate();
            }
            TabPage page = c as TabPage;
            if (page != null && !pageStyles.ContainsKey(page))
            {
                pageStyles.Add(page, page.UseVisualStyleBackColor);
                page.UseVisualStyleBackColor = false;
            }
            if (c is Form || c is Panel || c is ToolStrip || c is SplitContainer || c is Label || c is CodeImp.DoomBuilder.Controls.DockersControl || c is TabControl || c is TabPage || c is ListView || c is ComboBox || c is GroupBox ||
                c is UserControl || c is ButtonBase || c is TextBoxBase ||
                c is TreeView || c is ListBox || c is NumericUpDown || c is TrackBar || c is ProgressBar || (c.Parent is NumericUpDown))
            {
                if (!originals.ContainsKey(c))
                {
                    originals.Add(c, new Color[] { OriginalColor(c, "BackColor", c.BackColor), OriginalColor(c, "ForeColor", c.ForeColor) });
                    ButtonBase button = c as ButtonBase;
                    if (button != null) buttonStyles[button] = button.UseVisualStyleBackColor;
                    if (c.BackColor.IsSystemColor || c.BackColor == Color.White || c is Form || c is TabPage)
                        c.BackColor = Surface;
                    if (c.ForeColor.IsSystemColor || c.ForeColor == Color.Black)
                        c.ForeColor = Text;
                    if (button != null && button.BackColor == Surface) button.UseVisualStyleBackColor = false;
                    Button push = c as Button;
                    if (push != null && push.BackColor == Surface)
                    {
                        flatStyles[push] = push.FlatStyle;
                        flatColors[push] = new Color[] { push.FlatAppearance.BorderColor, push.FlatAppearance.MouseOverBackColor, push.FlatAppearance.MouseDownBackColor };
                        push.FlatStyle = FlatStyle.Flat;
                        push.FlatAppearance.BorderColor = Border;
                        push.FlatAppearance.MouseOverBackColor = Hover;
                        push.FlatAppearance.MouseDownBackColor = Pressed;
                    }
                    ThemeTabControl tabs = c as ThemeTabControl;
                    if (tabs != null) tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                    ComboBox dropdown = c as ComboBox;
                    if (dropdown != null)
                    {
                        comboStyles[dropdown] = dropdown.FlatStyle;
                        dropdown.FlatStyle = FlatStyle.Flat;
                        dropdown.BackColor = Surface;
                        dropdown.ForeColor = Text;
                    }
                }
            }
            ToolStrip strip = c as ToolStrip;
            if (strip != null)
            {
                if (!renderers.ContainsKey(strip))
                {
                    renderers[strip] = strip.Renderer;
                    strip.Renderer = new DarkRenderer();
                }
                foreach (ToolStripItem item in strip.Items)
                {
                    ToolStripComboBox combo = item as ToolStripComboBox;
                    if (combo != null) Apply(combo.ComboBox);
                }
            }
            CodeImp.DoomBuilder.Controls.ResourceListView resources = c as CodeImp.DoomBuilder.Controls.ResourceListView;
            if (resources != null) resources.RefreshThemeColors();
            foreach (Control child in new List<Control>(GetChildren(c))) Apply(child);
        }
        // Message box that follows the interface theme. Light mode keeps the standard Windows message box.
        public static DialogResult Message(IWin32Window owner, string message, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultbutton)
        {
            if (!Dark || !OnUIThread) return MessageBox.Show(owner, message, caption, buttons, icon, defaultbutton);
            string[] captions; DialogResult[] results;
            switch (buttons)
            {
                case MessageBoxButtons.OKCancel: captions = new[] { "OK", "Cancel" }; results = new[] { DialogResult.OK, DialogResult.Cancel }; break;
                case MessageBoxButtons.YesNo: captions = new[] { "Yes", "No" }; results = new[] { DialogResult.Yes, DialogResult.No }; break;
                case MessageBoxButtons.YesNoCancel: captions = new[] { "Yes", "No", "Cancel" }; results = new[] { DialogResult.Yes, DialogResult.No, DialogResult.Cancel }; break;
                case MessageBoxButtons.RetryCancel: captions = new[] { "Retry", "Cancel" }; results = new[] { DialogResult.Retry, DialogResult.Cancel }; break;
                case MessageBoxButtons.AbortRetryIgnore: captions = new[] { "Abort", "Retry", "Ignore" }; results = new[] { DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore }; break;
                default: captions = new[] { "OK" }; results = new[] { DialogResult.OK }; break;
            }
            Icon symbol = null;
            switch (icon)
            {
                case MessageBoxIcon.Error: symbol = SystemIcons.Error; break;
                case MessageBoxIcon.Warning: symbol = SystemIcons.Warning; break;
                case MessageBoxIcon.Information: symbol = SystemIcons.Information; break;
                case MessageBoxIcon.Question: symbol = SystemIcons.Question; break;
            }
            using (Form dialog = new Form())
            {
                dialog.Text = caption;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.ShowInTaskbar = false;
                dialog.MaximizeBox = false; dialog.MinimizeBox = false;
                dialog.AutoScaleMode = AutoScaleMode.Font;
                int textleft = symbol != null ? 64 : 20;
                Label label = new Label();
                label.AutoSize = false;
                label.Text = message;
                label.Location = new Point(textleft, 20);
                label.MaximumSize = new Size(420, 0);
                Size measured = TextRenderer.MeasureText(message, dialog.Font, new Size(420, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                label.Size = new Size(420, Math.Max(measured.Height + 4, 32));
                label.UseMnemonic = false;
                dialog.Controls.Add(label);
                if (symbol != null)
                {
                    PictureBox picture = new PictureBox();
                    picture.Image = symbol.ToBitmap();
                    picture.SizeMode = PictureBoxSizeMode.AutoSize;
                    picture.Location = new Point(20, 20);
                    dialog.Controls.Add(picture);
                }
                int buttonsTop = Math.Max(label.Bottom, symbol != null ? 20 + 32 : 0) + 24;
                int width = textleft + 420 + 20;
                dialog.ClientSize = new Size(width, buttonsTop + 27 + 16);
                int defaultindex = defaultbutton == MessageBoxDefaultButton.Button2 ? 1 : defaultbutton == MessageBoxDefaultButton.Button3 ? 2 : 0;
                if (defaultindex >= captions.Length) defaultindex = 0;
                for (int i = 0; i < captions.Length; i++)
                {
                    Button button = new Button(); button.Text = captions[i]; button.DialogResult = results[i];
                    button.SetBounds(width - 16 - (captions.Length - i) * 90 + 6, buttonsTop, 84, 27);
                    dialog.Controls.Add(button);
                    if (i == defaultindex) { dialog.AcceptButton = button; dialog.ActiveControl = button; }
                    if (results[i] == DialogResult.Cancel || (captions.Length == 1)) dialog.CancelButton = button;
                }
                // Like the standard message box, a Yes/No box cannot be dismissed with the window's close button.
                if (buttons == MessageBoxButtons.YesNo || buttons == MessageBoxButtons.AbortRetryIgnore) dialog.ControlBox = false;
                ApplyWindow(dialog);
                return dialog.ShowDialog(owner);
            }
        }
        internal static DialogResult ConfirmSave(IWin32Window owner, string message, string caption)
        {
            if (!Dark) return MessageBox.Show(owner, message, caption, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            using (Form dialog = new Form())
            {
                dialog.Text = caption;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.ShowInTaskbar = false;
                dialog.MaximizeBox = false; dialog.MinimizeBox = false;
                dialog.AutoScaleMode = AutoScaleMode.Font;
                dialog.ClientSize = new Size(460, 140);
                Label label = new Label();
                label.Text = message; label.SetBounds(16, 16, 428, 72);
                dialog.Controls.Add(label);
                string[] captions = { "Yes", "No", "Cancel" };
                DialogResult[] results = { DialogResult.Yes, DialogResult.No, DialogResult.Cancel };
                for (int i = 0; i < captions.Length; i++)
                {
                    Button button = new Button(); button.Text = captions[i]; button.DialogResult = results[i];
                    button.SetBounds(176 + i * 90, 100, 84, 27); dialog.Controls.Add(button);
                    if (i == 0) dialog.AcceptButton = button;
                    if (i == 2) dialog.CancelButton = button;
                }
                ApplyWindow(dialog);
                DialogResult result = dialog.ShowDialog(owner);
                return result == DialogResult.Yes || result == DialogResult.No ? result : DialogResult.Cancel;
            }
        }
        private static IEnumerable<Control> GetChildren(Control c)
        {
            foreach (Control child in c.Controls) yield return child;
        }
        private sealed class DarkRenderer : ToolStripProfessionalRenderer
        {
            internal DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is StatusStrip)
                {
                    using (Pen p = new Pen(Border)) e.Graphics.DrawLine(p, 0, 0, e.ToolStrip.Width - 1, 0);
                    return;
                }
                base.OnRenderToolStripBorder(e);
            }
            protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
            {
                if ((e.Item.Name == "buttongrid" || e.Item.Name == "itemgridsetup") && e.Image != null)
                {
                    using (Bitmap icon = new Bitmap(e.Image.Width, e.Image.Height))
                    {
                        using (Graphics g = Graphics.FromImage(icon)) g.DrawImageUnscaled(e.Image, 0, 0);
                        for (int y = 0; y < icon.Height; y++)
                            for (int x = 0; x < icon.Width; x++)
                            {
                                Color p = icon.GetPixel(x, y);
                                if (p.A != 0) icon.SetPixel(x, y, Color.FromArgb(p.A, Text));
                            }
                        base.OnRenderItemImage(new ToolStripItemImageRenderEventArgs(e.Graphics, e.Item, icon, e.ImageRectangle));
                    }
                    return;
                }
                base.OnRenderItemImage(e);
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Text : DisabledText;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Text; base.OnRenderArrow(e);
            }
        }
        private sealed class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripGradientBegin { get { return Surface; } }
            public override Color ToolStripGradientMiddle { get { return Surface; } }
            public override Color ToolStripGradientEnd { get { return Surface; } }
            public override Color MenuStripGradientBegin { get { return Surface; } }
            public override Color MenuStripGradientEnd { get { return Surface; } }
            public override Color StatusStripGradientBegin { get { return Surface; } }
            public override Color StatusStripGradientEnd { get { return Surface; } }
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color MenuItemPressedGradientBegin { get { return Hover; } }
            public override Color MenuItemPressedGradientMiddle { get { return Hover; } }
            public override Color MenuItemPressedGradientEnd { get { return Hover; } }
            public override Color ButtonSelectedGradientBegin { get { return Hover; } }
            public override Color ButtonSelectedGradientMiddle { get { return Hover; } }
            public override Color ButtonSelectedGradientEnd { get { return Hover; } }
            public override Color ButtonCheckedGradientBegin { get { return Hover; } }
            public override Color ButtonCheckedGradientMiddle { get { return Hover; } }
            public override Color ButtonCheckedGradientEnd { get { return Hover; } }
            public override Color MenuBorder { get { return Hover; } }
            public override Color ToolStripBorder { get { return Hover; } }
            public override Color SeparatorDark { get { return Hover; } }
            public override Color SeparatorLight { get { return Surface; } }
        }
    }
    public class ThemeActionList : ListView
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Header { public IntPtr hwnd; public UIntPtr id; public int code; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Draw
        {
            public Header header; public uint stage; public IntPtr dc;
            public int left, top, right, bottom;
            public UIntPtr item; public uint state; public IntPtr param;

        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct GroupInfo
        {
            public uint size, mask;
            public IntPtr header; public int headerLength;
            public IntPtr footer; public int footerLength, groupId;
            public uint stateMask, state, align;
            public IntPtr subtitle; public uint subtitleLength;
            public IntPtr task; public uint taskLength;
            public IntPtr descriptionTop; public uint descriptionTopLength;
            public IntPtr descriptionBottom; public uint descriptionBottomLength;
            public int titleImage, extendedImage, firstItem; public uint itemCount;
            public IntPtr subsetTitle; public uint subsetTitleLength;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref GroupInfo info);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        private struct GroupRect { public int left, top, right, bottom; }
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out GroupRect rect);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref GroupRect rect);
        private void PaintGroupHeaders(Graphics g)
        {
            if (!ShowGroups || Groups.Count == 0) return;
            // Native group order can differ from the managed collection (including
            // hidden/empty groups). Read the ID and caption from the same native group.
            int count = SendMessage(Handle, 0x1098, IntPtr.Zero, IntPtr.Zero).ToInt32(); // LVM_GETGROUPCOUNT
            IntPtr buffer = Marshal.AllocHGlobal(1024 * 2);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    GroupInfo info = new GroupInfo();
                    info.size = (uint)Marshal.SizeOf(typeof(GroupInfo));
                    info.mask = 0x11; // LVGF_GROUPID | LVGF_HEADER
                    info.header = buffer;
                    info.headerLength = 1024;
                    Marshal.WriteInt16(buffer, 0);
                    if (SendMessage(Handle, 0x1099, new IntPtr(i), ref info) == IntPtr.Zero) continue;
                    string caption = Marshal.PtrToStringUni(buffer);
                    if (string.IsNullOrEmpty(caption)) continue;
                    GroupRect rect = new GroupRect { top = 1 }; // LVGGR_HEADER
                    if (SendMessage(Handle, 0x1062, new IntPtr(info.groupId), ref rect) == IntPtr.Zero) continue;
                    Rectangle r = Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom);
                    if (r.Width <= 0 || r.Height <= 0 || !r.IntersectsWith(ClientRectangle)) continue;
                    using (Brush b = new SolidBrush(BackColor)) g.FillRectangle(b, r);
                    r.X += 8; r.Width = Math.Max(0, r.Width - 8);
                    TextRenderer.DrawText(g, caption, Font, r, InterfaceTheme.CategoryText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (InterfaceTheme.Dark && m.Msg == 0x000F && IsHandleCreated && !IsDisposed)
            {
                using (Graphics g = Graphics.FromHwnd(Handle)) PaintGroupHeaders(g);
            }
            if (!InterfaceTheme.Dark || (m.Msg != 0x204E && m.Msg != 0x4E) || m.LParam == IntPtr.Zero) return;
            Header header = (Header)Marshal.PtrToStructure(m.LParam, typeof(Header));
            if (header.code != -12) return;
            bool column = header.hwnd == SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
            if (!column && header.hwnd != Handle) return;
            Draw draw = (Draw)Marshal.PtrToStructure(m.LParam, typeof(Draw));
            if (draw.stage == 1)
            {
                if (column)
                {
                    using (Graphics g = Graphics.FromHdc(draw.dc))
                    using (Brush b = new SolidBrush(InterfaceTheme.Raised))
                        g.FillRectangle(b, Rectangle.FromLTRB(draw.left, draw.top, draw.right, draw.bottom));
                }
                m.Result = new IntPtr(m.Result.ToInt64() | 0x20L | (column ? 0x10L : 0L)); return;
            }
            if (column && draw.stage == 2) // CDDS_POSTPAINT
            {
                // The native header paints its unused trailing area after the
                // individual columns. Recolor only that area, not the captions.
                GroupRect client;
                if (GetClientRect(header.hwnd, out client))
                {
                    int right = 0;
                    for (int i = 0; i < Columns.Count; i++)
                    {
                        GroupRect itemRect = new GroupRect();
                        if (SendMessage(header.hwnd, 0x1207, new IntPtr(i), ref itemRect) != IntPtr.Zero)
                            right = Math.Max(right, itemRect.right); // HDM_GETITEMRECT
                    }
                    if (right < client.right)
                        using (Graphics g = Graphics.FromHdc(draw.dc))
                        using (Brush b = new SolidBrush(InterfaceTheme.Raised))
                            g.FillRectangle(b, Rectangle.FromLTRB(right, client.top, client.right, client.bottom));
                }
                return;
            }
            if (draw.stage != 0x10001) return;
            Rectangle r = Rectangle.FromLTRB(draw.left, draw.top, draw.right, draw.bottom);
            if (r.Width <= 0 || r.Height <= 0) return;
            string caption = null;
            if (column)
            {
                ulong index = draw.item.ToUInt64();
                if (index < (ulong)Columns.Count) caption = Columns[(int)index].Text;
            }
            if (caption == null) return;
            using (Graphics g = Graphics.FromHdc(draw.dc))
            using (Brush b = new SolidBrush(column ? InterfaceTheme.Raised : InterfaceTheme.Surface))
            {
                g.FillRectangle(b, r);
                if (column) using (Pen p = new Pen(InterfaceTheme.Border)) g.DrawRectangle(p, r.X, r.Y, r.Width-1, r.Height-1);
                r.X += 6; r.Width = Math.Max(0, r.Width - 6);
                TextRenderer.DrawText(g, caption, Font, r, column ? InterfaceTheme.Text : InterfaceTheme.CategoryText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
            m.Result = new IntPtr(4); // CDRF_SKIPDEFAULT
        }
    }

    public class ThemeTabControl : TabControl
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!InterfaceTheme.Dark || m.Msg != 0x0F || !IsHandleCreated || IsDisposed) return;
            // Native tab painting owns the strip and page surround, not DrawItem.
            using (Graphics g = Graphics.FromHwnd(Handle))
            using (Region chrome = new Region(ClientRectangle))
            using (Brush brush = new SolidBrush(InterfaceTheme.Surface))
            using (Pen pen = new Pen(InterfaceTheme.Border))
            {
                Rectangle page = SelectedTab != null ? SelectedTab.Bounds : DisplayRectangle;
                chrome.Exclude(page);
                for (int i = 0; i < TabCount; i++) chrome.Exclude(GetTabRect(i));
                g.SetClip(chrome, System.Drawing.Drawing2D.CombineMode.Intersect);
                g.FillRectangle(brush, ClientRectangle);
                page.Inflate(1, 1);
                if (page.Width > 0 && page.Height > 0) g.DrawRectangle(pen, page);
                g.ResetClip();
                for (int i = 0; i < TabCount; i++)
                    OnDrawItem(new DrawItemEventArgs(g, Font, GetTabRect(i), i, i == SelectedIndex ? DrawItemState.Selected : DrawItemState.Default));
            }
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (!InterfaceTheme.Dark) { base.OnDrawItem(e); return; }
            Rectangle r = GetTabRect(e.Index);
            using (Brush b = new SolidBrush(e.Index == SelectedIndex ? InterfaceTheme.Selected : InterfaceTheme.Surface)) e.Graphics.FillRectangle(b, r);
            using (Pen pen = new Pen(InterfaceTheme.Border))
                if (r.Width > 1 && r.Height > 1) e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, Font, r, InterfaceTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
    // Native GroupBox painting ignores ForeColor with some Windows themes.
    public class ThemeGroupBox : GroupBox
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!InterfaceTheme.Dark) { base.OnPaint(e); return; }
            Color ink = Enabled ? InterfaceTheme.Text : InterfaceTheme.DisabledText;
            Size caption = TextRenderer.MeasureText(Text, Font);
            int top = Font.Height / 2;
            Rectangle frame = new Rectangle(0, top, Math.Max(0, Width - 1), Math.Max(0, Height - top - 1));
            using (Pen pen = new Pen(InterfaceTheme.Border)) e.Graphics.DrawRectangle(pen, frame);
            if (Text.Length != 0)
            {
                int x = RightToLeft == RightToLeft.Yes ? Math.Max(0, Width - caption.Width - 8) : 8;
                Rectangle label = new Rectangle(x, 0, Math.Min(caption.Width, Math.Max(0, Width - x)), Font.Height + 2);
                using (Brush brush = new SolidBrush(BackColor)) e.Graphics.FillRectangle(brush, label);
                TextRenderer.DrawText(e.Graphics, Text, Font, label, ink, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            }
        }
    }

    // Drop-in replacement for MessageBox.Show that follows the dark interface theme.
    public static class ThemedMessageBox
    {
        public static DialogResult Show(string text) { return Show(null, text, "", MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1); }
        public static DialogResult Show(IWin32Window owner, string text) { return Show(owner, text, "", MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1); }
        public static DialogResult Show(string text, string caption) { return Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1); }
        public static DialogResult Show(IWin32Window owner, string text, string caption) { return Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1); }
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) { return Show(null, text, caption, buttons, icon, MessageBoxDefaultButton.Button1); }
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) { return Show(owner, text, caption, buttons, icon, MessageBoxDefaultButton.Button1); }
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultbutton)
        {
            return InterfaceTheme.Message(owner, text, caption, buttons, icon, defaultbutton);
        }
    }

}
