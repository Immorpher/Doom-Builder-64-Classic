using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Geometry;

namespace CodeImp.DoomBuilder.BuilderModes.Editing
{
    [EditMode(DisplayName = "Sound Propagation Mode", SwitchAction = "soundpropagationmode",
        ButtonImage = "SoundPropagationMode.png", ButtonOrder = 95, ButtonGroup = "000_editing",
        UseByDefault = true, AllowCopyPaste = false)]
    public class SoundPropagationMode : ClassicMode
    {
        private sealed class Edge { public Sector To; public Linedef Line; public bool Block; }
        private sealed class Boundary { public Linedef Line; public Color Color; public int Region; }
        private readonly Dictionary<Sector, List<Edge>> graph = new Dictionary<Sector, List<Edge>>();
        private readonly Dictionary<Sector, int> regions = new Dictionary<Sector, int>();
        private readonly List<List<Boundary>> boundaries = new List<List<Boundary>>();
        private readonly HashSet<int> primary = new HashSet<int>();
        private readonly List<Color> colors = new List<Color>();
        private Dictionary<Sector, int> reached = new Dictionary<Sector, int>();
        private FlatVertex[] overview = new FlatVertex[0];
        private Sector hovered;
        private Linedef near;
        private string Flag { get { return General.Map.Config.SoundLinedefFlag; } }

        // Match Doom 64 RE P_RecursiveSound, including its back-sector-only zero-height check.
        private static bool Open(Linedef l)
        {
            if(l.Front == null || l.Back == null) return false;
            Sector f = l.Front.Sector, b = l.Back.Sector;
            return f.FloorHeight < b.CeilHeight && f.CeilHeight > b.FloorHeight && b.FloorHeight != b.CeilHeight;
        }
        private static Color RegionColor(int i)
        {
            Color[] palette = { Color.FromArgb(105,158,91), Color.FromArgb(94,125,186), Color.FromArgb(157,105,181), Color.FromArgb(190,132,83), Color.FromArgb(70,166,160), Color.FromArgb(185,167,75), Color.FromArgb(185,91,119) };
            return palette[i % palette.Length];
        }
        private void Rebuild()
        {
            graph.Clear(); regions.Clear(); boundaries.Clear(); colors.Clear(); primary.Clear();
            List<Sector> sectors = new List<Sector>(General.Map.Map.Sectors);
            sectors.Sort(delegate(Sector a, Sector b) { return a.Index.CompareTo(b.Index); });
            foreach(Sector s in sectors) graph.Add(s, new List<Edge>());
            foreach(Linedef l in General.Map.Map.Linedefs)
            {
                if(!Open(l)) continue;
                Sector a = l.Front.Sector, b = l.Back.Sector;
                if(a == b) continue;
                bool block = l.IsFlagSet(Flag);
                graph[a].Add(new Edge { To = b, Line = l, Block = block });
                graph[b].Add(new Edge { To = a, Line = l, Block = block });
            }
            foreach(Sector s in sectors)
            {
                if(regions.ContainsKey(s)) continue;
                int id = colors.Count; colors.Add(RegionColor(id)); boundaries.Add(new List<Boundary>());
                Queue<Sector> q = new Queue<Sector>(); q.Enqueue(s); regions.Add(s,id);
                while(q.Count > 0)
                    foreach(Edge e in graph[q.Dequeue()])
                        if(!e.Block && !regions.ContainsKey(e.To)) { regions.Add(e.To,id); q.Enqueue(e.To); }
            }
            // Regions with identical one-block reachability are visually equivalent.
            // Keep the original sector graph for actual propagation.
            List<HashSet<int>> audible = new List<HashSet<int>>();
            for(int i = 0; i < colors.Count; i++) audible.Add(new HashSet<int> { i });
            foreach(Sector s in sectors)
                foreach(Edge e in graph[s])
                    if(e.Block) audible[regions[s]].Add(regions[e.To]);
            Dictionary<string, int> signatures = new Dictionary<string, int>();
            int[] remap = new int[colors.Count];
            for(int i = 0; i < audible.Count; i++)
            {
                List<int> ids = new List<int>(audible[i]); ids.Sort();
                string signature = string.Join(",", ids.ConvertAll(delegate(int id) { return id.ToString(); }).ToArray());
                int representative;
                if(!signatures.TryGetValue(signature, out representative))
                { representative = i; signatures.Add(signature, i); }
                remap[i] = representative;
            }
            foreach(Sector s in sectors) regions[s] = remap[regions[s]];
            foreach(Sector s in sectors)
                foreach(Edge e in graph[s])
                    if(e.Block && regions[s] != regions[e.To])
                        boundaries[regions[s]].Add(new Boundary { Line = e.Line, Color = colors[regions[e.To]], Region = regions[e.To] });
            // Select mutually non-adjacent primary regions, preferring terminal regions.
            // Every remaining region then touches at least one primary region.
            List<HashSet<int>> neighbors = new List<HashSet<int>>();
            for(int i = 0; i < colors.Count; i++) neighbors.Add(new HashSet<int>());
            HashSet<int> active = new HashSet<int>(regions.Values);
            foreach(int id in active)
                foreach(Boundary b in boundaries[id]) neighbors[id].Add(b.Region);
            List<int> order = new List<int>(active);
            order.Sort(delegate(int a, int b) {
                int c = neighbors[a].Count.CompareTo(neighbors[b].Count);
                return c != 0 ? c : a.CompareTo(b);
            });
            // A terminal pocket and its degree-two buffer must have distinct
            // anchors on either side of the buffer (including nested rooms).
            HashSet<int> buffers = new HashSet<int>();
            foreach(int id in order)
                if(neighbors[id].Count == 1)
                    foreach(int next in neighbors[id])
                        if(neighbors[next].Count == 2) buffers.Add(next);
            // Reserve terminal anchors first, then the opposite buffer endpoints.
            foreach(int id in order)
                if(neighbors[id].Count <= 1) primary.Add(id);
            foreach(int id in order)
                if(buffers.Contains(id))
                    foreach(int next in neighbors[id])
                        if(!buffers.Contains(next)) primary.Add(next);
            HashSet<int> covered = new HashSet<int>(primary);
            foreach(int id in primary) covered.UnionWith(neighbors[id]);
            foreach(int id in order)
            {
                if(covered.Contains(id) || buffers.Contains(id)) continue;
                primary.Add(id);
                covered.Add(id);
                covered.UnionWith(neighbors[id]);
            }
            // Only a region with multiple distinct neighbors can be a transition.
            foreach(int id in order)
                if(neighbors[id].Count < 2) primary.Add(id);
            int paletteIndex = 0;
            foreach(int id in order)
                if(primary.Contains(id)) colors[id] = RegionColor(paletteIndex++);
            // Give transition-to-transition boundaries a shared endpoint color.
            // First compute each transition's representative color from its
            // nearest primary anchors in graph distance, without order dependence.
            foreach(int id in order)
            {
                if(primary.Contains(id)) continue;
                HashSet<int> visited = new HashSet<int> { id };
                List<int> frontier = new List<int> { id };
                List<int> anchors = new List<int>();
                while(frontier.Count > 0 && anchors.Count == 0)
                {
                    List<int> next = new List<int>();
                    foreach(int current in frontier)
                        foreach(int neighbor in neighbors[current])
                            if(visited.Add(neighbor))
                            {
                                if(primary.Contains(neighbor)) anchors.Add(neighbor);
                                else next.Add(neighbor);
                            }
                    frontier = next;
                }
                if(anchors.Count > 0)
                {
                    int r = 0, g = 0, b = 0;
                    foreach(int anchor in anchors)
                    { r += colors[anchor].R; g += colors[anchor].G; b += colors[anchor].B; }
                    colors[id] = Color.FromArgb(r / anchors.Count, g / anchors.Count, b / anchors.Count);
                }
            }
            List<FlatVertex> verts = new List<FlatVertex>();
            foreach(Sector s in sectors)
            {
                if(s.FlatVertices == null) continue;
                foreach(FlatVertex original in s.FlatVertices)
                {
                    FlatVertex v = original; v.c = OverviewColor(regions[s], v.x, v.y).ToArgb(); verts.Add(v);
                }
            }
            overview = verts.ToArray();
            hovered = null; near = null; reached.Clear();
        }
        private static double Distance(Boundary b, float x, float y)
        {
            Vector2D a = b.Line.Start.Position, z = b.Line.End.Position;
            double dx = z.x-a.x, dy = z.y-a.y, len = dx*dx+dy*dy;
            double t = len == 0 ? 0 : Math.Max(0, Math.Min(1, ((x-a.x)*dx+(y-a.y)*dy)/len));
            dx = x-a.x-t*dx; dy = y-a.y-t*dy; return dx*dx+dy*dy;
        }
        private Color OverviewColor(int id, float x, float y)
        {
            if(primary.Contains(id)) return colors[id];
            List<Boundary> list = boundaries[id];
            Dictionary<int,double> distances = new Dictionary<int,double>();
            foreach(Boundary b in list)
            {
                double d = Distance(b,x,y), old;
                if(!distances.TryGetValue(b.Region,out old) || d < old) distances[b.Region] = d;
            }
            if(distances.Count == 0) return colors[id];
            double r=0,g=0,blue=0,total=0;
            foreach(KeyValuePair<int,double> p in distances)
            {
                double w = 1.0 / Math.Max(0.0001,p.Value);
                Color c = colors[p.Key];
                if(!primary.Contains(p.Key))
                    c = Color.FromArgb((c.R + colors[id].R) / 2,
                        (c.G + colors[id].G) / 2, (c.B + colors[id].B) / 2);
                r+=c.R*w; g+=c.G*w; blue+=c.B*w; total+=w;
            }
            return Color.FromArgb((int)(r/total),(int)(g/total),(int)(blue/total));
        }
        private void Flood(Sector source)
        {
            reached.Clear(); if(source == null || !graph.ContainsKey(source)) return;
            Queue<Sector> q = new Queue<Sector>(); reached[source]=0; q.Enqueue(source);
            while(q.Count > 0)
            {
                Sector s=q.Dequeue();
                foreach(Edge e in graph[s])
                {
                    int n=reached[s]+(e.Block?1:0), old;
                    if(n>1 || (reached.TryGetValue(e.To,out old) && old<=n)) continue;
                    reached[e.To]=n; q.Enqueue(e.To);
                }
            }
        }
        private Sector PickSector()
        {
            Linedef l=General.Map.Map.NearestLinedef(mousemappos);
            if(l==null) return null;
            Sidedef sd=l.SideOfLine(mousemappos)>0 ? l.Back : l.Front;
            return sd==null ? null : sd.Sector;
        }
        public override void OnEngage()
        {
            base.OnEngage();
            CustomPresentation p=new CustomPresentation();
            p.AddLayer(new PresentLayer(RendererLayer.Overlay, BlendingMode.Alpha, 1f, false));
            p.AddLayer(new PresentLayer(RendererLayer.Geometry, BlendingMode.Alpha, 1f, true));
            renderer.SetPresentation(p); Rebuild();
        }
        public override void OnRedrawDisplay()
        {
            if(renderer.StartOverlay(true))
            {
                if(hovered==null || (Control.ModifierKeys & Keys.Shift)!=0) { if(overview.Length>0) renderer.RenderGeometry(overview,null,true); }
                else
                {
                    List<FlatVertex> verts=new List<FlatVertex>();
                    foreach(Sector s in graph.Keys)
                    {
                        int n; int c=(!reached.TryGetValue(s,out n)?Color.Black:n==0?Color.FromArgb(105,158,91):Color.FromArgb(52,79,45)).ToArgb();
                        if(s.FlatVertices==null) continue;
                        foreach(FlatVertex original in s.FlatVertices) { FlatVertex v=original; v.c=c; verts.Add(v); }
                    }
                    if(verts.Count>0) renderer.RenderGeometry(verts.ToArray(),null,true);
                }
                renderer.Finish();
            }
            if(renderer.StartPlotter(true))
            {
                renderer.PlotLinedefSet(General.Map.Map.Linedefs);
                foreach(Linedef l in General.Map.Map.Linedefs)
                    if(l.IsFlagSet(Flag)) renderer.PlotLinedef(l,new PixelColor(255,235,90,80));
                if(hovered!=null) renderer.PlotSector(hovered,General.Colors.Highlight);
                if(near!=null) renderer.PlotLinedef(near,General.Colors.Highlight);
                renderer.Finish();
            }
            renderer.Present();
        }
        public override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Sector s=PickSector(); Linedef l=General.Map.Map.NearestLinedefRange(mousemappos,8f/renderer.Scale);
            if(s==hovered && l==near) return;
            hovered=s; near=l; Flood(s); OnRedrawDisplay();
        }
        public override void OnKeyDown(KeyEventArgs e)
        { base.OnKeyDown(e); if(e.KeyCode==Keys.ShiftKey) OnRedrawDisplay(); }
        public override void OnKeyUp(KeyEventArgs e)
        { base.OnKeyUp(e); if(e.KeyCode==Keys.ShiftKey) OnRedrawDisplay(); }
        public override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e); hovered=null; near=null; reached.Clear(); OnRedrawDisplay();
        }
        protected override void OnSelectEnd()
        {
            base.OnSelectEnd();
            near=General.Map.Map.NearestLinedefRange(mousemappos,8f/renderer.Scale);
            if(near==null || near.Front==null || near.Back==null || string.IsNullOrEmpty(Flag)) return;
            General.Map.UndoRedo.CreateUndo("Toggle sound blocking");
            near.SetFlag(Flag,!near.IsFlagSet(Flag)); General.Map.IsChanged=true;
            Rebuild(); hovered=PickSector(); near=General.Map.Map.NearestLinedefRange(mousemappos,8f/renderer.Scale); Flood(hovered); OnRedrawDisplay();
        }
        public override void OnUndoEnd() { base.OnUndoEnd(); Rebuild(); OnRedrawDisplay(); }
        public override void OnRedoEnd() { base.OnRedoEnd(); Rebuild(); OnRedrawDisplay(); }
    }
}
