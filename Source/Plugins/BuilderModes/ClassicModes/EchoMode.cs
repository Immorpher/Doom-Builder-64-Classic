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
    [EditMode(DisplayName = "Echo Mode", SwitchAction = "echomode",
        ButtonImage = "EchoMode.png", ButtonOrder = 96, ButtonGroup = "000_editing",
        UseByDefault = true, AllowCopyPaste = false)]
    public class EchoMode : ClassicMode
    {
        private Sector hovered;
        private ToolStripButton autoEchoButton;

        // The original maps suggest heavy echo is exceptional. These are
        // provisional map-unit thresholds, not physical time measurements.
        private const double HeavyPath = 160.0;
        private const double NeighborhoodRadius = 512.0;
        private sealed class AcousticSector
        {
            public Sector Sector;
            public double Area, Height, Volume, Surface, Escape, Score;
            public bool Sky, Movable, Known;
            public readonly Dictionary<AcousticSector, double> Open = new Dictionary<AcousticSector, double>();
            public readonly Dictionary<AcousticSector, double> Adjacent = new Dictionary<AcousticSector, double>();
        }
        private static void AddLink(Dictionary<AcousticSector, double> links, AcousticSector target, double weight)
        {
            double old;
            links.TryGetValue(target, out old);
            links[target] = old + weight;
        }
        private static double Area(Sector s)
        {
            double area = 0;
            FlatVertex[] v = s.FlatVertices;
            if(v == null) return 0;
            for(int i = 0; i + 2 < v.Length; i += 3)
                area += Math.Abs(((double)v[i+1].x-v[i].x)*((double)v[i+2].y-v[i].y)
                    - ((double)v[i+1].y-v[i].y)*((double)v[i+2].x-v[i].x))*0.5;
            return area;
        }
        private static int Classify(double score)
        {
            return score < 0.5 ? 0 : score < 1.5 ? 1 : 2;
        }
        private void AutoAssignEcho(object sender, EventArgs e)
        {
            Dictionary<Sector, AcousticSector> nodes = new Dictionary<Sector, AcousticSector>();
            foreach(Sector s in General.Map.Map.Sectors)
            {
                AcousticSector n = new AcousticSector();
                n.Sector = s; n.Area = Area(s); n.Height = Math.Max(0, s.CeilHeight-s.FloorHeight);
                bool floorSky = General.Map.IsSkyFlat(s.FloorTexture);
                bool ceilSky = General.Map.IsSkyFlat(s.CeilTexture);
                n.Sky = floorSky || ceilSky;
                n.Volume = n.Area*n.Height;
                n.Surface = n.Area*2;
                n.Escape = n.Area*((floorSky ? 1 : 0)+(ceilSky ? 1 : 0));
                n.Movable = n.Height == 0 && s.Tag != 0;
                if(n.Height == 0)
                    foreach(Sidedef side in s.Sidedefs)
                        if(side.Line.Action == 1 || side.Line.Action == 31) n.Movable = true;
                n.Known = n.Volume > 0;
                nodes.Add(s,n);
            }
            foreach(Linedef l in General.Map.Map.Linedefs)
            {
                AcousticSector a = l.Front == null ? null : nodes[l.Front.Sector];
                AcousticSector b = l.Back == null ? null : nodes[l.Back.Sector];
                if(a == b) continue;
                double length = l.Length;
                if(length <= 0) continue;
                double opening = 0;
                if(a != null && b != null)
                {
                    opening = length*Math.Max(0, Math.Min(a.Sector.CeilHeight,b.Sector.CeilHeight)
                        - Math.Max(a.Sector.FloorHeight,b.Sector.FloorHeight));
                    AddLink(a.Adjacent,b,length); AddLink(b.Adjacent,a,length);
                    if(opening > 0 && a.Known && b.Known)
                    { AddLink(a.Open,b,opening); AddLink(b.Open,a,opening); }
                }
                if(a != null) a.Surface += length*a.Height-opening;
                if(b != null) b.Surface += length*b.Height-opening;
            }
            // Bounded weighted neighborhood: wide openings couple spaces more
            // strongly than narrow doors. Internal open faces are not walls.
            foreach(AcousticSector root in nodes.Values)
            {
                if(!root.Known || root.Sky) continue;
                Dictionary<AcousticSector,double> weights = new Dictionary<AcousticSector,double>();
                Queue<AcousticSector> pending = new Queue<AcousticSector>();
                weights[root]=1; pending.Enqueue(root);
                while(pending.Count > 0)
                {
                    AcousticSector a = pending.Dequeue();
                    foreach(KeyValuePair<AcousticSector,double> link in a.Open)
                    {
                        AcousticSector b=link.Key;
                        double scale = Math.Max(16, Math.Sqrt(a.Area));
                        double coupling = Math.Min(0.95, link.Value/Math.Max(1, a.Height*scale));
                        double w = weights[a]*coupling*Math.Exp(-scale/NeighborhoodRadius);
                        double old; weights.TryGetValue(b,out old);
                        if(w < 0.08 || w <= old+0.001) continue;
                        weights[b]=w;
                        if(!b.Sky) pending.Enqueue(b);
                    }
                }
                double volume=0, surface=0, escape=0;
                foreach(KeyValuePair<AcousticSector,double> pair in weights)
                {
                    AcousticSector a=pair.Key; double w=pair.Value;
                    volume+=w*a.Volume; surface+=w*a.Surface; escape+=w*a.Escape;
                    // Unexplored or weakly coupled openings act as leakage.
                    foreach(KeyValuePair<AcousticSector,double> link in a.Open)
                    {
                        double other; weights.TryGetValue(link.Key,out other);
                        escape+=Math.Max(0,w-other)*link.Value;
                    }
                }
                double path=4*volume/Math.Max(1,surface+escape);
                double exposure=Math.Min(1,escape/Math.Max(1,surface+escape));
                root.Score=Math.Max(0,Math.Min(2,1+ (path-HeavyPath)*0.5/HeavyPath+0.5-1.0*exposure));
            }
            // Smooth simultaneously, keeping skies fixed and large rooms stable.
            for(int pass=0; pass<3; pass++)
            {
                Dictionary<AcousticSector,double> next=new Dictionary<AcousticSector,double>();
                foreach(AcousticSector a in nodes.Values)
                {
                    if(!a.Known || a.Sky) continue;
                    double total=a.Score*Math.Max(1,a.Surface*0.35), weight=Math.Max(1,a.Surface*0.35);
                    foreach(KeyValuePair<AcousticSector,double> link in a.Open)
                    { total+=link.Value*link.Key.Score; weight+=link.Value; }
                    next[a]=total/weight;
                }
                foreach(KeyValuePair<AcousticSector,double> pair in next) pair.Key.Score=pair.Value;
            }
            // Resolve closed movable chains by weighted harmonic interpolation.
            // First find those with a path to a known acoustic environment.
            Queue<AcousticSector> frontier=new Queue<AcousticSector>();
            foreach(AcousticSector a in nodes.Values) if(a.Known) frontier.Enqueue(a);
            while(frontier.Count>0)
            {
                AcousticSector a=frontier.Dequeue();
                foreach(AcousticSector b in a.Adjacent.Keys)
                    if(b.Movable && !b.Known) { b.Known=true; b.Score=a.Score; frontier.Enqueue(b); }
            }
            for(int pass=0; pass<128; pass++)
            {
                Dictionary<AcousticSector,double> next=new Dictionary<AcousticSector,double>();
                double change=0;
                foreach(AcousticSector a in nodes.Values)
                {
                    if(!a.Movable || !a.Known || a.Sky) continue;
                    double total=0, weight=0;
                    foreach(KeyValuePair<AcousticSector,double> link in a.Adjacent)
                        if(link.Key.Known) { total+=link.Value*Classify(link.Key.Score); weight+=link.Value; }
                    // Keep continuous values for other movable sectors.
                    foreach(KeyValuePair<AcousticSector,double> link in a.Adjacent)
                        if(link.Key.Known && link.Key.Movable) total+=link.Value*(link.Key.Score-Classify(link.Key.Score));
                    if(weight>0) { next[a]=total/weight; change=Math.Max(change,Math.Abs(next[a]-a.Score)); }
                }
                foreach(KeyValuePair<AcousticSector,double> pair in next) pair.Key.Score=pair.Value;
                if(change<0.0001) break;
            }
            bool changed=false;
            foreach(AcousticSector a in nodes.Values)
            {
                if(!a.Known && !a.Sky) continue;
                int echo=a.Sky ? 0 : Classify(a.Score);
                Sector s=a.Sector;
                if(s.IsFlagSet(Light)==(echo==1) && s.IsFlagSet(Heavy)==(echo==2)) continue;
                if(!changed) { General.Map.UndoRedo.CreateUndo("Auto assign echo"); changed=true; }
                s.SetFlag(Light,echo==1); s.SetFlag(Heavy,echo==2);
            }
            if(changed) General.Map.IsChanged=true;
            OnRedrawDisplay();
        }

        private const string Light = "1", Heavy = "2";
        private static int Echo(Sector s)
        {
            return s.IsFlagSet(Light) ? 1 : s.IsFlagSet(Heavy) ? 2 : 0;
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
            renderer.SetPresentation(p);
            autoEchoButton = new ToolStripButton("Auto Assign Echo");
            // Embedded directly to avoid changes to the project resource list.
            using(System.IO.MemoryStream stream = new System.IO.MemoryStream(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAACXBIWXMAABYlAAAWJQFJUiTwAAABN0lEQVQ4jY1TO0oEQRB9Nbu6G68X0CMIJp5AY8HQzMjQRDHxg+InUBQEEQQzDyN4BzMRRPygOMN2yeuZbrc/w9pQVHfVe9VV1dVQVSSyQ/UPmypSUAuQMtyfTvxou+HjYlkBWHm7XAl8Zm/KnxGTP8+X9PVqtSZ7FPT5Zt3a4yAYDUByjW/ITQZuT/VyvWZ1eTRndYFdUWyrkFX1BhAREgARMoTCPW30lb0BoZjYuBdzMPN3O2vO3p7JguVQV4ez2rXhAJhOH8Gqg2WXw5qiDx9ApQhRTLsloMdKB54lapKbfA+i5bE6RPCErC2uN+7L492Jt7MHBV/AdpOdrd4xbk2WNeb7bFG7mw/2qYIsxmXgbG4O8uPZTJ47P91uBeSf4/lolEeCuMg5+TpdSPztvy6ysWG57/wLqVUJX4KVHzEAAAAASUVORK5CYII=")))
            using(Image image = Image.FromStream(stream)) autoEchoButton.Image = new Bitmap(image);
            autoEchoButton.DisplayStyle = ToolStripItemDisplayStyle.Image;
            autoEchoButton.ToolTipText = "Auto Assign Echo (entire map)";
            autoEchoButton.Click += AutoAssignEcho;
            General.Interface.AddButton(autoEchoButton);
        }
        public override void OnDisengage()
        {
            if(autoEchoButton != null)
            {
                General.Interface.RemoveButton(autoEchoButton);
                autoEchoButton.Click -= AutoAssignEcho;
                autoEchoButton.Dispose(); autoEchoButton=null;
            }
            base.OnDisengage();
        }
        public override void OnRedrawDisplay()
        {
            if(renderer.StartOverlay(true))
            {
                List<FlatVertex> verts = new List<FlatVertex>();
                foreach(Sector s in General.Map.Map.Sectors)
                {
                    if(s.FlatVertices == null) continue;
                    int c = Color.FromArgb(0, 0, Echo(s) == 2 ? 255 : Echo(s) == 1 ? 128 : 0).ToArgb();
                    foreach(FlatVertex original in s.FlatVertices)
                    { FlatVertex v = original; v.c = c; verts.Add(v); }
                }
                if(verts.Count > 0) renderer.RenderGeometry(verts.ToArray(), null, true);
                renderer.Finish();
            }
            if(renderer.StartPlotter(true))
            {
                renderer.PlotLinedefSet(General.Map.Map.Linedefs);
                if(hovered != null) renderer.PlotSector(hovered, General.Colors.Highlight);
                renderer.Finish();
            }
            renderer.Present();
        }
        public override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Sector s = PickSector();
            if(s == hovered) return;
            hovered = s; OnRedrawDisplay();
        }
        public override void OnMouseLeave(EventArgs e)
        { base.OnMouseLeave(e); hovered = null; OnRedrawDisplay(); }
        protected override void OnSelectEnd()
        {
            base.OnSelectEnd();
            Sector s = PickSector();
            if(s == null) return;
            int next = (Echo(s) + 1) % 3;
            General.Map.UndoRedo.CreateUndo("Cycle sector echo");
            s.SetFlag(Light, next == 1);
            s.SetFlag(Heavy, next == 2);
            General.Map.IsChanged = true;
            hovered = s; OnRedrawDisplay();
        }
        public override void OnUndoEnd() { base.OnUndoEnd(); hovered = null; OnRedrawDisplay(); }
        public override void OnRedoEnd() { base.OnRedoEnd(); hovered = null; OnRedrawDisplay(); }
    }
}
