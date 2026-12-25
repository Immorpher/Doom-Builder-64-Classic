	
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
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows.Forms;
using System.IO;
using System.Reflection;
using System.Drawing;
using System.ComponentModel;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Geometry;
using System.Drawing.Imaging;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.VisualModes;
using CodeImp.DoomBuilder.Windows;

#endregion

namespace CodeImp.DoomBuilder.BuilderModes
{
	internal sealed class VisualFloor : BaseVisualGeometrySector, ILiquidLayer
	{
		#region ================== Constants

		#endregion

		#region ================== Variables
		
		#endregion

		#region ================== Properties

		#endregion

		#region ================== Properties

		// Floors scroll with the flags of the sector
		public override ScrollSurface ScrollKind { get { return ScrollSurface.Floor; } }

		// A liquid floor draws the floor flat as the translucent top layer
		public int LiquidLayer { get { return TextureScroll.IsLiquid(Sector.Sector) ? 2 : 0; } }

		#endregion

		#region ================== Constructor / Setup

		// Constructor
		public VisualFloor(BaseVisualMode mode, VisualSector vs) : base(mode, vs)
		{
			// We have no destructor
			GC.SuppressFinalize(this);
		}

		// This builds the geometry. Returns false when no geometry created.
		public override bool Setup()
		{
			Sector s = base.Sector.Sector;
            //int brightness = mode.CalculateBrightness(s.Brightness);
            int brightness = s.FloorColor.GetColor();
			
			// Load floor texture
			base.Texture = General.Map.Data.GetFlatImage(s.LongFloorTexture);
			if(base.Texture == null)
			{
				base.Texture = General.Map.Data.MissingTexture3D;
				setuponloadedtexture = s.LongFloorTexture;
			}
			else
			{
				if(!base.Texture.IsImageLoaded)
					setuponloadedtexture = s.LongFloorTexture;
			}
			
			// A liquid floor draws this flat as a translucent layer (alpha 160 of 255) over the flat after it.
			// The translucent layer is only used when that opaque bottom layer exists. When there is none (the flat
			// is the last one in the texture list, a custom flat, or the index is unknown) the floor must stay
			// solid, otherwise it can be seen through (the game never shows the void below a floor).
			bool liquid = !IsHiddenEnhancedFlat(s, s.FloorTexture) && TextureScroll.IsLiquid(s) && (TextureScroll.GetLiquidBaseName(s) != null);
			if(liquid)
			{
				brightness = (160 << 24) | (brightness & 0x00FFFFFF);
				base.RenderPass = RenderPass.Alpha;
			}
			else
			{
				// Flats with transparent pixels (grates) must show what is behind them
				base.RenderPass = GetFlatRenderPass(base.Texture);
			}

			// A sky is never drawn as a plane by the engine, so keep it for picking only
			base.PickOnly = IsSkyFlat(s.FloorTexture) || IsBlankFlat(s.FloorTexture) || IsHiddenEnhancedFlat(s, s.FloorTexture);
			if(base.PickOnly) brightness = (brightness & 0x00FFFFFF) | (PICKONLY_ALPHA << 24);

            bool scaled = base.Texture.IsImageLoaded && !General.Map.FormatInterface.InDoom64Mode;
            bool built = BuildPlaneVertices(s, brightness, s.FloorHeight,
                scaled ? base.Texture.ScaledWidth : 64f,
                scaled ? base.Texture.ScaledHeight : 64f, false);
            if(base.Sector.LiquidBase != null) base.Sector.LiquidBase.Setup();
            return built;
		}
		
		#endregion
		
		#region ================== Methods
		
		// Paste texture
		public override void OnPasteTexture()
		{
			if(BuilderPlug.Me.CopiedFlat != null)
			{
				mode.CreateUndo("Paste floor " + BuilderPlug.Me.CopiedFlat);
				mode.SetActionResult("Pasted flat " + BuilderPlug.Me.CopiedFlat + " on floor.");
				SetTexture(BuilderPlug.Me.CopiedFlat);
				this.Setup();
			}
		}

		// A pick-only (sky) floor is shown as the outline of the sector
		public override void AppendWireframe(List<WorldVertex> lines)
		{
			if(PickOnly) VisualWireframe.AddSectorOutline(lines, Sector.Sector, (float)Sector.Sector.FloorHeight);
		}

		// This changes the height
		protected override void ChangeHeight(int amount)
		{
            if(mode.ClaimEnhancedEdit(Sector.Sector, EnhancedEditTarget.FloorHeight) == 0) return;
			mode.CreateUndo("Change floor height", UndoGroup.FloorHeightChange, this.Sector.Sector.FixedIndex);
			this.Sector.Sector.FloorHeight += amount;
			mode.SetActionResult("Changed floor height to " + Sector.Sector.FloorHeight + ".");
		}

		// This performs a fast test in object picking
		public override bool PickFastReject(Vector3D from, Vector3D to, Vector3D dir)
		{
			float planez = (float)Sector.Sector.FloorHeight;
			
			// Check if line crosses the z height
			if((from.z > planez) && (to.z < planez))
			{
				// Calculate intersection point using the z height
				pickrayu = (planez - from.z) / (to.z - from.z);
				pickintersect = from + (to - from) * pickrayu;
				
				// Intersection point within bbox?
				RectangleF bbox = Sector.Sector.BBox;
				return ((pickintersect.x >= bbox.Left) && (pickintersect.x <= bbox.Right) &&
				        (pickintersect.y >= bbox.Top) && (pickintersect.y <= bbox.Bottom));
			}
			else
			{
				// Not even crossing the z height (or not in the right direction)
				return false;
			}
		}
		
		// This performs an accurate test for object picking
		public override bool PickAccurate(Vector3D from, Vector3D to, Vector3D dir, ref float u_ray)
		{
			u_ray = pickrayu;
			
			// Check on which side of the nearest sidedef we are
			Sidedef sd = MapSet.NearestSidedef(Sector.Sector.Sidedefs, pickintersect);
			float side = sd.Line.SideOfLine(pickintersect);
			return (((side <= 0.0f) && sd.IsFront) || ((side > 0.0f) && !sd.IsFront));
		}
		
		// Return texture name
		public override string GetTextureName()
		{
			return this.Sector.Sector.FloorTexture;
		}

		// This changes the texture
		protected override void SetTexture(string texturename)
		{
			this.Sector.Sector.SetFloorTexture(texturename);
			General.Map.Data.UpdateUsedTextures();
			this.Setup();
		}
		
		#endregion
	}
}
