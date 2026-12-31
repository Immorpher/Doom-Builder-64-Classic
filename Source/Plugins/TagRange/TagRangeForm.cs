using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Windows;
using CodeImp.DoomBuilder.Types;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Controls;

namespace CodeImp.DoomBuilder.TagRange
{
	public partial class TagRangeForm : DelayedForm
	{
		private UniversalType selectiontype;
		private int selectioncount;
		private HashSet<int> usedtags;
		
		public int SelectionCount { get { return selectioncount; } }
		
		// Constructor
		public TagRangeForm()
		{
			InitializeComponent();
		}
		
		protected override void OnLoad(EventArgs e)
		{
			base.OnLoad(e);
			// Align using actual scaled font metrics, not designer label widths.
			foreach(Label label in new Label[] { label1, label2, label4 })
				label.Left = rangestart.Left - label.Width - Math.Max(8, Font.Height / 2);
			label1.Top = rangestart.Top + (rangestart.Height - label1.Height) / 2;
			itemcountlabel.Left = endtaglabel.Left = rangestart.Left;
			itemcountlabel.Top = label2.Top;
			endtaglabel.Top = label4.Top;
			// Fit both warning variants inside the scaled client area.
			int gap = Math.Max(8, Font.Height / 2);
			int width = ClientSize.Width - 4 * gap;
			int top = Math.Max(endtaglabel.Bottom, label4.Bottom) + 2 * gap;
			int height = 0;
			foreach(Label warning in new Label[] { doubletagwarning, outoftagswarning })
			{
				warning.Padding = new Padding(gap);
				warning.TextAlign = ContentAlignment.TopLeft;
				Size text = TextRenderer.MeasureText(warning.Text, warning.Font,
					new Size(Math.Max(1, width - 2 * gap - 2), int.MaxValue), TextFormatFlags.WordBreak);
				warning.SetBounds(2 * gap, top, width, text.Height + 2 * gap + 2);
				height = Math.Max(height, warning.Height);
			}
			skipdoubletags.Left = doubletagwarning.Left + gap;
			skipdoubletags.Top = doubletagwarning.Bottom;
			height = Math.Max(height, skipdoubletags.Bottom - top + gap);
			doubletagwarning.Height = outoftagswarning.Height = height;
			int buttonTop = top + height + gap;
			ClientSize = new Size(ClientSize.Width, buttonTop + okbutton.Height + 2 * gap);
			okbutton.Top = cancelbutton.Top = buttonTop;
			okbutton.Left = (ClientSize.Width - okbutton.Width - cancelbutton.Width - 2 * gap) / 2;
			cancelbutton.Left = okbutton.Right + 2 * gap;
		}

		// This sets up the form
		public void Setup()
		{
			General.Map.Map.ClearAllMarks(false);
			
			string modename = General.Editing.Mode.GetType().Name;
			if(modename == "SectorsMode")
			{
				selectiontype = UniversalType.SectorTag;
				ICollection<Sector> list = General.Map.Map.GetSelectedSectors(true);
				selectioncount = list.Count;
			}
			else if(modename == "LinedefsMode")
			{
				selectiontype = UniversalType.LinedefTag;
				ICollection<Linedef> list = General.Map.Map.GetSelectedLinedefs(true);
				selectioncount = list.Count;
			}
			else if(modename == "ThingsMode")
			{
				selectiontype = UniversalType.ThingTag;
				ICollection<Thing> list = General.Map.Map.GetSelectedThings(true);
				selectioncount = list.Count;
			}
			
			// Show number of selected items
			itemcountlabel.Text = selectioncount.ToString();
			
			// Find out which tags are used
			usedtags = new HashSet<int>();
			General.Map.Map.ForAllTags(TagHandler, false, usedtags);
			
			// Find the first unused tag to use as range start
			// Marks were cleared above, so the existing set already covers the whole map.
			int maxtag = General.Map.FormatInterface.MaxTag;
			int starttag = 1;
			while(starttag <= maxtag && usedtags.Contains(starttag)) starttag++;
			rangestart.Text = (starttag <= maxtag ? starttag : 0).ToString();
		}
		
		// Handler for finding a new tag
		private void TagHandler(MapElement element, bool actionargument, UniversalType type, ref int value, HashSet<int> usedtags)
		{
			usedtags.Add(value);
		}
		
		// This creates a range
		private List<int> CreateRange(int starttag, bool skipusedtags, out bool tagsused, out bool outoftags)
		{
			List<int> newtags = new List<int>(selectioncount);
			outoftags = false;
			tagsused = false;
			
			// Go for the number of tags we need
			for(int i = 0; i < selectioncount; i++)
			{
				if(starttag > General.Map.FormatInterface.MaxTag)
				{
					outoftags = true;
					return newtags;
				}
					
				if(skipusedtags)
				{
					// Find next unused tag
					while(usedtags.Contains(starttag))
					{
						if(starttag == General.Map.FormatInterface.MaxTag)
						{
							outoftags = true;
							return newtags;
						}
						
						starttag++;
					}
				}
				else
				{
					tagsused |= usedtags.Contains(starttag);
				}
				
				newtags.Add(starttag);
				
				// Increment past the last valid tag so another requested item is rejected,
				// rather than silently giving multiple items the same maximum tag.
				starttag++;
			}
			
			return newtags;
		}
		
		// This updates the calculated range
		private void UpdateChanges()
		{
			bool outoftags, tagsused;
			int starttag = rangestart.GetResult(0);
			
			List<int> tags = CreateRange(starttag, false, out tagsused, out outoftags);
			
			outoftagswarning.Visible = outoftags;
			doubletagwarning.Visible = tagsused && !outoftags;
			skipdoubletags.Visible = tagsused && !outoftags;
			skipdoubletags.BringToFront();
			
			tags = CreateRange(starttag, skipdoubletags.Checked, out tagsused, out outoftags);
			
			if(tags.Count > 0)
				endtaglabel.Text = tags[tags.Count - 1].ToString();
		}
		
		// Range start changes
		private void rangestart_WhenTextChanged(object sender, EventArgs e)
		{
			UpdateChanges();
		}
		
		// OK clicked
		private void okbutton_Click(object sender, EventArgs e)
		{
			bool outoftags, tagsused;
			int starttag = rangestart.GetResult(0);
			
			List<int> tags = CreateRange(starttag, skipdoubletags.Checked, out tagsused, out outoftags);
			
			if(outoftags)
			{
				General.ShowWarningMessage("The range exceeds the maximum allowed tags and cannot be created.", MessageBoxButtons.OK);
			}
			else
			{
				// Apply tags!
				if(selectiontype == UniversalType.SectorTag)
				{
					General.Map.UndoRedo.CreateUndo("Set " + selectioncount + " sector tags");
					ICollection<Sector> list = General.Map.Map.GetSelectedSectors(true);
					int index = 0;
					foreach(Sector s in list)
						s.Tag = tags[index++];
				}
				else if(selectiontype == UniversalType.LinedefTag)
				{
					General.Map.UndoRedo.CreateUndo("Set " + selectioncount + " linedef tags");
					ICollection<Linedef> list = General.Map.Map.GetSelectedLinedefs(true);
					int index = 0;
					foreach(Linedef l in list)
						l.Tag = tags[index++];
				}
				else if(selectiontype == UniversalType.ThingTag)
				{
					General.Map.UndoRedo.CreateUndo("Set " + selectioncount + " thing tags");
					ICollection<Thing> list = General.Map.Map.GetSelectedThings(true);
					int index = 0;
					foreach(Thing t in list)
						t.Tag = tags[index++];
				}
			}
			
			this.Close();
		}
		
		// Cancel clicked
		private void cancelbutton_Click(object sender, EventArgs e)
		{
			this.Close();
		}
		
		// Skip over used tags changed
		private void skipdoubletags_CheckedChanged(object sender, EventArgs e)
		{
			UpdateChanges();
		}
	}
}

