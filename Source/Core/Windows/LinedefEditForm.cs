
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
using System.Drawing;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Config;
using CodeImp.DoomBuilder.Controls;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;


#endregion

namespace CodeImp.DoomBuilder.Windows
{
	internal partial class LinedefEditForm : DelayedForm
	{
		// Variables
		private ICollection<Linedef> lines;
        private EnhancedPropertiesPanel enhancedProperties;
        private readonly SidedefControls frontcontrols;
        private readonly SidedefControls backcontrols;
        private readonly KeyValuePair<CheckBox, int>[] activationflags;
		
		// Constructor
		public LinedefEditForm()
		{
			// Initialize
			InitializeComponent();
			// Fit the selector to the actual scaled browse button position.
			action.Width = Math.Max(1, browseaction.Left - action.Left - browseaction.Margin.Left);
			
			// Fill flags list
			foreach(KeyValuePair<string, string> lf in General.Map.Config.LinedefFlags)
				flags.Add(lf.Value, lf.Key);

			// Fill actions list
			action.AddInfo(General.Map.Config.SortedLinedefActions.ToArray());

			// Keep the controls for each side together and initialize their image selectors.
			frontcontrols = new SidedefControls(true, frontside, fronthigh, frontmid, frontlow,
				frontsector, frontoffsetx, frontoffsety);
			backcontrols = new SidedefControls(false, backside, backhigh, backmid, backlow,
				backsector, backoffsetx, backoffsety);
			frontcontrols.Initialize();
			backcontrols.Initialize();

            // Native Doom 64 activation bits, in the existing checkbox order.
            activationflags = new KeyValuePair<CheckBox, int>[]
            {
                new KeyValuePair<CheckBox, int>(activationtypered, 512),
                new KeyValuePair<CheckBox, int>(activationtypeblue, 1024),
                new KeyValuePair<CheckBox, int>(activationtypeyellow, 2048),
                new KeyValuePair<CheckBox, int>(activationtypecross, 4096),
                new KeyValuePair<CheckBox, int>(activationtypeshoot, 8192),
                new KeyValuePair<CheckBox, int>(activationtypeuse, 16384),
                new KeyValuePair<CheckBox, int>(activationtyperepeat, 32768)
            };

			// Arrange panels
			actiongroup.Height = Math.Max(action.Bottom, browseaction.Bottom) + 10 + (actiongroup.Width - actiongroup.ClientRectangle.Width);
			

			// Settings group: the flags checkboxes are laid out column by column, so make the
			// group just tall enough for them to be split evenly over the columns
			if(flags.Checkboxes.Count > 0)
			{
				int boxheight = 0;
				foreach(CheckBox c in flags.Checkboxes) boxheight = Math.Max(boxheight, c.Height);
				int rows = (int)Math.Ceiling((float)flags.Checkboxes.Count / (float)flags.Columns);
				int flagsheight = rows * (boxheight + 1) + 2;
				int padding = settingsgroup.Height - (flags.Top + flags.Height);
				settingsgroup.Height = flags.Top + flagsheight + padding;
				flags.Height = flagsheight;
			}

			// Left column: settings on top, then switch setup, then activation type (Doom 64)
			int gap = settingsgroup.Margin.Bottom + switchsetupbox.Margin.Top;
			switchsetupbox.Top = settingsgroup.Bottom + gap;
			int leftbottom = switchsetupbox.Bottom;

			// villsa
			this.activationtype.Show();
			activationtype.Top = leftbottom + gap;
			leftbottom = activationtype.Bottom;

			// Right column: sidedefs on top, then action and identification
			actiongroup.Top = splitter.Bottom + gap;
			int rightbottom = actiongroup.Bottom;
			idgroup.Top = rightbottom + gap;
			rightbottom = idgroup.Bottom;

			// Size the dialog to fit the taller column (first, since the buttons are
			// anchored to the bottom) and then place the buttons below the columns
			int contentbottom = Math.Max(leftbottom, rightbottom);
			this.ClientSize = new Size(this.ClientSize.Width, contentbottom + 10 + cancel.Height + 10);
			cancel.Top = apply.Top = this.ClientSize.Height - 10 - cancel.Height;
		}

		// Both sidedefs use the same controls and edit rules. Keep a separate set of
		// control references for each side, including the linedef attachment direction.
		private sealed class SidedefControls
		{
			private readonly bool isfront;
			private readonly CheckBox present;
			private readonly TextureSelectorControl high, middle, low;
			private readonly ButtonsNumericTextbox sector, offsetx, offsety;

			public SidedefControls(bool isfront, CheckBox present, TextureSelectorControl high,
				TextureSelectorControl middle, TextureSelectorControl low,
				ButtonsNumericTextbox sector, ButtonsNumericTextbox offsetx, ButtonsNumericTextbox offsety)
			{
				this.isfront = isfront;
				this.present = present;
				this.high = high;
				this.middle = middle;
				this.low = low;
				this.sector = sector;
				this.offsetx = offsetx;
				this.offsety = offsety;
			}

			private Sidedef GetSide(Linedef line)
			{
				return isfront ? line.Front : line.Back;
			}

			public void Initialize()
			{
				high.Initialize();
				middle.Initialize();
				low.Initialize();
			}

			public void LoadPresence(Linedef line)
			{
				present.Checked = (GetSide(line) != null);
			}

			public void LoadSettings(Linedef line)
			{
				Sidedef side = GetSide(line);
				if(side == null) return;

				high.TextureName = side.HighTexture;
				middle.TextureName = side.MiddleTexture;
				low.TextureName = side.LowTexture;
				high.Required = side.HighRequired();
				middle.Required = side.MiddleRequired();
				low.Required = side.LowRequired();
				sector.Text = side.Sector.Index.ToString();
				offsetx.Text = side.OffsetX.ToString();
				offsety.Text = side.OffsetY.ToString();
			}

			public void ComparePresence(Linedef line)
			{
				if((GetSide(line) != null) != present.Checked)
				{
					present.ThreeState = true;
					present.CheckState = CheckState.Indeterminate;
					present.AutoCheck = false;
				}
			}

			public void CompareSettings(Linedef line)
			{
				Sidedef side = GetSide(line);
				if(side == null) return;

				if(high.TextureName != side.HighTexture) high.TextureName = "";
				if(middle.TextureName != side.MiddleTexture) middle.TextureName = "";
				if(low.TextureName != side.LowTexture) low.TextureName = "";
				if(high.Required != side.HighRequired()) high.Required = false;
				if(middle.Required != side.MiddleRequired()) middle.Required = false;
				if(low.Required != side.LowRequired()) low.Required = false;
				if(sector.Text != side.Sector.Index.ToString()) sector.Text = "";
				if(offsetx.Text != side.OffsetX.ToString()) offsetx.Text = "";
				if(offsety.Text != side.OffsetY.ToString()) offsety.Text = "";
			}

			public void RefreshImages()
			{
				high.Refresh();
				middle.Refresh();
				low.Refresh();
			}

			public bool HasInvalidOffsets(int min, int max)
			{
				int x = offsetx.GetResult(0);
				if(x < min || x > max) return true;
				int y = offsety.GetResult(0);
				return y < min || y > max;
			}

			private int GetSectorIndex(Sidedef side)
			{
				return sector.GetResult(side == null ? -1 : side.Sector.Index);
			}

			public bool ReferencesVirtualFlat(Linedef line)
			{
				int index = GetSectorIndex(GetSide(line));
				Sector target = index >= 0 ? General.Map.Map.GetSectorByIndex(index) : null;
				return present.CheckState == CheckState.Checked && target != null && target.HasVirtualFlat;
			}

			public void Apply(Linedef line)
			{
				Sidedef side = GetSide(line);
				if(side != null && present.CheckState == CheckState.Unchecked)
				{
					side.Dispose();
					return;
				}

				// Mixed presence must not create, remove, or change any sidedefs.
				if(present.CheckState != CheckState.Checked) return;

				int index = GetSectorIndex(side);
				if(index < 0 || index >= General.Map.Map.Sectors.Count) return;

				Sector target = General.Map.Map.GetSectorByIndex(index);
				if(target == null) target = General.Map.Map.CreateSector();
				if(target == null) return;

				if(side == null)
				{
					General.Map.Map.CreateSidedef(line, isfront, target);
					side = GetSide(line);
				}
				if(side == null) return;

				if(side.Sector != target) side.SetSector(target);

				int min = General.Map.FormatInterface.MinTextureOffset;
				int max = General.Map.FormatInterface.MaxTextureOffset;
				side.OffsetX = General.Clamp(offsetx.GetResult(side.OffsetX), min, max);
				side.OffsetY = General.Clamp(offsety.GetResult(side.OffsetY), min, max);
				side.SetTextureHigh(high.GetResult(side.HighTexture));
				side.SetTextureMid(middle.GetResult(side.MiddleTexture));
				side.SetTextureLow(low.GetResult(side.LowTexture));
			}
		}

        // villsa 9/12/11 (rewritten styd: corrected against DOOM64-RE - see
        // P_ChangeSwitchTexture in p_switch.c and R_WallPrep in r_phase3.c)
        private void SwitchTextureMask(Linedef l)
        {
            int texture, display;
            GetSwitchChoice(l, out texture, out display);

            if (texture == 1) chkSwitchTextureUpper.Checked = true;       // ML_SWITCHX02 alone ("Top")
            else if (texture == 2) chkSwitchTextureLower.Checked = true;  // ML_SWITCHX04 alone ("Bot")
            else if (texture == 3) chkSwitchTextureMiddle.Checked = true; // both ("Mid")

            if (display == 1) chkSwitchDisplayUpper.Checked = true;       // ML_SWITCHX08 alone
            else if (display == 2) chkSwitchDisplayLower.Checked = true;  // ML_CHECKFLOORHEIGHT alone
            else if (display == 3) chkSwitchDisplayMiddle.Checked = true; // both
        }

        // villsa 9/12/11 (rewritten styd: corrected against DOOM64-RE - see
        // P_ChangeSwitchTexture in p_switch.c and R_WallPrep in r_phase3.c)
        private void SetSwitchMask(Linedef l)
        {

            // styd: if any of the 6 switch checkboxes is still in its "mixed / untouched"
            // indeterminate state (multi-selection differs and the user didn't touch this
            // group), leave this linedef's SwitchMask exactly as it was instead of
            // clobbering it. This replaces the old ".Enabled == false" guard that used to
            // block Switch Setup entirely for multi-selection.
            if (chkSwitchTextureUpper.CheckState == CheckState.Indeterminate ||
                chkSwitchTextureMiddle.CheckState == CheckState.Indeterminate ||
                chkSwitchTextureLower.CheckState == CheckState.Indeterminate ||
                chkSwitchDisplayUpper.CheckState == CheckState.Indeterminate ||
                chkSwitchDisplayMiddle.CheckState == CheckState.Indeterminate ||
                chkSwitchDisplayLower.CheckState == CheckState.Indeterminate)
                return;

            // styd: texture slot that carries/animates the switch graphic - confirmed
            // against SWITCHMASK()/P_ChangeSwitchTexture in DOOM64-RE (p_switch.c):
            // ML_SWITCHX02 alone = Top, ML_SWITCHX04 alone = Bot, both = Mid.
            int texbits = 0;
            if (chkSwitchTextureUpper.Checked) texbits = 0x2000;
            else if (chkSwitchTextureLower.Checked) texbits = 0x4000;
            else if (chkSwitchTextureMiddle.Checked) texbits = (0x2000 | 0x4000);

            // styd: display position of the static switch decal - confirmed against
            // R_WallPrep's 3 R_RenderSwitch call sites in DOOM64-RE (r_phase3.c), which
            // are gated purely by ML_SWITCHX08 / ML_CHECKFLOORHEIGHT, INDEPENDENTLY of
            // the texture bits above:
            //   SWITCHX08 alone        -> near the ceiling ("Upper")
            //   CHECKFLOORHEIGHT alone -> near the floor ("Lower")
            //   both                   -> near the middle ("Middle")
            //   neither                -> no decal drawn at all
            // The old code never set CHECKFLOORHEIGHT here at all, so "Middle" and
            // "Lower" either showed no switch in-game or silently collapsed to the same
            // ceiling position as "Upper".
            bool dispUpper = chkSwitchDisplayUpper.Checked;
            bool dispLower = chkSwitchDisplayLower.Checked;
            bool dispMiddle = chkSwitchDisplayMiddle.Checked;

            if (texbits != 0 && (dispUpper || dispLower || dispMiddle))
            {
                if (dispUpper || dispMiddle)
                    texbits |= 0x8000; // ML_SWITCHX08

                // styd: ML_CHECKFLOORHEIGHT (0x10000) written directly into SwitchMask,
                // same as the other 3 switch bits, instead of going through the general
                // Flags dictionary (l.SetFlag("65536", ...)). That relied on "65536"
                // being registered as a named flag in linedefflags (Doom64_misc.cfg) -
                // if that entry is missing or out of sync between the source config and
                // the actually-deployed one, ReadLinedefs() never reconstructs the
                // "65536" dictionary entry on load even though the raw bit is correctly
                // present in the WAD, so the Display choice silently reverts to "none"
                // after a save+reload. Storing it in SwitchMask removes that dependency
                // entirely - ReadLinedefs() now captures this bit with a direct test,
                // exactly like it already does for the other 3.
                if (dispLower || dispMiddle)
                    texbits |= 0x10000; // ML_CHECKFLOORHEIGHT

                l.SwitchMask = texbits;
            }
            else
            {
                l.SwitchMask = 0;
            }
        }

        // styd: read-only decode, used both to seed the checkboxes (SwitchTextureMask)
        // and to compare linedefs against each other during multi-selection, without
        // mutating any UI state. texture: 0=none, 1=Upper(Top), 2=Lower(Bot), 3=Middle(Mid).
        // display: 0=none, 1=Upper(SWITCHX08 alone), 2=Lower(CHECKFLOORHEIGHT alone),
        // 3=Middle(both). Corrected against DOOM64-RE: texture from SWITCHMASK()
        // (p_switch.c), display from the independent SWITCHX08/CHECKFLOORHEIGHT pair
        // (r_phase3.c R_WallPrep) - see SetSwitchMask() above for the full reasoning.
        private void GetSwitchChoice(Linedef l, out int texture, out int display)
        {
            texture = 0;
            display = 0;

            int mask = l.SwitchMask & 0x6000;
            if (mask == 0x2000) texture = 1;
            else if (mask == 0x4000) texture = 2;
            else if (mask == 0x6000) texture = 3;

            bool switchx08 = (l.SwitchMask & 0x8000) == 0x8000;
            bool checkfloorheight = (l.SwitchMask & 0x10000) == 0x10000;

            if (switchx08 && checkfloorheight) display = 3;
            else if (switchx08) display = 1;
            else if (checkfloorheight) display = 2;
        }

        // styd: compares one linedef's boolean state for a single Switch Setup checkbox
        // against the checkbox's current (seeded) state, and marks it indeterminate on
        // mismatch - same convention as CheckActivationState() for Activation Type, so
        // only the checkboxes that actually differ across the selection turn gray;
        // the rest keep showing the first linedef's value.
        private void CheckSwitchCheckboxState(CheckBox c, bool linedefValue)
        {
            if (c.CheckState == CheckState.Indeterminate)
                return; // already flagged as mixed by an earlier linedef in this selection

            if (linedefValue != c.Checked)
            {
                c.ThreeState = true;
                c.CheckState = CheckState.Indeterminate;
            }
        }

        private void PreSetActivationFlag(CheckBox c, int flag, int mask)
        {
            if ((flag & mask) == mask)
                c.Checked = true;
        }

        private void CheckActivationState(CheckBox c, int flag, int mask)
        {
            if (((flag & mask) != mask) && c.Checked == true)
            {
                c.CheckState = CheckState.Indeterminate;
                c.ThreeState = true;
            }
        }

        private void SetActivationFlag(Linedef l, CheckBox c, int mask)
        {
            if (c.CheckState == CheckState.Checked)
                l.Activate |= mask;
            else if (c.CheckState == CheckState.Unchecked)
                l.Activate &= ~mask;
        }
		
		// This sets up the form to edit the given lines
		public void Setup(ICollection<Linedef> lines)
		{
			Linedef fl;
			
			// Keep this list
			this.lines = lines;
            if(EnhancedSurfaceEditor.Active)
                enhancedProperties = EnhancedPropertiesPanel.Attach(this, apply, lines);
			if(lines.Count > 1) this.Text = "Edit Linedefs (" + lines.Count + ")";
			else if(lines.Count == 1) this.Text = "Edit Linedef (Index: " + General.GetByIndex(lines, 0).Index + ")";

            ////////////////////////////////////////////////////////////////////////
            // Set all options to the first linedef properties
            ////////////////////////////////////////////////////////////////////////

            // styd: Switch Setup used to be entirely disabled for multi-selection
            // ("20120219 villsa - I am lazy, go away..."). It now stays usable and
            // uses the same indeterminate (mixed) tri-state as the rest of the form -
            // see the "for all lines" loop below and SetSwitchMask().
            chkSwitchTextureLower.Enabled = true;
            chkSwitchTextureMiddle.Enabled = true;
            chkSwitchTextureUpper.Enabled = true;
            chkSwitchDisplayLower.Enabled = true;
            chkSwitchDisplayMiddle.Enabled = true;
            chkSwitchDisplayUpper.Enabled = true;

            // Get first line
            fl = General.GetByIndex(lines, 0);
			
			// Flags
			foreach(CheckBox c in flags.Checkboxes)
				if(fl.Flags.ContainsKey(c.Tag.ToString())) c.Checked = fl.Flags[c.Tag.ToString()];
			
            // Action/tags
            action.Value = fl.Action;
            tag.Text = fl.Tag.ToString();

            // styd: seed the Switch Setup checkboxes from the first selected linedef -
            // the "for all lines" loop below then compares each checkbox independently
            // (CheckSwitchCheckboxState) against this seeded state, same convention as
            // Activation Type.
            SwitchTextureMask(fl);

            // Front and back presence, then the sidedef settings
            frontcontrols.LoadPresence(fl);
            backcontrols.LoadPresence(fl);
            frontcontrols.LoadSettings(fl);
            backcontrols.LoadSettings(fl);

			////////////////////////////////////////////////////////////////////////
			// Now go for all lines and change the options when a setting is different
			////////////////////////////////////////////////////////////////////////

			// Go for all lines
			foreach(Linedef l in lines)
			{
				// Flags
				foreach(CheckBox c in flags.Checkboxes)
				{
					if(l.Flags.ContainsKey(c.Tag.ToString()))
					{
						if(l.Flags[c.Tag.ToString()] != c.Checked)
						{
							c.ThreeState = true;
							c.CheckState = CheckState.Indeterminate;
						}
					}
				}

				// Activations

                // villsa
                if (l.Activate > 0)
                {
                    // 20120219 villsa
                    foreach(KeyValuePair<CheckBox, int> flag in activationflags)
                        PreSetActivationFlag(flag.Key, l.Activate, flag.Value);
                }

                // styd: multi-selection support - compare each Switch Setup checkbox
                // independently against this linedef, same convention as Activation
                // Type (CheckActivationState) and the general Flags list: only the
                // checkboxes that actually differ across the selection turn
                // indeterminate (gray), the rest keep showing the first linedef's
                // value in plain white/unchecked.
                int ltexture, ldisplay;
                GetSwitchChoice(l, out ltexture, out ldisplay);
                CheckSwitchCheckboxState(chkSwitchTextureUpper, ltexture == 1);
                CheckSwitchCheckboxState(chkSwitchTextureLower, ltexture == 2);
                CheckSwitchCheckboxState(chkSwitchTextureMiddle, ltexture == 3);
                CheckSwitchCheckboxState(chkSwitchDisplayUpper, ldisplay == 1);
                CheckSwitchCheckboxState(chkSwitchDisplayLower, ldisplay == 2);
                CheckSwitchCheckboxState(chkSwitchDisplayMiddle, ldisplay == 3);

				// Action/tags
				if(l.Action != action.Value) action.Empty = true;
				if(l.Tag.ToString() != tag.Text) tag.Text = "";
				
				// Mark mixed presence and properties independently for both sides.
				frontcontrols.ComparePresence(l);
				backcontrols.ComparePresence(l);
				frontcontrols.CompareSettings(l);
				backcontrols.CompareSettings(l);
			}

            foreach (Linedef l in lines)
            {
                // 20120219 villsa
                foreach(KeyValuePair<CheckBox, int> flag in activationflags)
                    CheckActivationState(flag.Key, l.Activate, flag.Value);
            }
			
			// Refresh controls so that they show their image (back first, as before).
			backcontrols.RefreshImages();
			frontcontrols.RefreshImages();
		}
		
		// Front side (un)checked
		private void frontside_CheckStateChanged(object sender, EventArgs e)
		{
			// Enable/disable panel
			// NOTE: Also enabled when checkbox is grayed!
			frontgroup.Enabled = (frontside.CheckState != CheckState.Unchecked);
		}

		// Back side (un)checked
		private void backside_CheckStateChanged(object sender, EventArgs e)
		{
			// Enable/disable panel
			// NOTE: Also enabled when checkbox is grayed!
			backgroup.Enabled = (backside.CheckState != CheckState.Unchecked);
		}

		// This selects all text in a textbox
		private void SelectAllText(object sender, EventArgs e)
		{
			(sender as TextBox).SelectAll();
		}

		// Apply clicked
		private void apply_Click(object sender, EventArgs e)
		{
			string undodesc = "linedef";
			
			// Verify the tag
			if(((tag.GetResult(0) < General.Map.FormatInterface.MinTag) || (tag.GetResult(0) > General.Map.FormatInterface.MaxTag)))
			{
				General.ShowWarningMessage("Linedef tag must be between " + General.Map.FormatInterface.MinTag + " and " + General.Map.FormatInterface.MaxTag + ".", MessageBoxButtons.OK);
				return;
			}
			
			// Verify the action
			if((action.Value < General.Map.FormatInterface.MinAction) || (action.Value > General.Map.FormatInterface.MaxAction))
			{
				General.ShowWarningMessage("Linedef action must be between " + General.Map.FormatInterface.MinAction + " and " + General.Map.FormatInterface.MaxAction + ".", MessageBoxButtons.OK);
				return;
			}
			
			// Verify texture offsets
			int minoffset = General.Map.FormatInterface.MinTextureOffset;
			int maxoffset = General.Map.FormatInterface.MaxTextureOffset;
			if(backcontrols.HasInvalidOffsets(minoffset, maxoffset) || frontcontrols.HasInvalidOffsets(minoffset, maxoffset))
			{
				General.ShowWarningMessage("Texture offset must be between " + General.Map.FormatInterface.MinTextureOffset + " and " + General.Map.FormatInterface.MaxTextureOffset + ".", MessageBoxButtons.OK);
				return;
			}
			
            foreach(Linedef l in lines)
            {
                if(frontcontrols.ReferencesVirtualFlat(l) || backcontrols.ReferencesVirtualFlat(l))
                {
                    General.ShowWarningMessage("A virtual false-flat donor cannot be assigned to a linedef.", MessageBoxButtons.OK);
                    return;
                }
            }

			// Make undo
			if(lines.Count > 1) undodesc = lines.Count + " linedefs";
			General.Map.UndoRedo.CreateUndo("Edit " + undodesc);
			
			// Go for all the lines
			foreach(Linedef l in lines)
			{
				// Apply all flags
				foreach(CheckBox c in flags.Checkboxes)
				{
					if(c.CheckState == CheckState.Checked) l.SetFlag(c.Tag.ToString(), true);
					else if(c.CheckState == CheckState.Unchecked) l.SetFlag(c.Tag.ToString(), false);
				}
				
                l.Activate -= (l.Activate & 511);
                foreach(KeyValuePair<CheckBox, int> flag in activationflags)
                    SetActivationFlag(l, flag.Key, flag.Value);

                SetSwitchMask(l);
				
				// Action/tags
				l.Tag = General.Clamp(tag.GetResult(l.Tag), General.Map.FormatInterface.MinTag, General.Map.FormatInterface.MaxTag);
				if(!action.Empty) l.Action = action.Value;
				
				// Apply the sides in the original order.
				frontcontrols.Apply(l);
				backcontrols.Apply(l);
			}


			// Update the used textures
			General.Map.Data.UpdateUsedTextures();
			
			// Done
			if(enhancedProperties != null) enhancedProperties.Apply();
            General.Map.IsChanged = true;
			this.DialogResult = DialogResult.OK;
			this.Close();
		}

		// Cancel clicked
		private void cancel_Click(object sender, EventArgs e)
		{
			// Be gone
			this.DialogResult = DialogResult.Cancel;
			this.Close();
		}

		// This finds a new (unused) tag
		private void newtag_Click(object sender, EventArgs e)
		{
			tag.Text = General.Map.Map.GetNewTag().ToString();
		}

		// Browse Action clicked
		private void browseaction_Click(object sender, EventArgs e)
		{
			action.Value = ActionBrowserForm.BrowseAction(this, action.Value);
		}

		// Help!
		private void LinedefEditForm_HelpRequested(object sender, HelpEventArgs hlpevent)
		{
			General.ShowHelp("w_linedefedit.html");
			hlpevent.Handled = true;
		}

        // Only a definitely checked choice clears its siblings. In WinForms,
        // .Checked is also true for an indeterminate (mixed selection) checkbox.
        private static void CheckExclusiveSwitchChoice(CheckBox choice, CheckBox first, CheckBox second)
        {
            if(choice.CheckState == CheckState.Checked)
            {
                first.Checked = false;
                second.Checked = false;
            }
        }

        private void chkSwitchDisplayUpper_CheckedChanged_1(object sender, EventArgs e)
        {
            CheckExclusiveSwitchChoice(chkSwitchDisplayUpper, chkSwitchDisplayLower, chkSwitchDisplayMiddle);
        }

        private void chkSwitchDisplayMiddle_CheckedChanged_1(object sender, EventArgs e)
        {
            CheckExclusiveSwitchChoice(chkSwitchDisplayMiddle, chkSwitchDisplayLower, chkSwitchDisplayUpper);
        }

        private void chkSwitchDisplayLower_CheckedChanged_1(object sender, EventArgs e)
        {
            CheckExclusiveSwitchChoice(chkSwitchDisplayLower, chkSwitchDisplayUpper, chkSwitchDisplayMiddle);
        }

        private void chkSwitchTextureUpper_CheckedChanged_1(object sender, EventArgs e)
        {
            CheckExclusiveSwitchChoice(chkSwitchTextureUpper, chkSwitchTextureLower, chkSwitchTextureMiddle);
        }

        private void chkSwitchTextureMiddle_CheckedChanged_1(object sender, EventArgs e)
        {
            CheckExclusiveSwitchChoice(chkSwitchTextureMiddle, chkSwitchTextureLower, chkSwitchTextureUpper);
        }

        private void chkSwitchTextureLower_CheckedChanged_1(object sender, EventArgs e)
        {
            CheckExclusiveSwitchChoice(chkSwitchTextureLower, chkSwitchTextureUpper, chkSwitchTextureMiddle);
        }
	}
}
