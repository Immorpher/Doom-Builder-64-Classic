using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Windows;

namespace CodeImp.DoomBuilder.BuilderModes
{
    [EditMode(DisplayName = "Reject Mode", SwitchAction = "rejectmode",
        ButtonImage = "RejectMode.png", ButtonOrder = 98, ButtonGroup = "000_editing",
        UseByDefault = true, AllowCopyPaste = false)]
    public class RejectMode : ClassicMode
    {
        private byte[] reject;
        private Dictionary<Sector,int> indices;
        private int count;
        private Sector hovered;
        private ToolStripButton rebuild;
        private ToolStripLabel state;
        private bool dirty, building;
        public override void OnEngage()
        {
            base.OnEngage();
            CustomPresentation p=new CustomPresentation();
            p.AddLayer(new PresentLayer(RendererLayer.Overlay,BlendingMode.Alpha,1f,false));
            p.AddLayer(new PresentLayer(RendererLayer.Geometry,BlendingMode.Alpha,1f,true));
            renderer.SetPresentation(p);
            rebuild=new ToolStripButton("Rebuild Nodes");
            using(Stream stream=typeof(RejectMode).Assembly.GetManifestResourceStream("CodeImp.DoomBuilder.BuilderModes.Resources.RebuildNodes.png"))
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
                byte[] data,sectors;
                int n=General.Map.Map.Sectors.Count;
                if(!lumps.TryGetValue("SECTORS",out sectors) || sectors.Length!=24L*n)
                    throw new InvalidDataException("Nodebuilder changed the sector count or format.");
                if(!lumps.TryGetValue("REJECT",out data) || data.Length==0)
                    throw new InvalidDataException("No REJECT table was generated.");
                if(data.Length<((long)n*n+7)/8)
                    throw new InvalidDataException("REJECT table is smaller than expected.");
                Dictionary<Sector,int> next=new Dictionary<Sector,int>();
                foreach(Sector s in General.Map.Map.Sectors) next.Add(s,next.Count);
                indices=next; count=n; reject=data; dirty=false; hovered=null;
            }
            catch(Exception e)
            {
                dirty=true;
                CodeImp.DoomBuilder.Windows.ThemedMessageBox.Show(e.Message,"Reject Mode",MessageBoxButtons.OK,MessageBoxIcon.Warning);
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
                progress.Text="Reject Mode";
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
        private bool Rejected(int from,int to)
        {
            long bit=(long)from*count+to;
            return (reject[(int)(bit>>3)] & (1<<(int)(bit&7)))!=0;
        }
        private Sector PickSector()
        {
            Linedef l=General.Map.Map.NearestLinedef(mousemappos);
            if(l==null) return null;
            Sidedef sd=l.SideOfLine(mousemappos)>0 ? l.Back : l.Front;
            return sd==null ? null : sd.Sector;
        }
        private void UpdateStatus()
        {
            if(state==null) return;
            state.Text=reject==null?"No REJECT table":dirty?"Data outdated":"Data up to date";
            if(reject==null) return;
            string info=string.Format("REJECT: {0} bytes, {1} sectors",reject.Length,count);
            int i;
            if(hovered!=null && indices.TryGetValue(hovered,out i))
            {
                int outgoing=0,incoming=0;
                for(int j=0;j<count;j++) { if(Rejected(i,j)) outgoing++; if(Rejected(j,i)) incoming++; }
                info+=string.Format(" | Sector {0}: rejected from {1}/{2}, toward {3}/{2}",hovered.Index,outgoing,count,incoming);
            }
            General.Interface.DisplayStatus(StatusType.Info,(dirty?"Outdated: ":"")+info);
        }
        public override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Sector s=PickSector(); if(s==hovered) return;
            hovered=s; UpdateStatus(); OnRedrawDisplay();
        }
        public override void OnMouseLeave(EventArgs e)
        { base.OnMouseLeave(e); hovered=null; UpdateStatus(); OnRedrawDisplay(); }
        protected override void OnSelectEnd()
        {
            base.OnSelectEnd();
            Sector s=PickSector(); if(s==null || building) return;
            General.Map.UndoRedo.CreateUndo("Toggle Blind To Monsters");
            if(EnhancedSurfaceEditor.Active) s.EnhancedBlindToMonsters = !s.EnhancedBlindToMonsters;
            else s.Effect=s.Effect==999?0:999;
            General.Map.IsChanged=true; dirty=true; hovered=s;
            UpdateStatus(); OnRedrawDisplay();
        }
        public override void OnUndoEnd() { base.OnUndoEnd(); InvalidateSnapshot(); }
        public override void OnRedoEnd() { base.OnRedoEnd(); InvalidateSnapshot(); }
        private void InvalidateSnapshot() { dirty=true; hovered=null; UpdateStatus(); OnRedrawDisplay(); }
        public override void OnRedrawDisplay()
        {
            if(renderer.StartOverlay(true))
            {
                List<FlatVertex> verts=new List<FlatVertex>();
                int from=0;
                bool valid=reject!=null && hovered!=null && indices.TryGetValue(hovered,out from);
                foreach(Sector s in General.Map.Map.Sectors)
                {
                    if(s.FlatVertices==null) continue;
                    Color c=Color.Black;
                    int to;
                    if(valid && indices.TryGetValue(s,out to))
                    {
                        bool a=Rejected(from,to), b=Rejected(to,from);
                        c=a?(b?Color.Black:Color.DarkMagenta):(b?Color.Olive:Color.Green);
                    }
                    if(s.Effect==999 || (EnhancedSurfaceEditor.Active && s.EnhancedBlindToMonsters)) c=Color.FromArgb(100,65,168);
                    foreach(FlatVertex original in s.FlatVertices)
                    { FlatVertex v=original; v.c=c.ToArgb(); verts.Add(v); }
                }
                if(verts.Count>0) renderer.RenderGeometry(verts.ToArray(),null,true);
                renderer.Finish();
            }
            if(renderer.StartPlotter(true))
            {
                renderer.PlotLinedefSet(General.Map.Map.Linedefs);
                if(hovered!=null && !hovered.IsDisposed) renderer.PlotSector(hovered,General.Colors.Highlight);
                renderer.Finish();
            }
            renderer.Present();
        }
    }
}
