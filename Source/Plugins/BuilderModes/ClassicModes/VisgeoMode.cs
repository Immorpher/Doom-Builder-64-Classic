using System;
using System.Collections.Generic;
using System.Drawing;
using System.ComponentModel;
using System.Threading;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Windows;

namespace CodeImp.DoomBuilder.BuilderModes
{
    [EditMode(DisplayName = "Visible Geometry Mode", SwitchAction = "visgeomode",
        ButtonImage = "VisibleGeometryMode.png", ButtonOrder = 90, ButtonGroup = "000_editing", UseByDefault = true, AllowCopyPaste = false)]
    public class VisgeoMode : ClassicMode
    {
        private sealed class Sample { public float X, Y; public double Cost, Angle; }
        private readonly List<Sample> samples = new List<Sample>();
        private int spacing = 16;
        // Default slowdown threshold; red is twice this value.
        private double threshold = 8192;
        private Sample hover;
        public override void OnEngage()
        {
            base.OnEngage();
            renderer.SetPresentation(Presentation.Standard);
            Calculate();
        }
        public override void OnCancel()
        {
            base.OnCancel();
            General.Editing.ChangeMode(new SectorsMode());
        }
        private void ExitAfterCancellation()
        {
            // OnEngage can be running inside EditingManager.ChangeMode.
            // Defer the exit until that transition has finished.
            ((Form)General.Interface).BeginInvoke(new MethodInvoker(delegate
            {
                if(General.Editing.Mode == this) General.Editing.CancelMode();
            }));
        }
        private void Calculate()
        {
            samples.Clear(); hover = null;
            General.Interface.DisplayStatus(StatusType.Busy, "Building Visible Geometry snapshot...");
            try
            {
                VisgeoModel model = null;
                // Modal progress window keeps map editing disabled while the worker runs.
                // The worker only accesses the isolated compiled snapshot.
                List<Sample> result = new List<Sample>();
                using(Form progress = new Form())
                using(BackgroundWorker worker = new BackgroundWorker())
                {
                    progress.Text = "Visible Geometry analysis";
                    progress.ClientSize = new Size(360, 100);
                    progress.FormBorderStyle = FormBorderStyle.FixedDialog;
                    progress.StartPosition = FormStartPosition.CenterParent;
                    progress.ControlBox = false;
                    Label label = new Label { Left=12, Top=10, Width=336, Text="Preparing temporary map and building nodes..." };
                    ProgressBar bar = new ProgressBar { Left=12, Top=32, Width=336, Height=20, Style=ProgressBarStyle.Marquee };
                    Button cancel = new Button { Left=268, Top=65, Width=80, Text="Cancel", Enabled=false };
                    progress.Controls.AddRange(new Control[] { label, bar, cancel });
                    worker.WorkerReportsProgress = true;
                    worker.WorkerSupportsCancellation = true;
                    Exception failure = null;
                    bool cancelled = false;
                    cancel.Click += delegate { worker.CancelAsync(); cancel.Enabled=false; label.Text="Cancelling..."; };
                    progress.FormClosing += delegate(object sender, FormClosingEventArgs args) { if(worker.IsBusy) { args.Cancel=true; worker.CancelAsync(); } };
                    worker.DoWork += delegate(object sender, DoWorkEventArgs args)
                    {
                        float startY=(float)Math.Floor(model.MinY/spacing)*spacing+spacing/2;
                        float startX=(float)Math.Floor(model.MinX/spacing)*spacing+spacing/2;
                        int rows=Math.Max(0,(int)Math.Ceiling((model.MaxY-startY)/spacing));
                        int columns=Math.Max(0,(int)Math.Ceiling((model.MaxX-startX)/spacing));
                        int total=rows*columns;
                        Sample[] ordered=new Sample[total];
                        int next=-1, completed=0, last=-1, stop=0;
                        object gate=new object();
                        Exception analysisError=null;
                        int count=Math.Min(Math.Max(1,Environment.ProcessorCount-1),Math.Max(1,total));
                        List<Thread> threads=new List<Thread>();
                        ThreadStart analyze=delegate
                        {
                            try
                            {
                                VisgeoModel local=model.CreateWorker();
                                while(Interlocked.CompareExchange(ref stop,0,0)==0 && !worker.CancellationPending)
                                {
                                    int index=Interlocked.Increment(ref next);
                                    if(index>=total)break;
                                    float x=startX+(index%columns)*spacing;
                                    float y=startY+(index/columns)*spacing;
                                    int sector=local.SectorAt(x,y);
                                    if(sector>=0)
                                    {
                                        Sample sample=new Sample { X=x,Y=y };
                                        for(int a=0;a<16;a++)
                                        {
                                            if(worker.CancellationPending || Interlocked.CompareExchange(ref stop,0,0)!=0)return;
                                            double angle=a*Math.PI/8, cost=local.Score(x,y,angle,sector);
                                            if(cost>sample.Cost){sample.Cost=cost;sample.Angle=angle;}
                                        }
                                        ordered[index]=sample;
                                    }
                                    int done=Interlocked.Increment(ref completed);
                                    int percent=(int)((long)done*100/total);
                                    lock(gate)
                                    {
                                        if(percent>last){worker.ReportProgress(percent);last=percent;}
                                    }
                                }
                            }
                            catch(Exception e)
                            {
                                lock(gate){if(analysisError==null)analysisError=e;}
                                Interlocked.Exchange(ref stop,1);
                            }
                        };
                        try
                        {
                            for(int i=1;i<count;i++)
                            {
                                Thread thread=new Thread(analyze);
                                thread.IsBackground=true;
                                thread.Start();
                                threads.Add(thread);
                            }
                            analyze();
                            foreach(Thread thread in threads)thread.Join();
                        }
                        finally
                        {
                            Interlocked.Exchange(ref stop,1);
                            foreach(Thread thread in threads)thread.Join();
                        }
                        if(analysisError!=null)throw analysisError;
                        if(worker.CancellationPending){args.Cancel=true;return;}
                        foreach(Sample sample in ordered)if(sample!=null)result.Add(sample);
                        worker.ReportProgress(100);
                    };
                    worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs args)
                    { bar.Value=args.ProgressPercentage; if(cancel.Enabled) label.Text="Analyzing viewpoints: "+args.ProgressPercentage+"%"; };
                    worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs args)
                    { failure=args.Error; cancelled=args.Cancelled || worker.CancellationPending; progress.Close(); };
                    progress.Shown += delegate
                    {
                        // Paint the modal window before synchronous map serialization/nodebuilding.
                        // These operations access editor state and must stay on the UI thread.
                        progress.BeginInvoke(new MethodInvoker(delegate
                        {
                            try
                            {
                                progress.Refresh();
                                model = new VisgeoModel(General.Map.BuildVisgeoSnapshot());
                                spacing = 16;
                                while ((model.MaxX-model.MinX)/spacing * (model.MaxY-model.MinY)/spacing > 160000) spacing *= 2;
                                bar.Style = ProgressBarStyle.Blocks;
                                bar.Value = 0;
                                label.Text = "Analyzing viewpoints: 0%";
                                cancel.Enabled = true;
                                worker.RunWorkerAsync();
                            }
                            catch(Exception e)
                            {
                                failure = e;
                                progress.Close();
                            }
                        }));
                    };
                    progress.ShowDialog();
                    if(failure!=null) throw failure;
                    if(cancelled) { General.Interface.DisplayStatus(StatusType.Info,"Visible Geometry cancelled."); ExitAfterCancellation(); return; }
                }
                samples.AddRange(result);
                General.Interface.DisplayStatus(StatusType.Info, "Visible Geometry: R rebuild, +/- threshold; yellow = " + threshold.ToString("F0"));
            }
            catch(Exception e) { samples.Clear(); General.Interface.DisplayStatus(StatusType.Info, "Visible Geometry failed: " + e.Message); CodeImp.DoomBuilder.Windows.ThemedMessageBox.Show(e.Message, "Visible Geometry"); }
            OnRedrawDisplay();
        }
        public override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if(e.KeyCode==Keys.R) Calculate();
            else if(e.KeyCode==Keys.Add || e.KeyCode==Keys.Oemplus || e.KeyCode==Keys.Subtract || e.KeyCode==Keys.OemMinus)
            {
                threshold=Math.Max(1,threshold*((e.KeyCode==Keys.Add || e.KeyCode==Keys.Oemplus)?1.1:1/1.1));
                General.Interface.DisplayStatus(StatusType.Info,"Visible Geometry yellow threshold: "+threshold.ToString("F0")); OnRedrawDisplay();
            }
        }
        public override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); Sample nearest=null; double best=spacing*spacing/2.0;
            foreach(Sample s in samples) { double dx=s.X-mousemappos.x,dy=s.Y-mousemappos.y,d=dx*dx+dy*dy; if(d<best){best=d;nearest=s;} }
            if(nearest!=hover) { hover=nearest; if(hover!=null) General.Interface.DisplayStatus(StatusType.Info,"Visible Geometry: "+hover.Cost.ToString("F0")+" / "+threshold.ToString("F0")+"; direction "+(hover.Angle*180/Math.PI).ToString("F0")); OnRedrawDisplay(); }
        }
        public override void OnRedrawDisplay()
        {
            renderer.RedrawSurface();
            if(renderer.StartPlotter(true)) { renderer.PlotLinedefSet(General.Map.Map.Linedefs); renderer.Finish(); }
            if(renderer.StartThings(true)) renderer.Finish();
            if(renderer.StartOverlay(true))
            {
                foreach(Sample s in samples)
                {
                    double t=Math.Min(2,s.Cost/threshold); byte r=(byte)(t<1?40+215*t:255), g=(byte)(t<1?85+140*t:225*(2-t)), b=(byte)(t<1?220*(1-t):0);
                    renderer.RenderRectangleFilled(new RectangleF(s.X-spacing/2f,s.Y-spacing/2f,spacing,spacing),new PixelColor(170,r,g,b),true);
                }
                if(hover!=null) renderer.RenderLine(new Vector2D(hover.X,hover.Y),new Vector2D(hover.X+(float)Math.Cos(hover.Angle)*spacing,hover.Y+(float)Math.Sin(hover.Angle)*spacing),2,new PixelColor(255,255,255,255),true);
                renderer.Finish();
            }
            renderer.Present();
        }
    }

    // Doom64 RE r_phase1 column occlusion (level camera).
    internal sealed class VisgeoModel
    {
        private readonly byte[] vertices, lines, sides, sectors, segs, subs, nodes;
        private readonly int[][] leaves;
        private readonly double[] vx, vy;
        private readonly int[] subSector;
        private bool[] solid = new bool[320];
        // Snapshot arrays are immutable after construction; only traversal state is private.
        public VisgeoModel CreateWorker()
        {
            VisgeoModel copy=(VisgeoModel)MemberwiseClone();
            copy.solid=new bool[320];
            return copy;
        }
        private double eye,cost;
        private int px,py,cs,sn;
        private const int Near = 8 << 16;
        private const uint TwoSided = 4, DrawMasked = 0x200, DontOcclude = 0x400;
        public double MinX,MinY,MaxX,MaxY;
        private static int U(byte[] b,int i){return BitConverter.ToUInt16(b,i);}
        private static int S(byte[] b,int i){return BitConverter.ToInt16(b,i);}
        private double X(int v){return vx[v];}
        private double Y(int v){return vy[v];}
        public VisgeoModel(Dictionary<string,byte[]> d)
        {
            vertices=d["VERTEXES"];lines=d["LINEDEFS"];sides=d["SIDEDEFS"];sectors=d["SECTORS"];segs=d["SEGS"];subs=d["SSECTORS"];nodes=d["NODES"];
            vx=new double[vertices.Length/8]; vy=new double[vx.Length];
            for(int i=0;i<vx.Length;i++) { vx[i]=BitConverter.ToInt32(vertices,i*8)/65536.0; vy[i]=BitConverter.ToInt32(vertices,i*8+4)/65536.0; }
            byte[] lf=d["LEAFS"]; leaves=new int[subs.Length/4][];subSector=new int[leaves.Length];
            int p=0; MinX=MinY=double.MaxValue;MaxX=MaxY=double.MinValue;
            for(int i=0;i<leaves.Length;i++)
            {
                int n=U(lf,p);p+=2; leaves[i]=new int[n];
                for(int j=0;j<n;j++){int v=U(lf,p);p+=4;leaves[i][j]=v;MinX=Math.Min(MinX,X(v));MaxX=Math.Max(MaxX,X(v));MinY=Math.Min(MinY,Y(v));MaxY=Math.Max(MaxY,Y(v));}
                subSector[i]=SectorForSeg(U(subs,i*4+2),false);
            }
            if(p!=lf.Length || leaves.Length==0) throw new InvalidOperationException("Invalid LEAFS data.");
        }
        private int SectorForSeg(int seg,bool back)
        {
            int l=U(segs,seg*12+6)*16;
            if(back && (BitConverter.ToUInt32(lines,l+4)&TwoSided)==0)return -1;
            int side=U(segs,seg*12+8)^(back?1:0), sd=U(lines,l+12+side*2);
            return sd==65535?-1:U(sides,sd*12+10);
        }
        private int Root {get{return nodes.Length==0?32768:nodes.Length/28-1;}}
        private int Side(int n,double x,double y){return (y-S(nodes,n+2))*S(nodes,n+4)<(x-S(nodes,n))*S(nodes,n+6)?0:1;}
        public int SectorAt(double x,double y)
        {
            return SectorAtNode(Root,x,y);
        }
        // Compiled partition coordinates and fixed-point leaf vertices can
        // disagree slightly. Accept shared edges and check the other child
        // near a partition instead of dropping an otherwise valid sample.
        private const double BoundaryTolerance = 1.0 / 64.0;
        private int SectorAtNode(int n,double x,double y)
        {
            if((n&32768)==0)
            {
                int p=n*28, side=Side(p,x,y);
                int sector=SectorAtNode(U(nodes,p+24+side*2),x,y);
                if(sector>=0)return sector;
                double dx=S(nodes,p+4),dy=S(nodes,p+6);
                double cross=(y-S(nodes,p+2))*dx-(x-S(nodes,p))*dy;
                if(Math.Abs(cross)<=BoundaryTolerance*Math.Sqrt(dx*dx+dy*dy))
                    return SectorAtNode(U(nodes,p+24+(side^1)*2),x,y);
                return -1;
            }
            int k=n&32767, s=subSector[k];
            if(s<0 || S(sectors,s*24+2)-S(sectors,s*24)<56)return -1;
            int[] poly=leaves[k];
            if(poly.Length<3)return -1;
            bool inside=false;
            for(int i=0,j=poly.Length-1;i<poly.Length;j=i++)
            {
                double a=X(poly[i]),b=Y(poly[i]),c=X(poly[j]),d=Y(poly[j]);
                double dx=c-a,dy=d-b,len2=dx*dx+dy*dy;
                if(len2>0)
                {
                    double t=Math.Max(0,Math.Min(1,((x-a)*dx+(y-b)*dy)/len2));
                    double ex=x-a-t*dx,ey=y-b-t*dy;
                    if(ex*ex+ey*ey<=BoundaryTolerance*BoundaryTolerance)return s;
                }
                if((b>y)!=(d>y) && x<(c-a)*(y-b)/(d-b)+a)inside=!inside;
            }
            return inside?s:-1;
        }
        public double Score(double x,double y,double angle,int sector)
        {
            px=(int)(x*65536);py=(int)(y*65536);
            cs=(int)((float)Math.Cos(angle)*65536);sn=(int)((float)Math.Sin(angle)*65536);
            eye=S(sectors,sector*24)+41;cost=0;
            Array.Clear(solid,0,solid.Length);Visit(Root);return cost;
        }
        private static int Mul(int a,int b){return unchecked((int)(((long)a*b)>>16));}
        private static int Div(int a,int b){return unchecked((int)(((long)a<<16)/b));}
        private void Transform(int x,int y,out int a,out int b)
        {
            unchecked { x-=px;y-=py;a=Mul(sn,x)-Mul(cs,y);b=Mul(cs,x)+Mul(sn,y); }
        }
        private static int Cross(int a,int b,int c,int d)
        { return unchecked((c>>16)*(b>>16)-(a>>16)*(d>>16)); }
        private static int Column(int a,int b)
        {
            // Guard degenerate projections and clamp before indexing the buffer.
            if(b==0)return a<0?0:320;
            long col=((((long)a<<16)/b)*160>>16)+160;
            return (int)Math.Max(0,Math.Min(320,col));
        }
        private bool Range(int a,int b,int c,int d,out int lo,out int hi)
        {
            lo=hi=0;
            unchecked
            {
                if((a< -b && c< -d)||(b<a && d<c))return false;
                if(b<=Near && d<=Near)return false;
                if(Cross(a,b,c,d)<=0)return false;
                if(b<Near){a+=Mul(Div(Near-b,d-b),c-a);b=Near;}
                else if(d<Near){c+=Mul(Div(Near-d,b-d),a-c);d=Near;}
            }
            lo=Column(a,b);hi=Column(c,d);return hi>lo;
        }
        private bool Open(int lo,int hi){for(int i=lo;i<hi;i++)if(!solid[i])return true;return false;}
        // R_CheckBBox chooses the two silhouette corners, not all four edges.
        private static readonly int[,] BoxCorners = {
            {3,0,2,1},{3,0,2,0},{3,1,2,0},{0,0,0,0},
            {2,0,2,1},{0,0,0,0},{3,1,3,0},{0,0,0,0},
            {2,0,3,1},{2,1,3,1},{2,1,3,0},{0,0,0,0}
        };
        private bool Box(int p)
        {
            int top=S(nodes,p)<<16,bottom=S(nodes,p+2)<<16,left=S(nodes,p+4)<<16,right=S(nodes,p+6)<<16;
            int pos=(py>top?0:py>=bottom?4:8)+(px<left?0:px<=right?1:2);
            if(pos==5)return true;
            int a,b,c,d;
            Transform(S(nodes,p+2*BoxCorners[pos,0])<<16,S(nodes,p+2*BoxCorners[pos,1])<<16,out a,out b);
            Transform(S(nodes,p+2*BoxCorners[pos,2])<<16,S(nodes,p+2*BoxCorners[pos,3])<<16,out c,out d);
            unchecked
            {
                if((a< -b && c< -d)||(b<a && d<c))return false;
                if(Cross(a,b,c,d)<2)return true;
                if(b<=0 && d<=0)return false;
                if(a< -b)
                {
                    int delta=a+b,den=delta-c-d;
                    if(den==0)return true;
                    b+=Mul(Div(delta,den),d-b);a=-b;
                }
                if(d<c)
                {
                    int delta=a-b,den=delta-c+d;
                    if(den==0)return true;
                    c=Mul(Div(delta,den),d-b)+b;d=c;
                }
            }
            return Open(Column(a,b),Column(c,d));
        }
        private void Visit(int n)
        {
            if((n&32768)!=0){Leaf(n==65535?0:n&32767);return;}
            int p=n*28;
            int dx=unchecked(px-(S(nodes,p)<<16))>>16,dy=unchecked(py-(S(nodes,p+2)<<16))>>16;
            int s=unchecked(dy*S(nodes,p+4))<unchecked(dx*S(nodes,p+6))?0:1;
            if(Box(p+8+s*8))Visit(U(nodes,p+24+s*2));
            s^=1;if(Box(p+8+s*8))Visit(U(nodes,p+24+s*2));
        }
        private void Leaf(int k)
        {
            int s=subSector[k],p=s*24; if(s<0)return;
            int floor=S(sectors,p),ceil=S(sectors,p+2),n=leaves[k].Length;
            cost+=1;
            if(eye>floor && U(sectors,p+4)!=65535)cost+=(4+n)*((U(sectors,p+22)&4)!=0?2:1);
            if(eye<ceil && U(sectors,p+6)!=65535)cost+=4+n;
            int first=U(subs,k*4+2),count=U(subs,k*4);
            for(int i=first;i<first+count;i++)
            {
                int q=i*12,l=U(segs,q+6)*16;int a,b,c,d;
                Transform(BitConverter.ToInt32(vertices,U(segs,q)*8),BitConverter.ToInt32(vertices,U(segs,q)*8+4),out a,out b);
                Transform(BitConverter.ToInt32(vertices,U(segs,q+2)*8),BitConverter.ToInt32(vertices,U(segs,q+2)*8+4),out c,out d);
                int lo,hi;if(!Range(a,b,c,d,out lo,out hi))continue;
                uint flags=BitConverter.ToUInt32(lines,l+4);int back=SectorForSeg(i,true);bool closed=back<0;
                int walls=0;if(back<0)walls=1;else {int bf=S(sectors,back*24),bc=S(sectors,back*24+2);closed=bc<=floor||bf>=ceil||bf==bc;if(bf>floor)walls++;if(bc<ceil && U(sectors,back*24+6)!=65535)walls++;if((flags&DrawMasked)!=0 && Math.Min(ceil,bc)>Math.Max(floor,bf))walls++;}
                if(Open(lo,hi))cost+=walls*(8+(hi-lo)/80.0);
                if(closed && (flags&(DontOcclude|DrawMasked))==0)for(int col=lo;col<hi;col++)solid[col]=true;
            }
        }
    }
}
