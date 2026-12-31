using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CodeImp.DoomBuilder.BuilderModes
{
    internal static class ExplorerSnapshotProgress
    {
        internal static Dictionary<string,byte[]> Build(string title, bool force)
        {
            Dictionary<string,byte[]> result=null;
            Exception failure=null;
            using(Form progress=new Form())
            {
                progress.Text=title;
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
    }
}
