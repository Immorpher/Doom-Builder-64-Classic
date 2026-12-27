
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
using SlimDX.Direct3D9;
using SlimDX;
using CodeImp.DoomBuilder.Geometry;
using System.Drawing.Imaging;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Rendering;

#endregion

namespace CodeImp.DoomBuilder.VisualModes
{
	// 
	// What kind of surface a visual geometry is, for the Doom 64 texture scrolling.
	// 
	public enum ScrollSurface
	{
		// Does not scroll.
		None,

		// Part of a wall (scrolled by the flags of the line).
		Wall,

		// Sector floor (scrolled by the flags of the sector).
		Floor,

		// Sector ceiling (scrolled by the flags of the sector).
		Ceiling,

		// Switch decal on a wall (moves up and down with the vertical scrolling of the wall).
		Switch
	}

	public abstract class VisualGeometry : IVisualPickable, IComparable<VisualGeometry>
	{
		#region ================== Variables

		// Texture
		private ImageData texture;
		
		// Vertices
		private WorldVertex[] vertices;
		private int triangles;

		// Desired modulate color
		private PixelColor modulatecolor;
		private Color4 modcolor4;
		
		// Selected?
		protected bool selected;
		
		// Elements that this geometry is bound to
		// Only the sector is required, sidedef is only for walls
		private VisualSector sector;
		private Sidedef sidedef;

		// 
		// Absolute intersecting coordinates are set during object picking. This is not set if the geometry is not bound to a sidedef.
		// 
		protected Vector3D pickintersect;

		// 
		// Distance unit along the object picking ray is set during object picking. (0.0 is at camera, 1.0f is at far plane) This is not set if the geometry is not bound to a sidedef.
		// 
		protected float pickrayu;
		
		// Rendering
		private int renderpass = (int)RenderPass.Solid;
		private bool pickonly;
		
		// Sector buffer info
		private int vertexoffset;
		
		#endregion

		#region ================== Properties
		
		// Internal properties
		internal WorldVertex[] Vertices { get { return vertices; } }
		internal int VertexOffset { get { return vertexoffset; } set { vertexoffset = value; } }
		internal int Triangles { get { return triangles; } }
		internal int RenderPassInt { get { return renderpass; } }
		internal Color4 ModColor4 { get { return modcolor4; } }

		// 
		// Render pass in which this geometry must be rendered. Default is Solid.
		// 
		public RenderPass RenderPass { get { return (RenderPass)renderpass; } set { renderpass = (int)value; } }

		// 
		// When set, this geometry takes part in object picking (so it can be targeted and selected) but is not
		// drawn, except while it is highlighted or selected. Used for Doom 64 "BLANK" wall parts, which the
		// engine never draws.
		// 
		public bool PickOnly { get { return pickonly; } set { pickonly = value; } }

		// 
		// Image to use as texture on this geometry.
		// 
		public ImageData Texture { get { return texture; } set { texture = value; } }

		// 
		// Color to modulate the texture pixels with.
		// 
		public PixelColor ModulateColor { get { return modulatecolor; } set { modcolor4 = value.ToColorValue(); modulatecolor = value; } }

		// 
		// Returns the VisualSector this geometry has been added to.
		// 
		public VisualSector Sector { get { return sector; } internal set { sector = value; } }
		
		// 
		// Returns the Sidedef that this geometry is created for. Null for geometry that is sector-wide.
		// 
		public Sidedef Sidedef { get { return sidedef; } }

		// 
		// Adds line segments (pairs of vertices, with the color in the vertex color) to draw over this geometry
		// while it is pick-only. The renderer draws them as a thin wireframe so that invisible geometry can be seen.
		// 
		public virtual void AppendWireframe(List<WorldVertex> lines) { }

        // Optional edit handles, separate from full-face selection highlighting.
        public virtual void AppendEditWireframe(List<WorldVertex> lines, bool highlighted, bool showSelection) { }
        public virtual bool HighlightFace { get { return true; } }

		// 
		// Selected or not? This is only used by the core to determine what color to draw it with.
		// 
		public bool Selected { get { return selected; } set { selected = value; } }

		// 
		// The kind of surface this geometry is, which decides how it is affected by the Doom 64 scroll flags.
		// Geometry that belongs to a sidedef is a wall by default, floors and ceilings override this.
		// 
		public virtual ScrollSurface ScrollKind { get { return (sidedef != null) ? ScrollSurface.Wall : ScrollSurface.None; } }

		// Render-only surfaces may obtain their material from a different sector.
		// Visibility, picking and vertex buffers still belong to the real sector.
		public virtual Sector ScrollSector { get { return sector == null ? null : sector.Sector; } }
		// Native scrolling updates only the front sidedef. Render-only walls may use a donor.
		public virtual Linedef ScrollWallLine { get { return sidedef != null && sidedef.IsFront ? sidedef.Line : null; } }
		public virtual Sector GlowSector { get { return sector == null ? null : sector.Sector; } }
		public virtual Linedef TextureFlagsLine { get { return sidedef == null ? null : sidedef.Line; } }
		public virtual float RenderDepthBias { get { return 0.0f; } }
		public virtual float RenderSlopeScaleDepthBias { get { return 0.0f; } }

		#endregion

		#region ================== Constructor / Destructor
		
		// 
		// This creates sector-global visual geometry. This geometry is always visible when any of the sector is visible.
		// 
		public VisualGeometry(VisualSector vs)
		{
			this.sector = vs;
			this.ModulateColor = new PixelColor(255, 255, 255, 255);
		}

		// 
		// This creates visual geometry that is bound to a sidedef. This geometry is only visible when the sidedef is visible. It is automatically back-face culled during rendering and automatically XY intersection tested as well as back-face culled during object picking.
		// 
		// <param name="sd"></param>
		public VisualGeometry(VisualSector vs, Sidedef sd)
		{
			this.sector = vs;
			this.sidedef = sd;
			this.ModulateColor = new PixelColor(255, 255, 255, 255);
		}

		#endregion

		#region ================== Methods
		
		// This sets the vertices for this geometry
		protected void SetVertices(ICollection<WorldVertex> verts)
		{
			// Copy vertices
			vertices = new WorldVertex[verts.Count];
			verts.CopyTo(vertices, 0);
			triangles = vertices.Length / 3;
			if(sector != null) sector.NeedsUpdateGeo = true;
		}
		
		// This compares for sorting by sector
		public int CompareTo(VisualGeometry other)
		{
			// Compare sectors
			return this.sector.Sector.FixedIndex - other.sector.Sector.FixedIndex;
		}

		// This keeps the results for a sidedef intersection
		internal void SetPickResults(Vector3D intersect, float u)
		{
			this.pickintersect = intersect;
			this.pickrayu = u;
		}
		
		// 
		// This is called when the geometry must be tested for line intersection. This should reject
		// as fast as possible to rule out all geometry that certainly does not touch the line.
		// 
		public virtual bool PickFastReject(Vector3D from, Vector3D to, Vector3D dir)
		{
			return false;
		}
		
		// 
		// This is called when the geometry must be tested for line intersection. This should perform
		// accurate hit detection and set u_ray to the position on the ray where this hits the geometry.
		// 
		public virtual bool PickAccurate(Vector3D from, Vector3D to, Vector3D dir, ref float u_ray)
		{
			return false;
		}

		#endregion
	}
}
