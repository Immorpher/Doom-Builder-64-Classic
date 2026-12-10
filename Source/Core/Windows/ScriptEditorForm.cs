
#region ================== Copyright (c) 2007 Pascal vd Heiden

/*
 * Copyright (c) 2007 Pascal vd Heiden, www.codeimp.com
 * This program is released under GNU General Public License
 * 
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 * 
 */

#endregion

#region ================== Namespaces

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Map;
using System.IO;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Controls;

#endregion

namespace CodeImp.DoomBuilder.Windows
{
	internal partial class ScriptEditorForm : Form
	{
		#region ================== Variables

		// Position/size
		private Point lastposition;
		private Size lastsize;

		// Closing?
		private bool appclose;

		// Busy handling FormClosing?
		// Windows can deliver another WM_CLOSE while we are showing the
		// "save changes" dialogs from the FormClosing handler. Without this
		// guard the handler re-enters after the map already released this
		// window, which caused a NullReferenceException in ApplyScriptChanged.
		private bool handlingclose;
		
		#endregion
		
		#region ================== Properties
		
		public ScriptEditorPanel Editor { get { return editor; } }
		
		#endregion
		
		#region ================== Constructor
		
		// Apply interface colors before the first visible paint.
		protected override void OnLoad(EventArgs e)
		{
			InterfaceTheme.ApplyWindow(this);
			base.OnLoad(e);
			InterfaceTheme.ApplyWindow(this);
		}

		// Constructor
		public ScriptEditorForm()
		{
			InitializeComponent();
			editor.Initialize();
		}
		
		#endregion
		
		#region ================== Methods
		
		// This saves all the scripts and returns the result
		// (the script lumps are saved implicitly, so this never cancels)
		public bool AskSaveAll()
		{
			editor.ImplicitSave();
			return true;
		}
		
		// Close the window
		new public void Close()
		{
			appclose = true;
			base.Close();
		}

		#endregion
		
		#region ================== Events

		// Window is loaded
		private void ScriptEditorForm_Load(object sender, EventArgs e)
		{
			this.SuspendLayout();
			this.Location = new Point(General.Settings.ReadSetting("scriptswindow.positionx", this.Location.X),
									  General.Settings.ReadSetting("scriptswindow.positiony", this.Location.Y));
			this.Size = new Size(General.Settings.ReadSetting("scriptswindow.sizewidth", this.Size.Width),
								 General.Settings.ReadSetting("scriptswindow.sizeheight", this.Size.Height));
			this.WindowState = (FormWindowState)General.Settings.ReadSetting("scriptswindow.windowstate", (int)FormWindowState.Normal);
			this.ResumeLayout(true);

			// Normal windowstate?
			if(this.WindowState == FormWindowState.Normal)
			{
				// Keep last position and size
				lastposition = this.Location;
				lastsize = this.Size;
			}

			// Apply panel settings
			editor.ApplySettings();
		}
		
		// Window is shown
		private void ScriptEditorForm_Shown(object sender, EventArgs e)
		{
			// Focus to script editor
			editor.ForceFocus();
		}
		
		// Window is closing
		private void ScriptEditorForm_FormClosing(object sender, FormClosingEventArgs e)
		{
			int windowstate;

			// Already busy closing this window? Then ignore this request,
			// otherwise we would run the save/close logic a second time.
			if(handlingclose)
			{
				e.Cancel = true;
				return;
			}

			handlingclose = true;
			try
			{

			// Determine window state to save
			if(this.WindowState != FormWindowState.Minimized)
				windowstate = (int)this.WindowState;
			else
				windowstate = (int)FormWindowState.Normal;

			// Save window settings
			General.Settings.WriteSetting("scriptswindow.positionx", lastposition.X);
			General.Settings.WriteSetting("scriptswindow.positiony", lastposition.Y);
			General.Settings.WriteSetting("scriptswindow.sizewidth", lastsize.Width);
			General.Settings.WriteSetting("scriptswindow.sizeheight", lastsize.Height);
			General.Settings.WriteSetting("scriptswindow.windowstate", windowstate);
			editor.SaveSettings();
			
			// Only when closed by the user
			if(!appclose)
			{
				// Remember if scipts are changed
				// (the map may already have been closed from under us)
				if(General.Map != null) General.Map.ApplyScriptChanged();
				
				// Ask to save scripts
				if(AskSaveAll())
				{
					// Let the general call close the editor
					if(General.Map != null) General.Map.CloseScriptEditor(true);
				}
				else
				{
					// Cancel
					e.Cancel = true;
				}
			}

			// Not cancelling?
			if(!e.Cancel) editor.OnClose();

			}
			finally
			{
				// Allow closing to be attempted again when we cancelled it
				if(e.Cancel) handlingclose = false;
			}
		}

		// Window resized
		private void ScriptEditorForm_ResizeEnd(object sender, EventArgs e)
		{
			// Normal windowstate?
			if(this.WindowState == FormWindowState.Normal)
			{
				// Keep last position and size
				lastposition = this.Location;
				lastsize = this.Size;
			}
		}

		// Window moved
		private void ScriptEditorForm_Move(object sender, EventArgs e)
		{
			// Normal windowstate?
			if(this.WindowState == FormWindowState.Normal)
			{
				// Keep last position and size
				lastposition = this.Location;
				lastsize = this.Size;
			}
		}

		// Help
		private void ScriptEditorForm_HelpRequested(object sender, HelpEventArgs hlpevent)
		{
			General.ShowHelp("w_scripteditor.html");
			hlpevent.Handled = true;
		}
		
		#endregion
	}
}