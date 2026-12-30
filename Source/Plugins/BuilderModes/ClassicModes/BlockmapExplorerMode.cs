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
            public readonly int[][] Blocks;
            public readonly int[] Offsets;
            public readonly HashSet<int> Included = new HashSet<int>();
            public readonly int Unique, Invalid;
            public Blockmap(byte[] data, int lineCount)
            {
                if(data.Length < 8 || (data.Length & 1) != 0) throw new InvalidDataException("Invalid BLOCKMAP header.");
                Bytes = data.Length;
                X = (short)Word(data,0); Y = (short)Word(data,1);
                Width = Word(data,2); Height = Word(data,3);
                long count = (long)Width * Height;
                if(count == 0 || count > data.Length / 2 - 4) throw new InvalidDataException("Invalid BLOCKMAP dimensions.");
                Blocks = new int[(int)count][]; Offsets = new int[(int)count];
                Dictionary<int,int[]> lists = new Dictionary<int,int[]>();
                for(int i=0;i<Blocks.Length;i++)
                {
                    int offset = Word(data,i+4); Offsets[i] = offset;
                    int[] lines;
                    if(!lists.TryGetValue(offset,out lines))
                    {
                        // Doom 64 starts reading at the offset itself, not offset+1.
                        if(offset >= 4+Blocks.Length && offset < data.Length/2)
                        {
                            List<int> list = new List<int>();
                            for(int p=offset;p<data.Length/2;p++)
                            {
                                int value = Word(data,p);
                                if(value==65535) { lines=list.ToArray(); break; }
                                if(value>=lineCount) break;
                                list.Add(value);
                            }
                        }
                        lists.Add(offset,lines);
                        if(lines!=null) foreach(int line in lines) Included.Add(line);
                    }
                    Blocks[i]=lines;
                    if(lines==null) Invalid++;
                }
                Unique=lists.Count;
            }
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
                Dictionary<string,byte[]> lumps=BuildSnapshotWithProgress(force);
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
        private static Dictionary<string,byte[]> BuildSnapshotWithProgress(bool force)
        {
            Dictionary<string,byte[]> result=null;
            Exception failure=null;
            using(Form progress=new Form())
            {
                progress.Text="Blockmap Mode";
                progress.ClientSize=new Size(360,66);
                progress.FormBorderStyle=FormBorderStyle.FixedDialog;
                progress.StartPosition=FormStartPosition.CenterParent;
                progress.ControlBox=false;
                progress.ShowInTaskbar=false;
                Label label=new Label { Left=12, Top=10, Width=336, Text="Preparing temporary map and building nodes..." };
                ProgressBar bar=new ProgressBar { Left=12, Top=32, Width=336, Height=20, Style=ProgressBarStyle.Marquee };
                progress.Controls.AddRange(new Control[] { label, bar });
                progress.Shown+=delegate
                {
                    progress.BeginInvoke(new MethodInvoker(delegate
                    {
                        try
                        {
                            // As in Visible Geometry Mode, keep map serialization on the UI thread.
                            progress.Refresh();
                            result=General.Map.BuildExplorerSnapshot(force);
                        }
                        catch(Exception e) { failure=e; }
                        finally { progress.Close(); }
                    }));
                };
                progress.ShowDialog();
            }
            if(failure!=null) throw failure;
            return result;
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
                int[] lines=snapshot.Blocks[hovered];
                info+=string.Format(" | Block {0},{1}: {2}, offset {3}",hovered%snapshot.Width,hovered/snapshot.Width,
                    lines==null?"invalid":lines.Length+" lines",snapshot.Offsets[hovered]*2);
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
                    for(int y=y0;y<=y1;y++) for(int x=x0;x<=x1;x++)
                    {
                        int i=y*snapshot.Width+x; int[] list=snapshot.Blocks[i];
                        // Provisional density scale: yellow at 16 references, red at 32.
                        double t=list==null?0:Math.Min(2,list.Length/16.0);
                        PixelColor c=list==null?new PixelColor(150,220,0,220):list.Length==0?new PixelColor(255,0,0,0):new PixelColor(110,(byte)(t<1?35+220*t:255),(byte)(t<1?80+175*t:255*(2-t)),(byte)(t<1?230*(1-t):0));
                        float left=snapshot.X+x*128, bottom=snapshot.Y+y*128;
                        renderer.RenderRectangleFilled(new RectangleF(left,bottom,128,128),c,true);
                        PixelColor edge=(shared && snapshot.Offsets[i]==snapshot.Offsets[hovered])?new PixelColor(255,255,255,255):new PixelColor(100,110,110,110);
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
                if(snapshot!=null && hovered>=0 && snapshot.Blocks[hovered]!=null)
                    foreach(int index in snapshot.Blocks[hovered])
                    {
                        Linedef l=builtLines[index]; if(!l.IsDisposed && l.Index==index) DrawLine(l,new PixelColor(255,255,245,180),2.5f);
                    }
                if(hoverline!=null && !hoverline.IsDisposed) DrawLine(hoverline,General.Colors.Highlight,3);
                renderer.Finish();
            }
            renderer.Present();
        }
    }
}
