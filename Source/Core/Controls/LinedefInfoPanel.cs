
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
using Microsoft.Win32;
using System.Diagnostics;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Config;
using CodeImp.DoomBuilder.Types;
using CodeImp.DoomBuilder.IO;

#endregion

namespace CodeImp.DoomBuilder.Controls
{
	internal partial class LinedefInfoPanel : UserControl
	{
		
		// Constructor
		public LinedefInfoPanel()
		{
			// Initialize
			InitializeComponent();

			// Doom 64 has no action arguments, so this panel is narrower
			infopanel.Width = infopanel.Width - 190;
		}
		
		// This shows the info
		public void ShowInfo(Linedef l)
		{
			bool upperunpegged, lowerunpegged;
			string peggedness;
			
			// Move panels
			frontpanel.Left = infopanel.Left + infopanel.Width + infopanel.Margin.Right + frontpanel.Margin.Left;
			backpanel.Left = frontpanel.Left + frontpanel.Width + frontpanel.Margin.Right + backpanel.Margin.Left;
			
			// Get line action information
			LinedefActionInfo act = General.Map.Config.GetLinedefActionInfo(l.Action);
			
			// Determine peggedness
			upperunpegged = l.IsFlagSet(General.Map.Config.UpperUnpeggedFlag);
			lowerunpegged = l.IsFlagSet(General.Map.Config.LowerUnpeggedFlag);
			if(upperunpegged && lowerunpegged)
				peggedness = "Upper & Lower";
			else if(upperunpegged)
				peggedness = "Upper";
			else if(lowerunpegged)
				peggedness = "Lower";
			else
				peggedness = "None";
			
			// Linedef info
			infopanel.Text = " Linedef " + l.Index + " ";
			action.Text = act.ToString();
			length.Text = l.Length.ToString("0.##");
			angle.Text = l.AngleDeg.ToString() + "\u00B0";
			tag.Text = l.Tag.ToString();
			unpegged.Text = peggedness;
			
			// Show both sides with the same info-panel rules.
			ShowSidedefInfo(l.Front, "Front", frontpanel, frontsector, frontoffsetlabel, frontoffset,
				fronthighname, frontmidname, frontlowname, fronthightex, frontmidtex, frontlowtex);
			ShowSidedefInfo(l.Back, "Back", backpanel, backsector, backoffsetlabel, backoffset,
				backhighname, backmidname, backlowname, backhightex, backmidtex, backlowtex);

			// Position labels
			frontsector.Left = frontlowtex.Right - frontsector.Width;
			backsector.Left = backlowtex.Right - backsector.Width;

			// Show the whole thing
			this.Show();
			this.Update();
		}

		// Show (or clear) the information and texture previews for one sidedef.
		private void ShowSidedefInfo(Sidedef side, string caption, GroupBox group,
			Label sector, Label offsetlabel, Label offset, Label highname, Label midname, Label lowname,
			Panel hightex, Panel midtex, Panel lowtex)
		{
			if(side != null)
			{
				// Show sidedef info
				group.Text = " " + caption + " Sidedef " + side.Index + " ";
				sector.Text = " Sector " + side.Sector.Index;
				sector.Visible = true;
				offset.Text = side.OffsetX + ", " + side.OffsetY;
				highname.Text = side.HighTexture;
				midname.Text = side.MiddleTexture;
				lowname.Text = side.LowTexture;
				DisplaySidedefTexture(hightex, side.HighTexture, side.HighRequired());
				DisplaySidedefTexture(midtex, side.MiddleTexture, side.MiddleRequired());
				DisplaySidedefTexture(lowtex, side.LowTexture, side.LowRequired());
				offsetlabel.Enabled = true;
				offset.Enabled = true;
				group.Enabled = true;
			}
			else
			{
				// Show no info
				group.Text = " " + caption + " Sidedef ";
				sector.Text = "";
				sector.Visible = false;
				offsetlabel.Enabled = false;
				offset.Enabled = false;
				group.Enabled = false;
				offset.Text = "--, --";
				highname.Text = "";
				midname.Text = "";
				lowname.Text = "";
				hightex.BackgroundImage = null;
				midtex.BackgroundImage = null;
				lowtex.BackgroundImage = null;
			}
		}

		// When visible changed
		protected override void OnVisibleChanged(EventArgs e)
		{
			// Hiding panels
			if(!this.Visible)
			{
				fronthightex.BackgroundImage = null;
				frontmidtex.BackgroundImage = null;
				frontlowtex.BackgroundImage = null;
				backhightex.BackgroundImage = null;
				backmidtex.BackgroundImage = null;
				backlowtex.BackgroundImage = null;
			}

			// Call base
			base.OnVisibleChanged(e);
		}

		// This shows a sidedef texture in a panel
		private void DisplaySidedefTexture(Panel panel, string name, bool required)
		{
			// Check if name is a "none" texture
			if((name.Length < 1) || (name[0] == '-'))
			{
				// Determine image to show
				if(required)
					panel.BackgroundImage = CodeImp.DoomBuilder.Properties.Resources.MissingTexture;
				else
					panel.BackgroundImage = null;
			}
			else
			{
				// Set the image
				panel.BackgroundImage = General.Map.Data.GetTextureImage(name).GetPreview();
			}
			
			// Image not null?
			if(panel.BackgroundImage != null)
			{
				// Small enough to fit in panel?
				if((panel.BackgroundImage.Size.Width < panel.ClientRectangle.Width) &&
				   (panel.BackgroundImage.Size.Height < panel.ClientRectangle.Height))
				{
					// Display centered
					panel.BackgroundImageLayout = ImageLayout.Center;
				}
				else
				{
					// Display zoomed
					panel.BackgroundImageLayout = ImageLayout.Zoom;
				}
			}
		}
	}
}
