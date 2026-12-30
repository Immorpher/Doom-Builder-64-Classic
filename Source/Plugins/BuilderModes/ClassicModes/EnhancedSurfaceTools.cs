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
                Add("Create False Flat", "FalseSurface", delegate { Create(General.Interface.ShiftState ? EnhancedKind.Ceiling : EnhancedKind.Floor); });
                Add("Create Floating Sector", "FloatingSector", delegate { Create(EnhancedKind.Volume); });
                Add("False Flat Layout...", null, EditFlatLayout);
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
                CodeImp.DoomBuilder.Windows.ThemedMessageBox.Show(General.Interface, ex.Message, "Doom 64 Enhanced", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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

        internal static Vector2D Position(MapElement element)
        {
            Sector sector = element as Sector;
            if(sector == null) return ((Linedef)element).GetCenterPoint();
            if(sector.HasVirtualFlat)
            {
                Rectangle r = sector.VirtualFlatBounds;
                return new Vector2D(r.X + r.Width * 0.5f, r.Y + r.Height * 0.5f);
            }
            if(sector.Labels.Count > 0) return sector.Labels[0].position;
            RectangleF box = sector.BBox;
            if((box.Width <= 0 || box.Height <= 0) && sector.Sidedefs.Count > 0)
            {
                List<Linedef> lines = new List<Linedef>();
                foreach(Sidedef side in sector.Sidedefs) lines.Add(side.Line);
                box = MapSet.CreateArea(lines);
            }
            return new Vector2D(box.Left + box.Width * 0.5f, box.Top + box.Height * 0.5f);
        }

        internal static void DrawLinks(IRenderer2D renderer, MapElement highlighted)
        {
            if(!EnhancedSurfaceEditor.Active || highlighted == null || highlighted.IsDisposed) return;
            foreach(EnhancedLink link in EnhancedSurfaceEditor.GetLinks(highlighted))
                renderer.RenderArrow(new Line3D(Position(link.Receptor), Position(link.Donor)),
                    new PixelColor(255, 0, 210, 255));
        }

        private static bool Structural(Linedef line)
        {
            return line != null && !line.IsDisposed && !line.EnhancedNoBsp &&
                (line.Front != null || line.Back != null) &&
                (line.Front == null || line.Back == null || line.Front.Sector != line.Back.Sector);
        }

        private static bool Connected(Vertex vertex, Linedef line, Sector sector)
        {
            foreach(Linedef other in vertex.Linedefs)
                if(other != line && Structural(other) &&
                    ((other.Front != null && other.Front.Sector == sector) ||
                     (other.Back != null && other.Back.Sector == sector))) return true;
            return false;
        }

        private static bool OutlineConnected(Vertex vertex, Linedef line, Sector sector)
        {
            foreach(Linedef other in vertex.Linedefs)
                if(other != line && !other.IsDisposed &&
                    ((other.Front != null && other.Front.Sector == sector) ||
                     (other.Back != null && other.Back.Sector == sector))) return true;
            return false;
        }

        // A real authored sector boundary remains a boundary when No BSP
        // excludes it from the rendered topology. Walk a directed closed
        // contour instead of interpreting its missing BSP neighbours as a
        // detached reference. Self-referencing guide lines are not contours.
        private static bool AuthoredBoundary(Sidedef side)
        {
            return side != null && !side.IsDisposed && side.Sector != null &&
                (side.Other == null || side.Other.Sector != side.Sector);
        }

        private static bool InAuthoredContour(Sidedef side)
        {
            if(!AuthoredBoundary(side)) return false;
            Linedef line = side.Line;
            Vertex start = side.IsFront ? line.Start : line.End;
            Vertex end = side.IsFront ? line.End : line.Start;
            if(start == end) return false;
            Queue<Vertex> pending = new Queue<Vertex>();
            HashSet<Vertex> visited = new HashSet<Vertex>();
            pending.Enqueue(end);
            visited.Add(end);
            while(pending.Count > 0)
            {
                Vertex vertex = pending.Dequeue();
                foreach(Linedef other in vertex.Linedefs)
                {
                    if(other == line || other.IsDisposed) continue;
                    Sidedef next = other.Start == vertex ? other.Front : other.Back;
                    if(!AuthoredBoundary(next) || next.Sector != side.Sector) continue;
                    Vertex target = next.IsFront ? other.End : other.Start;
                    if(target == start) return true;
                    if(visited.Add(target)) pending.Enqueue(target);
                }
            }
            return false;
        }

        private static bool PossibleRemote(Sidedef side)
        {
            if(side == null || side.Sector == null) return false;
            Linedef line = side.Line;
            if(Structural(line) && Connected(line.Start, line, side.Sector) &&
                Connected(line.End, line, side.Sector)) return false;
            return !InAuthoredContour(side);
        }

        internal static bool MayHaveRemoteReferences(Linedef line)
        {
            return EnhancedSurfaceEditor.Active && line != null && !line.IsDisposed &&
                (PossibleRemote(line.Front) || PossibleRemote(line.Back));
        }

        // Half-open horizontal ray crossing; ignore overlays and self-references
        // so assigning a distant sector cannot make that sector appear local.
        private static Sector PhysicalSectorAt(Vector2D p, Linedef ignored, IList<Linedef> boundaries)
        {
            double nearest = double.PositiveInfinity;
            Sector result = null;
            foreach(Linedef other in boundaries)
            {
                if(other == ignored) continue;
                Vector2D a = other.Start.Position, b = other.End.Position;
                if((a.y > p.y) == (b.y > p.y)) continue;
                double x = a.x + (double)(p.y - a.y) * (b.x - a.x) / (b.y - a.y);
                if(x <= p.x || x >= nearest) continue;
                nearest = x;
                Sidedef hit = other.SideOfLine(p) < 0 ? other.Front : other.Back;
                result = hit != null ? hit.Sector : null;
            }
            return result;
        }

        private static double Cross(Vector2D a, Vector2D b)
        {
            return (double)a.x * b.y - (double)a.y * b.x;
        }

        // Sample each interval between structural crossings, rather than just
        // the midpoint. A long overlay can cross several different sectors.
        private static List<double> Intervals(Linedef line, IList<Linedef> boundaries)
        {
            Vector2D a = line.Start.Position, d = line.End.Position - a;
            List<double> cuts = new List<double> { 0, 1 };
            foreach(Linedef other in boundaries)
            {
                if(other == line) continue;
                Vector2D b = other.Start.Position, e = other.End.Position - b;
                double den = Cross(d, e);
                if(Math.Abs(den) < 0.000001) continue;
                double t = Cross(b - a, e) / den, u = Cross(b - a, d) / den;
                if(t > 0 && t < 1 && u >= 0 && u <= 1) cuts.Add(t);
            }
            cuts.Sort();
            return cuts;
        }

        private static bool HasLocalReference(Sidedef side, IList<Linedef> boundaries, IList<double> cuts)
        {
            Linedef line = side.Line;
            Vector2D a = line.Start.Position, d = line.End.Position - a;
            float length = d.GetLength();
            if(length == 0) return true;
            Vector2D offset = new Vector2D(d.y / length, -d.x / length) * (side.IsFront ? 0.0625f : -0.0625f);
            bool insidePhysicalSector = false;
            for(int i = 1; i < cuts.Count; i++)
            {
                if(cuts[i] - cuts[i-1] < 0.000001) continue;
                Vector2D sample = a + d * (float)((cuts[i] + cuts[i-1]) * 0.5) + offset;
                Sector actual = PhysicalSectorAt(sample, line, boundaries);
                if(actual == side.Sector) return true;
                if(actual != null) insidePhysicalSector = true;
            }
            if(!insidePhysicalSector && OutlineConnected(line.Start, line, side.Sector) &&
                OutlineConnected(line.End, line, side.Sector)) return true;
            // A true connected structural boundary is local even when its
            // normal lies in a tiny/degenerate polygon.
            return Structural(line) && Connected(line.Start, line, side.Sector) &&
                Connected(line.End, line, side.Sector);
        }

        // The editor's labels may be missing when remote references or No BSP
        // prevent a control from triangulating normally. Find closed authored
        // perimeters independently, counting self-referencing edges only once.
        // Open guide lines are pruned before looking for simple cycles.
        private static List<List<Linedef>> ReferenceOutlines(Sector sector, Linedef ignored, bool selfReferences)
        {
            Dictionary<Vertex, HashSet<Linedef>> adjacency = new Dictionary<Vertex, HashSet<Linedef>>();
            HashSet<Linedef> remaining = new HashSet<Linedef>();
            foreach(Sidedef side in sector.Sidedefs)
            {
                Linedef edge = side.Line;
                if(side.IsDisposed || edge == ignored || edge.IsDisposed || edge.Start == edge.End ||
                    (edge.End.Position - edge.Start.Position).GetLengthSq() == 0) continue;
                bool self = side.Other != null && side.Other.Sector == sector;
                if(self != selfReferences || !remaining.Add(edge)) continue;
                foreach(Vertex vertex in new Vertex[] { edge.Start, edge.End })
                {
                    HashSet<Linedef> incident;
                    if(!adjacency.TryGetValue(vertex, out incident))
                        adjacency.Add(vertex, incident = new HashSet<Linedef>());
                    incident.Add(edge);
                }
            }

            Queue<Vertex> pending = new Queue<Vertex>();
            foreach(var entry in adjacency)
                if(entry.Value.Count == 1) pending.Enqueue(entry.Key);
            while(pending.Count > 0)
            {
                Vertex vertex = pending.Dequeue();
                HashSet<Linedef> incident = adjacency[vertex];
                if(incident.Count != 1) continue;
                Linedef edge = null;
                foreach(Linedef candidate in incident) { edge = candidate; break; }
                Vertex other = edge.Start == vertex ? edge.End : edge.Start;
                incident.Remove(edge);
                adjacency[other].Remove(edge);
                if(adjacency[other].Count == 1) pending.Enqueue(other);
            }

            List<List<Linedef>> outlines = new List<List<Linedef>>();
            HashSet<Vertex> visited = new HashSet<Vertex>();
            foreach(var entry in adjacency)
            {
                if(entry.Value.Count == 0 || !visited.Add(entry.Key)) continue;
                pending.Enqueue(entry.Key);
                HashSet<Linedef> component = new HashSet<Linedef>();
                bool simple = true;
                while(pending.Count > 0)
                {
                    Vertex vertex = pending.Dequeue();
                    if(adjacency[vertex].Count != 2) simple = false;
                    foreach(Linedef edge in adjacency[vertex])
                    {
                        component.Add(edge);
                        Vertex other = edge.Start == vertex ? edge.End : edge.Start;
                        if(visited.Add(other)) pending.Enqueue(other);
                    }
                }
                // Ambiguous branched outlines are not reliable
                // interior tests. Leave them to the ordinary boundary fallback.
                if(simple && component.Count >= 3) outlines.Add(new List<Linedef>(component));
            }
            return outlines;
        }

        private static List<double> OutlineCrossings(List<Linedef> edges, double y)
        {
            List<double> crossings = new List<double>();
            foreach(Linedef edge in edges)
            {
                Vector2D a = edge.Start.Position, b = edge.End.Position;
                if((a.y > y) == (b.y > y)) continue;
                crossings.Add(a.x + (y - a.y) * (b.x - a.x) / (b.y - a.y));
            }
            crossings.Sort();
            return crossings;
        }

        // Select the nearest island's interior center. Horizontal spans avoid
        // placing the arrow in the notch of a concave control or in a hole.
        private static bool ReferenceOutlineTarget(Sector sector, Linedef ignored, bool selfReferences,
            Vector2D origin, out Vector2D target)
        {
            target = origin;
            List<List<Linedef>> outlines = ReferenceOutlines(sector, ignored, selfReferences);
            List<Linedef> edges = new List<Linedef>();
            HashSet<float> levels = new HashSet<float>();
            foreach(List<Linedef> outline in outlines)
                foreach(Linedef edge in outline)
                {
                    edges.Add(edge);
                    levels.Add(edge.Start.Position.y);
                    levels.Add(edge.End.Position.y);
                }
            List<float> heights = new List<float>(levels);
            heights.Sort();
            float best = float.PositiveInfinity;
            foreach(List<Linedef> outline in outlines)
            {
                float minx = float.PositiveInfinity, miny = float.PositiveInfinity;
                float maxx = float.NegativeInfinity, maxy = float.NegativeInfinity;
                foreach(Linedef edge in outline)
                    foreach(Vertex vertex in new Vertex[] { edge.Start, edge.End })
                    {
                        Vector2D p = vertex.Position;
                        minx = Math.Min(minx, p.x); maxx = Math.Max(maxx, p.x);
                        miny = Math.Min(miny, p.y); maxy = Math.Max(maxy, p.y);
                    }
                if(maxx <= minx || maxy <= miny) continue;
                Vector2D center = new Vector2D((minx + maxx) * 0.5f, (miny + maxy) * 0.5f);
                List<double> samples = new List<double> { center.y };
                // Include scanlines between vertex heights, so a narrow or
                // concave lobe is not missed. Bound work for huge controls.
                List<double> bands = new List<double>();
                for(int i = 1; i < heights.Count; i++)
                    if(heights[i-1] >= miny && heights[i] <= maxy)
                        bands.Add(((double)heights[i-1] + heights[i]) * 0.5);
                int step = Math.Max(1, (bands.Count + 63) / 64);
                for(int i = 0; i < bands.Count; i += step) samples.Add(bands[i]);

                float clearance = 0, centerDistance = float.PositiveInfinity;
                Vector2D point = center;
                foreach(double y in samples)
                {
                    List<double> local = OutlineCrossings(outline, y);
                    List<double> filled = OutlineCrossings(edges, y);
                    for(int i = 1; i < local.Count; i += 2)
                        for(int j = 1; j < filled.Count; j += 2)
                        {
                            double lo = Math.Max(local[i-1], filled[j-1]);
                            double hi = Math.Min(local[i], filled[j]);
                            if(hi <= lo) continue;
                            Vector2D candidate = new Vector2D((float)((lo + hi) * 0.5), (float)y);
                            float distance = (candidate - origin).GetLengthSq();
                            if(distance <= 0.0001f) continue;
                            float radius = float.PositiveInfinity;
                            foreach(Linedef edge in edges)
                                radius = Math.Min(radius, edge.DistanceToSq(candidate, true));
                            float middle = (candidate - center).GetLengthSq();
                            if(radius > clearance || (radius == clearance && radius > 0 && middle < centerDistance))
                            {
                                clearance = radius;
                                centerDistance = middle;
                                point = candidate;
                            }
                        }
                }
                if(clearance <= 0) continue;
                float distanceToIsland = (point - origin).GetLengthSq();
                if(distanceToIsland < best) { best = distanceToIsland; target = point; }
            }
            return best < float.PositiveInfinity;
        }

        private static bool ReferenceTarget(Sector sector, Linedef line, IList<Linedef> boundaries, out Vector2D target)
        {
            Vector2D origin = line.GetCenterPoint();
            target = origin;
            float best = float.PositiveInfinity;
            // Try genuine interior label positions first, including each
            // island of a disconnected (but normally drawn) sector.
            foreach(var label in sector.Labels)
            {
                if(PhysicalSectorAt(label.position, line, boundaries) != sector) continue;
                float distance = (label.position - origin).GetLengthSq();
                if(distance < best && distance > 0.0001f) { best = distance; target = label.position; }
            }
            if(best < float.PositiveInfinity) return true;
            // Prefer the authored interior of an ordinary outline, then a
            // detached self-referencing control. Neither depends on the BSP.
            if(ReferenceOutlineTarget(sector, line, false, origin, out target) ||
                ReferenceOutlineTarget(sector, line, true, origin, out target)) return true;
            // No trustworthy closed outline: use a real boundary instead.
            // Never point back to the same line.
            foreach(Sidedef side in sector.Sidedefs)
            {
                if(side.Line == line || !Structural(side.Line)) continue;
                Vector2D point = side.Line.GetCenterPoint();
                float distance = (point - origin).GetLengthSq();
                if(distance < best && distance > 0.0001f) { best = distance; target = point; }
            }
            if(best < float.PositiveInfinity) return true;
            // A control sector can itself have No BSP on every boundary.
            // Such a sector has no physical label position, but its drawn
            // outline is still a useful target for a remote collision line.
            foreach(Sidedef side in sector.Sidedefs)
            {
                Linedef other = side.Line;
                if(other == line || other.IsDisposed ||
                    other.Start == line.Start || other.Start == line.End ||
                    other.End == line.Start || other.End == line.End) continue;
                Vector2D point = other.GetCenterPoint();
                float distance = (point - origin).GetLengthSq();
                if(distance < best && distance > 0.0001f) { best = distance; target = point; }
            }
            return best < float.PositiveInfinity;
        }

        internal static void DrawDisconnectedReferences(IRenderer2D renderer, Linedef line)
        {
            if(!MayHaveRemoteReferences(line)) return;
            List<Linedef> boundaries = new List<Linedef>();
            foreach(Linedef other in General.Map.Map.Linedefs)
                if(Structural(other)) boundaries.Add(other);
            List<double> cuts = Intervals(line, boundaries);
            HashSet<Sector> local = new HashSet<Sector>();
            HashSet<Sector> remote = new HashSet<Sector>();
            foreach(Sidedef side in new Sidedef[] { line.Front, line.Back })
            {
                if(side == null || side.Sector == null) continue;
                if(!PossibleRemote(side) || HasLocalReference(side, boundaries, cuts)) local.Add(side.Sector);
                else remote.Add(side.Sector);
            }
            foreach(Sector sector in remote)
            {
                Vector2D target;
                if(local.Contains(sector) || !ReferenceTarget(sector, line, boundaries, out target)) continue;
                renderer.RenderArrow(new Line3D(line.GetCenterPoint(), target), new PixelColor(255, 255, 175, 55));
            }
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
            // Keep the original receptors before changing the selection to the donor.
            ICollection<Sector> receptorSectors = sectors ? map.GetSelectedSectors(true) : null;
            ICollection<Linedef> receptorLines = sectors ? null : map.GetSelectedLinedefs(true);
            Sector donor;
            Linedef wall = null;
            if(sectors)
                donor = EnhancedSurfaceEditor.CreateSectorSurface(receptorSectors, kind);
            else
            {
                wall = EnhancedSurfaceEditor.CreateWallSurface(receptorLines);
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
            List<Linedef> newWalls = new List<Linedef>();
            if(!sectors)
            {
                HashSet<Linedef> uniqueWalls = new HashSet<Linedef>();
                foreach(Sidedef side in donor.Sidedefs)
                    if(uniqueWalls.Add(side.Line))
                    {
                        newWalls.Add(side.Line);
                        side.Line.Selected = true;
                    }
            }

            // Rebuild selection labels BEFORE any redraw/zoom of the new
            // geometry. Keep the donor selected after the dialog closes.
            refresh();
            ClassicMode mode = General.Editing.Mode as ClassicMode;
            if(mode != null)
            {
                // Use the authored donor outline: a self-referencing
                // control can have no triangulated bounding box.
                List<Linedef> donorLines = new List<Linedef>();
                foreach(Sidedef side in donor.Sidedefs) donorLines.Add(side.Line);
                RectangleF area = donor.HasVirtualFlat ? donor.BBox : MapSet.CreateArea(donorLines);
                if(sectors)
                {
                    foreach(Sector receptor in receptorSectors)
                    {
                        RectangleF bounds = receptor.BBox;
                        if(bounds.Width > 0 && bounds.Height > 0)
                            area = RectangleF.Union(area, bounds);
                        else
                        {
                            // A receptor without triangulation still has an
                            // authored outline that can be framed in 2D.
                            foreach(Sidedef side in receptor.Sidedefs)
                            {
                                area = MapSet.IncreaseArea(area, side.Line.Start.Position);
                                area = MapSet.IncreaseArea(area, side.Line.End.Position);
                            }
                        }
                    }
                }
                else if(receptorLines.Count > 0)
                    area = RectangleF.Union(area, MapSet.CreateArea(receptorLines));

                // Fit the union of receptors and donor, with a modest margin
                // rather than the old donor-only zoom's oversized padding.
                if(area.Width > 0 && area.Height > 0) mode.CenterOnArea(area, 0.1f);
            }
            if(sectors) General.Interface.ShowEditSectors(new List<Sector> { donor });
            else General.Interface.ShowEditLinedefs(newWalls);
            map.Update();
            General.Map.Data.UpdateUsedTextures();
            refresh();
        }

        // Exact move/resize is independent of the normal geometry transform
        // tools; the rectangle never acquires vertices even at tiny sizes.
        private void EditFlatLayout()
        {
            ICollection<Sector> selected = General.Map.Map.GetSelectedSectors(true);
            Sector donor = null;
            foreach(Sector s in selected)
            {
                if(!s.HasVirtualFlat || donor != null)
                    throw new InvalidOperationException("Select one virtual false-flat donor in Sectors Mode.");
                donor = s;
            }
            if(donor == null)
                donor = General.Editing.Mode.HighlightedObject as Sector;
            if(donor == null || donor.IsDisposed || !donor.HasVirtualFlat)
                throw new InvalidOperationException("Select one virtual false-flat donor in Sectors Mode.");

            Rectangle original = donor.VirtualFlatBounds;
            using(Form form = Dialog("False Flat Layout"))
            {
                FlowLayoutPanel content = Content(form);
                content.Controls.Add(new Label { Text = "Editor-only position and size (map units)", AutoSize = true });
                TableLayoutPanel table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
                string[] names = { "X", "Y", "Width", "Height" };
                int[] values = { original.X, original.Y, original.Width, original.Height };
                NumericUpDown[] numbers = new NumericUpDown[4];
                for(int i = 0; i < 4; i++)
                {
                    table.Controls.Add(new Label { Text = names[i], AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
                    numbers[i] = new NumericUpDown { Minimum = i < 2 ? short.MinValue : 1,
                        Maximum = i < 2 ? short.MaxValue : 65535, Value = values[i], Width = 100 };
                    table.Controls.Add(numbers[i], 1, i);
                }
                content.Controls.Add(table);
                Buttons(form, content, "OK", "Cancel");
                while(form.ShowDialog(General.Interface) == DialogResult.OK)
                {
                    Rectangle box = new Rectangle((int)numbers[0].Value, (int)numbers[1].Value,
                        (int)numbers[2].Value, (int)numbers[3].Value);
                    if((long)box.X + box.Width > short.MaxValue || (long)box.Y + box.Height > short.MaxValue)
                    {
                        CodeImp.DoomBuilder.Windows.ThemedMessageBox.Show(General.Interface, "The outline must fit within signed map coordinates.",
                            "False Flat Layout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        continue;
                    }
                    if(box != original)
                    {
                        General.Map.UndoRedo.CreateUndo("Resize or move false-flat donor");
                        donor.SetVirtualFlatBounds(box);
                        General.Map.Map.Update();
                        General.Map.IsChanged = true;
                        refresh();
                    }
                    break;
                }
            }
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
                    name = "Sector " + s.Index + "  |  False flat (" + Link.Kind.ToString().ToLowerInvariant() + "): " +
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
