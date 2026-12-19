// 2D authoring tools for the Doom 64 Enhanced format.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Windows;

namespace CodeImp.DoomBuilder.BuilderModes
{
    internal sealed class EnhancedSurfaceTools : IDisposable
    {
        private readonly bool sectors;
        private readonly Action refresh;
        private readonly List<ToolStripButton> buttons = new List<ToolStripButton>();

        internal EnhancedSurfaceTools(bool sectors, Action refresh)
        {
            this.sectors = sectors; this.refresh = refresh;
            if(sectors)
            {
                Add("Create False Surface", "FalseSurface", delegate { Create(EnhancedKind.Floor); });
                Add("Create Floating Sector", "FloatingSector", delegate { Create(EnhancedKind.Volume); });
            }
            else Add("Create Wall Surface", "WallSurface", delegate { Create(EnhancedKind.Wall); });
            Add("Surface Links...", null, Manage);
        }

        private void Add(string title, string icon, Action click)
        {
            ToolStripButton button = new ToolStripButton(title);
            button.ToolTipText = title + " (selected " + (sectors ? "sectors" : "linedefs") + ")";
            if(icon != null)
            {
                using(Stream stream = typeof(EnhancedSurfaceTools).Assembly.GetManifestResourceStream(
                    "CodeImp.DoomBuilder.BuilderModes.Resources." + icon + ".png"))
                    if(stream != null) using(Image image = Image.FromStream(stream)) button.Image = new Bitmap(image);
            }
            button.DisplayStyle = button.Image == null ? ToolStripItemDisplayStyle.Text : ToolStripItemDisplayStyle.Image;
            button.Click += delegate { Run(click); };
            buttons.Add(button);
            General.Interface.AddButton(button);
        }

        private void Run(Action action)
        {
            try { action(); }
            catch(InvalidOperationException ex)
            {
                MessageBox.Show(General.Interface, ex.Message, "Doom 64 Enhanced", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public void Dispose()
        {
            foreach(ToolStripButton button in buttons)
            {
                General.Interface.RemoveButton(button);
                if(button.Image != null) button.Image.Dispose();
                button.Dispose();
            }
            buttons.Clear();
        }

        private static Vector2D Position(MapElement element)
        {
            Sector sector = element as Sector;
            if(sector == null) return ((Linedef)element).GetCenterPoint();
            if(sector.Labels.Count > 0) return sector.Labels[0].position;
            RectangleF box = sector.BBox;
            return new Vector2D(box.Left + box.Width * 0.5f, box.Top + box.Height * 0.5f);
        }

        internal static void DrawLinks(IRenderer2D renderer, MapElement highlighted)
        {
            if(!EnhancedSurfaceEditor.Active || highlighted == null || highlighted.IsDisposed) return;
            foreach(EnhancedLink link in EnhancedSurfaceEditor.GetLinks(highlighted))
                renderer.RenderArrow(new Line3D(Position(link.Receptor), Position(link.Donor)),
                    new PixelColor(255, 0, 210, 255));
        }

        private static Form Dialog(string title)
        {
            return new Form {
                Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
                AutoScaleMode = AutoScaleMode.Font, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
        }

        private static FlowLayoutPanel Content(Form form)
        {
            FlowLayoutPanel panel = new FlowLayoutPanel {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Padding = new Padding(12), Location = Point.Empty
            };
            form.Controls.Add(panel);
            form.Shown += delegate { InterfaceTheme.ApplyWindow(form); };
            return panel;
        }

        private static void Buttons(Form form, FlowLayoutPanel content, string accept, string cancel)
        {
            FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            Button ok = new Button { Text = accept, AutoSize = true, DialogResult = DialogResult.OK };
            Button close = new Button { Text = cancel, AutoSize = true, DialogResult = DialogResult.Cancel };
            row.Controls.Add(ok); row.Controls.Add(close); content.Controls.Add(row);
            form.AcceptButton = ok; form.CancelButton = close;
            form.ClientSize = content.GetPreferredSize(Size.Empty);
        }

        private static NumericUpDown HeightInput(FlowLayoutPanel panel, string name, int low, int high, int initial)
        {
            panel.Controls.Add(new Label { Text = name, AutoSize = true });
            NumericUpDown number = new NumericUpDown {
                Minimum = low, Maximum = high, Value = Math.Min(high, Math.Max(low, initial)), Width = 110
            };
            panel.Controls.Add(number);
            return number;
        }

        private void Create(EnhancedKind kind)
        {
            ICollection<Sector> selectedSectors = sectors ? General.Map.Map.GetSelectedSectors(true) : null;
            ICollection<Linedef> selectedLines = sectors ? null : General.Map.Map.GetSelectedLinedefs(true);
            int min, max;
            if(sectors) EnhancedSurfaceEditor.SectorHeightRange(selectedSectors, kind == EnhancedKind.Volume, out min, out max);
            else EnhancedSurfaceEditor.WallHeightRange(selectedLines, out min, out max);
            bool band = kind != EnhancedKind.Floor;
            string title = kind == EnhancedKind.Volume ? "Create Floating Sector" : band ? "Create Wall Surface" : "Create False Surface";
            using(Form form = Dialog(title))
            {
                FlowLayoutPanel content = Content(form);
                content.Controls.Add(new Label { Text = "A detached Surface Sector will be created outside the map.", AutoSize = true });
                NumericUpDown bottom = HeightInput(content, band ? "Bottom height" : "Plane height", min, max,
                    band ? min + (max - min) / 3 : min + (max - min) / 2);
                NumericUpDown top = band ? HeightInput(content, "Top height", min, max,
                    Math.Max(min + 1, min + (max - min) * 2 / 3)) : null;
                CheckBox option = new CheckBox {
                    Text = kind == EnhancedKind.Volume ? "Render inside walls too" :
                        band ? "Donate back texture as well" : "Use Surface Sector ceiling height",
                    AutoSize = true, Checked = kind == EnhancedKind.Wall
                };
                content.Controls.Add(option);
                Buttons(form, content, "Create", "Cancel");
                if(form.ShowDialog(General.Interface) != DialogResult.OK) return;
                int lo = (int)bottom.Value, hi = top != null ? (int)top.Value : lo;
                if(sectors)
                    EnhancedSurfaceEditor.CreateSectorSurface(selectedSectors,
                        !band && option.Checked ? EnhancedKind.Ceiling : kind, lo, hi, band && option.Checked);
                else EnhancedSurfaceEditor.CreateWallSurface(selectedLines, lo, hi, option.Checked);
                refresh();
            }
        }

        private void Manage()
        {
            List<EnhancedLink> links = new List<EnhancedLink>();
            HashSet<string> seen = new HashSet<string>();
            if(sectors)
            {
                foreach(Sector sector in General.Map.Map.GetSelectedSectors(true))
                    AddLinks(links, seen, sector);
            }
            else
            {
                foreach(Linedef line in General.Map.Map.GetSelectedLinedefs(true))
                    AddLinks(links, seen, line);
            }
            using(Form form = Dialog("Surface Links"))
            {
                FlowLayoutPanel content = Content(form);
                content.Controls.Add(new Label {
                    Text = links.Count == 0 ? "No surface links for the selected geometry." :
                        "Select links to remove. Their Surface Sectors and Linedefs will remain.", AutoSize = true
                });
                if(sectors) content.Controls.Add(new Label { Text = "Floating-sector wall links are managed separately in Linedefs Mode.", AutoSize = true });
                ListBox list = new ListBox { Width = 490, Height = 160, SelectionMode = SelectionMode.MultiExtended, HorizontalScrollbar = true };
                foreach(EnhancedLink link in links) list.Items.Add(link);
                content.Controls.Add(list);
                Buttons(form, content, "Remove Selected", "Close");
                if(form.ShowDialog(General.Interface) != DialogResult.OK || list.SelectedItems.Count == 0) return;
                List<EnhancedLink> remove = new List<EnhancedLink>();
                foreach(EnhancedLink link in list.SelectedItems) remove.Add(link);
                EnhancedSurfaceEditor.RemoveLinks(remove);
                refresh();
            }
        }

        private static void AddLinks(List<EnhancedLink> links, HashSet<string> seen, MapElement element)
        {
            foreach(EnhancedLink link in EnhancedSurfaceEditor.GetLinks(element))
                if(seen.Add(link.ToString())) links.Add(link);
        }
    }
}
