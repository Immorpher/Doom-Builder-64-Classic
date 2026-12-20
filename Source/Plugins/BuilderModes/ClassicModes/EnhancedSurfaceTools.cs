// 2D authoring tools for the Doom 64 Enhanced format.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Editing;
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
                Add("Create False Surface", "FalseSurface", delegate { Create(General.Interface.ShiftState ? EnhancedKind.Ceiling : EnhancedKind.Floor); });
                Add("Create Floating Sector", "FloatingSector", delegate { Create(EnhancedKind.Volume); });
            }
            else Add("Create Wall Surface", "WallSurface", delegate { Create(EnhancedKind.Wall); });
            Add("Link Existing Surface...", null, LinkExisting);
            Add("Surface Links...", null, Manage);
        }

        private void Add(string title, string icon, Action click)
        {
            ToolStripButton button = new ToolStripButton(title);
            button.ToolTipText = title + " (selected " + (sectors ? "sectors" : "linedefs") + ")";
            if(icon == "FalseSurface") button.ToolTipText += "\nShift-click: use donor ceiling height.";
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

        private void Create(EnhancedKind kind)
        {
            MapSet map = General.Map.Map;
            Sector donor;
            Linedef wall = null;
            if(sectors)
                donor = EnhancedSurfaceEditor.CreateSectorSurface(map.GetSelectedSectors(true), kind);
            else
            {
                wall = EnhancedSurfaceEditor.CreateWallSurface(map.GetSelectedLinedefs(true));
                donor = wall.Front.Sector;
            }

            // Creation has its own undo entry. The ordinary properties
            // dialog creates a second only on OK; Cancel leaves the newly
            // created donor in place with its initial properties.
            map.ClearAllSelected();
            if(sectors)
            {
                donor.Selected = true;
                foreach(Sidedef side in donor.Sidedefs) side.Line.Selected = true;
            }
            else wall.Selected = true;

            // Rebuild selection labels BEFORE any redraw/zoom of the new
            // geometry. Keep the donor selected after the dialog closes.
            refresh();
            ClassicMode mode = General.Editing.Mode as ClassicMode;
            if(mode != null)
            {
                RectangleF area = donor.BBox;
                if(area.Width > 0 && area.Height > 0) mode.CenterOnArea(area, 1.5f);
            }
            if(sectors) General.Interface.ShowEditSectors(new List<Sector> { donor });
            else General.Interface.ShowEditLinedefs(new List<Linedef> { wall });
            map.Update();
            General.Map.Data.UpdateUsedTextures();
            refresh();
        }

        private sealed class DonorChoice
        {
            internal readonly EnhancedLink Link;
            internal int Uses;
            internal DonorChoice(EnhancedLink link) { Link = link; }
            private static string WallDescription(Sidedef side)
            {
                if(side == null) return "none";
                string texture = side.LowTexture;
                if(string.IsNullOrEmpty(texture) || texture == "-" ||
                    string.Equals(texture, "BLANK", StringComparison.OrdinalIgnoreCase))
                    texture = side.MiddleTexture;
                if(string.IsNullOrEmpty(texture) || texture == "-" ||
                    string.Equals(texture, "BLANK", StringComparison.OrdinalIgnoreCase))
                    texture = side.HighTexture;
                return side.Sector.FloorHeight + ".." + side.Sector.CeilHeight + " " + texture;
            }
            public override string ToString()
            {
                Sector s = Link.Donor as Sector;
                string name;
                if(s == null)
                {
                    Linedef line = (Linedef)Link.Donor;
                    name = "Linedef " + line.Index + "  |  Front: " + WallDescription(line.Front) +
                        "  |  Back: " + WallDescription(line.Back);
                }
                else if(Link.Kind == EnhancedKind.Volume)
                    name = "Sector " + s.Index + "  |  Floating caps: " + s.FloorHeight + ".." + s.CeilHeight +
                        "  " + s.FloorTexture + " / " + s.CeilTexture;
                else
                    name = "Sector " + s.Index + "  |  False " + Link.Kind.ToString().ToLowerInvariant() + ": " +
                        (Link.Kind == EnhancedKind.Ceiling ? s.CeilHeight + "  " + s.CeilTexture :
                            s.FloorHeight + "  " + s.FloorTexture);
                return name + "  (" + Uses + " linked)";
            }
        }

        private void LinkExisting()
        {
            MapSet map = General.Map.Map;
            ICollection<Sector> selectedSectors = sectors ? map.GetSelectedSectors(true) : null;
            ICollection<Linedef> selectedLines = sectors ? null : map.GetSelectedLinedefs(true);
            if(sectors ? selectedSectors.Count == 0 : selectedLines.Count == 0)
                throw new InvalidOperationException("Select one or more physical receptors first.");

            Dictionary<string, DonorChoice> unique = new Dictionary<string, DonorChoice>();
            foreach(EnhancedLink link in EnhancedSurfaceEditor.GetAllLinks())
            {
                if(sectors == (link.Kind == EnhancedKind.Wall)) continue;
                string key = link.Donor.Index + ":" + link.Kind;
                DonorChoice choice;
                if(!unique.TryGetValue(key, out choice))
                {
                    choice = new DonorChoice(link);
                    unique.Add(key, choice);
                }
                choice.Uses++;
            }
            List<DonorChoice> choices = new List<DonorChoice>(unique.Values);
            if(choices.Count == 0)
                throw new InvalidOperationException("There are no existing linked " +
                    (sectors ? "sector surfaces" : "wall surfaces") + " in this map.");
            choices.Sort(delegate(DonorChoice a, DonorChoice b)
            {
                int c = a.Link.Donor.Index.CompareTo(b.Link.Donor.Index);
                return c != 0 ? c : a.Link.Kind.CompareTo(b.Link.Kind);
            });

            using(Form form = Dialog("Link Existing Surface"))
            {
                FlowLayoutPanel content = Content(form);
                content.Controls.Add(new Label {
                    Text = "Choose a donor to share with the selected receptors. Changes to it affect every linked receptor.",
                    AutoSize = true
                });
                content.Controls.Add(new Label {
                    Text = sectors ? "Floating sectors: caps only. Link perimeter walls separately in Linedefs Mode." :
                        "Front uses donor front; back uses donor back. Existing wall links are kept.",
                    AutoSize = true
                });
                ListBox list = new ListBox { Width = 660, Height = 210, HorizontalScrollbar = true };
                foreach(DonorChoice choice in choices) list.Items.Add(choice);
                list.SelectedIndex = 0;
                content.Controls.Add(list);
                Buttons(form, content, "Link", "Cancel");
                if(form.ShowDialog(General.Interface) != DialogResult.OK || list.SelectedItem == null) return;
                EnhancedLink link = ((DonorChoice)list.SelectedItem).Link;
                int added = sectors ?
                    EnhancedSurfaceEditor.LinkExistingSectorSurface(selectedSectors, (Sector)link.Donor, link.Kind) :
                    EnhancedSurfaceEditor.LinkExistingWallSurface(selectedLines, (Linedef)link.Donor);
                refresh();
                General.Interface.DisplayStatus(StatusType.Action, added == 0 ? "Selected receptors already use this donor." :
                    "Linked " + added + (added == 1 ? " receptor" : " receptors") + " to the existing donor.");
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
                    Text = links.Count == 0 ? (sectors ? "No sector surface links. Check Linedefs Mode for independent wall links." : "No wall surface links for the selected linedefs.") :
                        "Select links to remove. Their Surface Sectors and Linedefs will remain.", AutoSize = true
                });
                if(sectors) content.Controls.Add(new Label { Text = "Removing a floating sector also unlinks its associated perimeter walls.", AutoSize = true });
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
