namespace CodeImp.DoomBuilder.Controls
{
	partial class CheckboxArrayControl
	{
		// Required designer variable.
		private System.ComponentModel.IContainer components = null;

		// Clean up any resources being used.
		// disposing: true if managed resources should be disposed; otherwise, false.
		protected override void Dispose(bool disposing)
		{
			if(disposing && (components != null))
			{
				components.Dispose();
			}
			base.Dispose(disposing);
		}

		#region Component Designer generated code

		// Required method for Designer support - do not modify
		// the contents of this method with the code editor.
		private void InitializeComponent()
		{
			this.SuspendLayout();
			// 
			// CheckboxArrayControl
			// 
			this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
			this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
			this.AutoScroll = true;
			this.DoubleBuffered = true;
			this.Name = "CheckboxArrayControl";
			this.Size = new System.Drawing.Size(361, 163);
			this.Paint += new System.Windows.Forms.PaintEventHandler(this.CheckboxArrayControl_Paint);
			this.Layout += new System.Windows.Forms.LayoutEventHandler(this.CheckboxArrayControl_Layout);
			this.ResumeLayout(false);

		}

		#endregion


	}
}
