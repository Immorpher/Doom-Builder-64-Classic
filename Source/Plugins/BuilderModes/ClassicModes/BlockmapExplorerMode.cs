using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Windows;

namespace CodeImp.DoomBuilder.BuilderModes
{
    [EditMode(DisplayName = "Blockmap Mode", SwitchAction = "blockmapexplorermode",
        ButtonImage = "BlockmapExplorer.png", ButtonOrder = 97, ButtonGroup = "000_editing",
        UseByDefault = true, AllowCopyPaste = false)]
    public class BlockmapExplorerMode : ClassicMode
    {
        private sealed class Blockmap
        {
            public readonly int X, Y, Width, Height, Bytes;
            private readonly byte[] data;
            private readonly int firstList;
            private readonly int[] lengths;
            public readonly HashSet<int> Included = new HashSet<int>();
            public readonly int Unique, Invalid;
            public Blockmap(byte[] data, int lineCount)
            {
                if(data.Length < 8 || (data.Length & 1) != 0) throw new InvalidDataException("Invalid BLOCKMAP header.");
                this.data = data;
                Bytes = data.Length;
                X = (short)Word(data,0); Y = (short)Word(data,1);
                Width = Word(data,2); Height = Word(data,3);
                long count = (long)Width * Height;
                int words = data.Length / 2;
                if(count == 0 || count > words - 4) throw new InvalidDataException("Invalid BLOCKMAP dimensions.");
                firstList = 4 + (int)count;

                // Keep the packed block table and collision lists. Only
                // referenced list starts need their lengths cached.
                HashSet<int> offsets = new HashSet<int>();
                for(int i = 0; i < count; i++) offsets.Add(GetOffset(i));
                Unique = offsets.Count;
                List<int> starts = new List<int>(offsets);
                starts.Sort();

                // Offsets are unsigned words, but a list can extend beyond
                // the largest addressable starting offset.
                int addressableEnd = Math.Min(words, 65536);
                int lastStart = firstList - 1;
                foreach(int offset in starts)
                    if(offset >= firstList && offset < addressableEnd) lastStart = offset;
                lengths = new int[lastStart - firstList + 1];

                // Visit starts in order. Any later start inside the range
                // already scanned has the same terminator (or invalid word).
                int scannedUntil = firstList;
                bool valid = false;
                foreach(int offset in starts)
                {
                    if(offset < firstList || offset >= addressableEnd) continue;
                    if(offset >= scannedUntil)
                    {
                        int p = offset, value = -1;
                        while(p < words)
                        {
                            value = Word(data,p);
                            if(value == 65535 || value >= lineCount) break;
                            p++;
                        }
                        valid = p < words && value == 65535;
                        scannedUntil = p < words ? p + 1 : words;
                        // Only validated lists contribute to the included set.
                        if(valid)
                            for(int i = offset; i < p; i++) Included.Add(Word(data,i));
                    }
                    lengths[offset - firstList] = valid ? scannedUntil - 1 - offset : -1;
                }
                for(int i = 0; i < count; i++)
                    if(GetListLength(GetOffset(i)) < 0) Invalid++;
            }

            public int GetOffset(int block) { return Word(data,block + 4); }
            // Only actual block offsets (returned by GetOffset) are queried.
            public int GetListLength(int offset)
            {
                int index = offset - firstList;
                return index >= 0 && index < lengths.Length ? lengths[index] : -1;
            }
            // Doom 64 starts reading at the offset itself, not offset+1.
            public int GetLine(int offset, int index) { return Word(data,offset + index); }
            private static int Word(byte[] data,int index) { return data[index*2] | (data[index*2+1]<<8); }
        }
        private Blockmap snapshot;
        private List<Linedef> builtLines;
        private HashSet<Linedef> includedLines;
        private HashSet<Linedef> excludedAtBuild;
        private ToolStripButton rebuild;
        private ToolStripLabel state;
        private bool dirty, building;
        private int hovered=-1;
        private Linedef hoverline;
        private const string NoBlockmap="268435456", Hide="128", Show="256";
        private static bool Legacy(Linedef l) { return l.IsFlagSet(Hide) && l.IsFlagSet(Show); }
        private static bool ExplicitNoBlockmap(Linedef l)
        { return l.IsFlagSet(NoBlockmap) || (EnhancedSurfaceEditor.Active && l.EnhancedNoBlockmap); }
        public override void OnEngage()
        {
            base.OnEngage();
            CustomPresentation p=new CustomPresentation();
            p.AddLayer(new PresentLayer(RendererLayer.Geometry,BlendingMode.Alpha,1f,true));
            p.AddLayer(new PresentLayer(RendererLayer.Overlay,BlendingMode.Alpha,1f,false));
            renderer.SetPresentation(p);
            rebuild=new ToolStripButton("Rebuild Nodes");
            using(Stream stream=typeof(BlockmapExplorerMode).Assembly.GetManifestResourceStream("CodeImp.DoomBuilder.BuilderModes.Resources.RebuildNodes.png"))
                if(stream!=null) using(Image image=Image.FromStream(stream)) rebuild.Image=new Bitmap(image);
            rebuild.DisplayStyle=ToolStripItemDisplayStyle.ImageAndText;
            rebuild.Click+=RebuildClick;
            state=new ToolStripLabel();
            General.Interface.AddButton(rebuild); General.Interface.AddButton(state);
            Build(false);
        }
        public override void OnDisengage()
        {
            if(rebuild!=null)
            {
                General.Interface.RemoveButton(rebuild); General.Interface.RemoveButton(state);
                rebuild.Click-=RebuildClick;
                if(rebuild.Image!=null) rebuild.Image.Dispose();
                rebuild.Dispose(); state.Dispose(); rebuild=null; state=null;
            }
            base.OnDisengage();
        }
        private void RebuildClick(object sender,EventArgs e) { Build(true); }
        private void Build(bool force)
        {
            if(building) return;
            building=true; rebuild.Enabled=false;
            try
            {
                Dictionary<string,byte[]> lumps=ExplorerSnapshotProgress.Build("Blockmap Mode", force);
                byte[] data, lines;
                if(!lumps.TryGetValue("BLOCKMAP",out data) || !lumps.TryGetValue("LINEDEFS",out lines) || lines.Length%16!=0)
                    throw new InvalidDataException("Missing BLOCKMAP or invalid LINEDEFS.");
                List<Linedef> current=new List<Linedef>(General.Map.Map.Linedefs);
                if(lines.Length/16!=current.Count) throw new InvalidDataException("Nodebuilder changed the linedef count; cannot map block references safely.");
                Blockmap next=new Blockmap(data,current.Count);
                includedLines=new HashSet<Linedef>();
                foreach(int index in next.Included) includedLines.Add(current[index]);
                excludedAtBuild=new HashSet<Linedef>();
                foreach(Linedef l in current)
                    if(ExplicitNoBlockmap(l) || Legacy(l)) excludedAtBuild.Add(l);
                snapshot=next; builtLines=current; dirty=false; hovered=-1; hoverline=null;
            }
            catch(Exception e)
            {
                dirty=true;
                CodeImp.DoomBuilder.Windows.ThemedMessageBox.Show(e.Message,"Blockmap Mode",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            finally { building=false; rebuild.Enabled=true; }
            UpdateStatus(); OnRedrawDisplay();
        }
        private void UpdateStatus()
        {
            if(state==null) return;
            state.Text=snapshot==null?"No blockmap":dirty?"Data outdated":"Data up to date";
            if(snapshot==null) return;
            string info=string.Format("BLOCKMAP: {0} x {1}, {2} bytes, {3} unique lists, {4} unreferenced lines, {5} invalid blocks",
                snapshot.Width,snapshot.Height,snapshot.Bytes,snapshot.Unique,builtLines.Count-snapshot.Included.Count,snapshot.Invalid);
            if(hovered>=0)
            {
                int offset=snapshot.GetOffset(hovered), length=snapshot.GetListLength(offset);
                info+=string.Format(" | Block {0},{1}: {2}, offset {3}",hovered%snapshot.Width,hovered/snapshot.Width,
                    length<0?"invalid":length+" lines",offset*2);
            }
            General.Interface.DisplayStatus(StatusType.Info,(dirty?"Outdated: ":"")+info);
        }
        private Linedef PickLine() { return General.Map.Map.NearestLinedefRange(mousemappos,8f/renderer.Scale); }
        public override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next=-1;
            if(snapshot!=null)
            {
                int x=(int)Math.Floor((mousemappos.x-snapshot.X)/128.0), y=(int)Math.Floor((mousemappos.y-snapshot.Y)/128.0);
                if(x>=0 && y>=0 && x<snapshot.Width && y<snapshot.Height) next=y*snapshot.Width+x;
            }
            Linedef line=PickLine();
            if(next==hovered && line==hoverline) return;
            hovered=next; hoverline=line; UpdateStatus(); OnRedrawDisplay();
        }
        public override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered=-1; hoverline=null; OnRedrawDisplay(); }
        protected override void OnSelectEnd()
        {
            base.OnSelectEnd();
            Linedef l=PickLine(); if(l==null || building) return;
            General.Map.UndoRedo.CreateUndo("Toggle No Blockmap");
            if(EnhancedSurfaceEditor.Active)
                l.EnhancedNoBlockmap = !l.EnhancedNoBlockmap;
            else
            {
                bool legacy=Legacy(l), excluded=l.IsFlagSet(NoBlockmap);
                if(legacy) l.SetFlag(Show,false);
                l.SetFlag(NoBlockmap,!(legacy || excluded));
            }
            l.UpdateCache(); General.Map.IsChanged=true; dirty=true;
            UpdateStatus(); OnRedrawDisplay();
        }
        public override void OnUndoEnd() { base.OnUndoEnd(); InvalidateSnapshot(); }
        public override void OnRedoEnd() { base.OnRedoEnd(); InvalidateSnapshot(); }
        private void InvalidateSnapshot() { dirty=true; hovered=-1; hoverline=null; UpdateStatus(); OnRedrawDisplay(); }
        public override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if(e.KeyCode==Keys.ShiftKey) OnRedrawDisplay();
        }
        public override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if(e.KeyCode==Keys.ShiftKey) OnRedrawDisplay();
        }
        private void DrawLine(Linedef l,PixelColor c,float width)
        { renderer.RenderLine(l.Start.Position,l.End.Position,width,c,true); }
        public override void OnRedrawDisplay()
        {
            renderer.RedrawSurface();
            if(renderer.StartPlotter(true)) { renderer.PlotLinedefSet(General.Map.Map.Linedefs); renderer.Finish(); }
            if(renderer.StartThings(true)) renderer.Finish();
            if(renderer.StartOverlay(true))
            {
                if(snapshot!=null)
                {
                    Vector2D a=renderer.DisplayToMap(new Vector2D(0,0));
                    Vector2D b=renderer.DisplayToMap(new Vector2D(General.Interface.Display.Width,General.Interface.Display.Height));
                    int x0=Math.Max(0,(int)Math.Floor((Math.Min(a.x,b.x)-snapshot.X)/128)), x1=Math.Min(snapshot.Width-1,(int)Math.Floor((Math.Max(a.x,b.x)-snapshot.X)/128));
                    int y0=Math.Max(0,(int)Math.Floor((Math.Min(a.y,b.y)-snapshot.Y)/128)), y1=Math.Min(snapshot.Height-1,(int)Math.Floor((Math.Max(a.y,b.y)-snapshot.Y)/128));
                    bool shared=hovered>=0 && (Control.ModifierKeys & Keys.Shift)!=0;
                    int sharedOffset=shared?snapshot.GetOffset(hovered):-1;
                    for(int y=y0;y<=y1;y++) for(int x=x0;x<=x1;x++)
                    {
                        int offset=snapshot.GetOffset(y*snapshot.Width+x), length=snapshot.GetListLength(offset);
                        // Provisional density scale: yellow at 16 references, red at 32.
                        double t=length<0?0:Math.Min(2,length/16.0);
                        PixelColor c=length<0?new PixelColor(150,220,0,220):length==0?new PixelColor(255,0,0,0):new PixelColor(110,(byte)(t<1?35+220*t:255),(byte)(t<1?80+175*t:255*(2-t)),(byte)(t<1?230*(1-t):0));
                        float left=snapshot.X+x*128, bottom=snapshot.Y+y*128;
                        renderer.RenderRectangleFilled(new RectangleF(left,bottom,128,128),c,true);
                        PixelColor edge=(shared && offset==sharedOffset)?new PixelColor(255,255,255,255):new PixelColor(100,110,110,110);
                        renderer.RenderLine(new Vector2D(left,bottom),new Vector2D(left+128,bottom),1,edge,true);
                        renderer.RenderLine(new Vector2D(left,bottom),new Vector2D(left,bottom+128),1,edge,true);
                        if(shared || x==snapshot.Width-1) renderer.RenderLine(new Vector2D(left+128,bottom),new Vector2D(left+128,bottom+128),1,edge,true);
                        if(shared || y==snapshot.Height-1) renderer.RenderLine(new Vector2D(left,bottom+128),new Vector2D(left+128,bottom+128),1,edge,true);
                    }
                }
                foreach(Linedef l in General.Map.Map.Linedefs)
                {
                    PixelColor c=ExplicitNoBlockmap(l)?new PixelColor(255,255,65,65):Legacy(l)?new PixelColor(255,255,210,50):(includedLines!=null && !includedLines.Contains(l) && !excludedAtBuild.Contains(l))?new PixelColor(255,150,150,150):new PixelColor(255,75,220,125);
                    DrawLine(l,c,1.5f);
                }
                if(snapshot!=null && hovered>=0)
                {
                    int offset=snapshot.GetOffset(hovered), length=snapshot.GetListLength(offset);
                    for(int i=0; i<length; i++)
                    {
                        int index=snapshot.GetLine(offset,i);
                        Linedef l=builtLines[index]; if(!l.IsDisposed && l.Index==index) DrawLine(l,new PixelColor(255,255,245,180),2.5f);
                    }
                }
                if(hoverline!=null && !hoverline.IsDisposed) DrawLine(hoverline,General.Colors.Highlight,3);
                renderer.Finish();
            }
            renderer.Present();
        }
    }
}
