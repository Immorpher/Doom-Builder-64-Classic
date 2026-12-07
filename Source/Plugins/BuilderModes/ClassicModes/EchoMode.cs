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
