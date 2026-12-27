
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
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Windows;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.VisualModes;
using System.Drawing;

#endregion

namespace CodeImp.DoomBuilder.BuilderModes
{
	internal abstract class BaseVisualGeometrySidedef : VisualGeometry, IVisualEventReceiver
	{
		#region ================== Constants
		
		private const float DRAG_ANGLE_TOLERANCE = 0.06f;
		
		// Vertex alpha (0-255) of the glow on pick-only (BLANK) wall parts
		protected const int PICKONLY_ALPHA = 0x70;
		
		#endregion

		#region ================== Variables

		protected BaseVisualMode mode;

		protected float top;
		protected float bottom;
		protected long setuponloadedtexture;
		
		// UV dragging
		private float dragstartanglexy;
		private float dragstartanglez;
		private Vector3D dragorigin;
		private Vector3D deltaxy;
		private Vector3D deltaz;
		private int startoffsetx;
		private int startoffsety;
		protected bool uvdragging;
		private int prevoffsetx;		// We have to provide delta offsets, but I don't
		private int prevoffsety;		// want to calculate with delta offsets to prevent
										// inaccuracy in the dragging.
		// Undo/redo
		private int undoticket;
		
		#endregion
		
		#region ================== Properties
		
		public bool IsDraggingUV { get { return uvdragging; } }
		new public BaseVisualSector Sector { get { return (BaseVisualSector)base.Sector; } }
		
		#endregion
		
		#region ================== Constructor / Destructor
		
		// Constructor for sidedefs
		public BaseVisualGeometrySidedef(BaseVisualMode mode, VisualSector vs, Sidedef sd) : base(vs, sd)
		{
			this.mode = mode;
			this.deltaz = new Vector3D(0.0f, 0.0f, 1.0f);
			this.deltaxy = (sd.Line.End.Position - sd.Line.Start.Position) * sd.Line.LengthInv;
			if(!sd.IsFront) this.deltaxy = -this.deltaxy;
		}
		
		#endregion

		#region ================== Methods

		// Doom 64 never draws the "BLANK" texture (texture index 1) on a wall part, see R_RenderWall
		// in the Doom 64 engine. The part is simply left see-through. Every other texture on an upper
		// or lower part is drawn fully opaque (no transparency). Upper and lower parts keep their geometry
		// as pick-only so they can still be targeted and selected; middle parts are not generated at all.
		protected bool HiddenByNoBsp
        {
            get { return EnhancedSurfaceEditor.Active && Sidedef.Line.EnhancedNoBsp; }
        }

        protected static bool IsBlankTexture(string texturename)
		{
			return General.Map.FormatInterface.InDoom64Mode &&
				   !string.IsNullOrEmpty(texturename) &&
				   string.Equals(texturename, "BLANK", StringComparison.OrdinalIgnoreCase);
		}

		// The Doom 64 engine does not draw an upper wall part when the ceiling of the sector behind it is a sky
		// (R_WallPrep checks backsector->ceilingpic != -1). The part is kept as pick-only so it can still be selected.
		protected bool IsUpperHiddenBySky()
		{
			return (Sidedef.Other != null) && General.Map.IsSkyFlat(Sidedef.Other.Sector.CeilTexture);
		}

		// Pick-only wall parts are shown as a rectangular frame along the linedef
		public override void AppendWireframe(List<WorldVertex> lines)
		{
			if(PickOnly && (Sidedef != null)) VisualWireframe.AddWallFrame(lines, Sidedef.Line, bottom, top);
		}

		// This performs a fast test in object picking
		public override bool PickFastReject(Vector3D from, Vector3D to, Vector3D dir)
		{
			// Check if intersection point is between top and bottom
			return (pickintersect.z >= bottom) && (pickintersect.z <= top);
		}

		// This performs an accurate test for object picking
		public override bool PickAccurate(Vector3D from, Vector3D to, Vector3D dir, ref float u_ray)
		{
			// The fast reject pass is already as accurate as it gets,
			// so we just return the intersection distance here
			u_ray = pickrayu;
			return true;
		}
		
		#endregion

		#region ================== Events
		
		// Unused
		public virtual void OnEditBegin() { }
		protected virtual void SetTexture(string texturename) { }
		public abstract bool Setup();
		
		// Insert middle texture
		public virtual void OnInsert()
		{
			// No middle texture yet?
			if(!Sidedef.MiddleRequired() && (string.IsNullOrEmpty(Sidedef.MiddleTexture) || (Sidedef.MiddleTexture[0] == '-')))
			{
				// Make it now
				mode.CreateUndo("Create middle texture");
				mode.SetActionResult("Created middle texture.");
				General.Settings.FindDefaultDrawSettings();
				Sidedef.SetTextureMid(General.Settings.DefaultTexture);

				// Update
				Sector.Changed = true;
				
				// Other side as well
				if(string.IsNullOrEmpty(Sidedef.Other.MiddleTexture) || (Sidedef.Other.MiddleTexture[0] == '-'))
				{
					Sidedef.Other.SetTextureMid(General.Settings.DefaultTexture);

					// Update
					VisualSector othersector = mode.GetVisualSector(Sidedef.Other.Sector);
					if(othersector is BaseVisualSector) (othersector as BaseVisualSector).Changed = true;
				}
			}
		}

		// Delete texture
		public virtual void OnDelete()
		{
			// Remove texture
			mode.CreateUndo("Delete texture");
			mode.SetActionResult("Deleted a texture.");
			SetTexture("-");

			// Update
			Sector.Changed = true;
		}
		
		// Processing
		public virtual void OnProcess(double deltatime)
		{
			// If the texture was not loaded, but is loaded now, then re-setup geometry
			if(setuponloadedtexture != 0)
			{
				ImageData t = General.Map.Data.GetTextureImage(setuponloadedtexture);
				if(t != null)
				{
					if(t.IsImageLoaded)
					{
						setuponloadedtexture = 0;
						Setup();
					}
				}
			}
		}
		
		// Change target height
		public virtual void OnChangeTargetHeight(int amount)
		{
			switch(BuilderPlug.Me.ChangeHeightBySidedef)
			{
				// Change ceiling
				case 1:
					if(!this.Sector.Ceiling.Changed)
						this.Sector.Ceiling.OnChangeTargetHeight(amount);
					break;

				// Change floor
				case 2:
					if(!this.Sector.Floor.Changed)
						this.Sector.Floor.OnChangeTargetHeight(amount);
					break;

				// Change both
				case 3:
					if(!this.Sector.Floor.Changed)
						this.Sector.Floor.OnChangeTargetHeight(amount);
					if(!this.Sector.Ceiling.Changed)
						this.Sector.Ceiling.OnChangeTargetHeight(amount);
					break;
			}
		}
		
		// Reset texture offsets
		public virtual void OnResetTextureOffset()
		{
			mode.CreateUndo("Reset texture offsets");
			mode.SetActionResult("Texture offsets reset.");

			// Apply offsets
			Sidedef.OffsetX = 0;
			Sidedef.OffsetY = 0;

			// Update sidedef geometry
			VisualSidedefParts parts = Sector.GetSidedefParts(Sidedef);
			parts.SetupAllParts();
		}
		
		// Toggle upper-unpegged
		public virtual void OnToggleUpperUnpegged()
		{
			if(this.Sidedef.Line.IsFlagSet(General.Map.Config.UpperUnpeggedFlag))
			{
				// Remove flag
				mode.ApplyUpperUnpegged(false);
			}
			else
			{
				// Add flag
				mode.ApplyUpperUnpegged(true);
			}
		}

		// Toggle lower-unpegged
		public virtual void OnToggleLowerUnpegged()
		{
			if(this.Sidedef.Line.IsFlagSet(General.Map.Config.LowerUnpeggedFlag))
			{
				// Remove flag
				mode.ApplyLowerUnpegged(false);
			}
			else
			{
				// Add flag
				mode.ApplyLowerUnpegged(true);
			}
		}

		
		// This sets the Upper Unpegged flag
		public virtual void ApplyUpperUnpegged(bool set)
		{
			if(!set)
			{
				// Remove flag
				mode.CreateUndo("Remove upper-unpegged setting");
				mode.SetActionResult("Removed upper-unpegged setting.");
				this.Sidedef.Line.SetFlag(General.Map.Config.UpperUnpeggedFlag, false);
			}
			else
			{
				// Add flag
				mode.CreateUndo("Set upper-unpegged setting");
				mode.SetActionResult("Set upper-unpegged setting.");
				this.Sidedef.Line.SetFlag(General.Map.Config.UpperUnpeggedFlag, true);
			}

			// Update sidedef geometry
			VisualSidedefParts parts = Sector.GetSidedefParts(Sidedef);
			parts.SetupAllParts();
			
			// Update other sidedef geometry
			if(Sidedef.Other != null)
			{
				BaseVisualSector othersector = (BaseVisualSector)mode.GetVisualSector(Sidedef.Other.Sector);
				parts = othersector.GetSidedefParts(Sidedef.Other);
				parts.SetupAllParts();
			}
		}
		
		
		// This sets the Lower Unpegged flag
		public virtual void ApplyLowerUnpegged(bool set)
		{
			if(!set)
			{
				// Remove flag
				mode.CreateUndo("Remove lower-unpegged setting");
				mode.SetActionResult("Removed lower-unpegged setting.");
				this.Sidedef.Line.SetFlag(General.Map.Config.LowerUnpeggedFlag, false);
			}
			else
			{
				// Add flag
				mode.CreateUndo("Set lower-unpegged setting");
				mode.SetActionResult("Set lower-unpegged setting.");
				this.Sidedef.Line.SetFlag(General.Map.Config.LowerUnpeggedFlag, true);
			}

			// Update sidedef geometry
			VisualSidedefParts parts = Sector.GetSidedefParts(Sidedef);
			parts.SetupAllParts();

			// Update other sidedef geometry
			if(Sidedef.Other != null)
			{
				BaseVisualSector othersector = (BaseVisualSector)mode.GetVisualSector(Sidedef.Other.Sector);
				parts = othersector.GetSidedefParts(Sidedef.Other);
				parts.SetupAllParts();
			}
		}


		// Flood-fill textures
		public virtual void OnTextureFloodfill()
		{
			if(BuilderPlug.Me.CopiedTexture != null)
			{
				string oldtexture = GetTextureName();
				long oldtexturelong = Lump.MakeLongName(oldtexture);
				string newtexture = BuilderPlug.Me.CopiedTexture;
				if(newtexture != oldtexture)
				{
					mode.CreateUndo("Flood-fill textures with " + newtexture);
					mode.SetActionResult("Flood-filled textures with " + newtexture + ".");
					
					mode.Renderer.SetCrosshairBusy(true);
					General.Interface.RedrawDisplay();

					// Get the texture
					ImageData newtextureimage = General.Map.Data.GetTextureImage(newtexture);
					if(newtextureimage != null)
					{
						if(mode.IsSingleSelection)
						{
							// Clear all marks, this will align everything it can
							General.Map.Map.ClearMarkedSidedefs(false);
						}
						else
						{
							// Limit the alignment to selection only
							General.Map.Map.ClearMarkedSidedefs(true);
							List<Sidedef> sides = mode.GetSelectedSidedefs();
							foreach(Sidedef sd in sides) sd.Marked = false;
						}
						
						// Do the alignment
						Tools.FloodfillTextures(this.Sidedef, oldtexturelong, newtextureimage, false);

						// Get the changed sidedefs
						List<Sidedef> changes = General.Map.Map.GetMarkedSidedefs(true);
						foreach(Sidedef sd in changes)
						{
							// Update the parts for this sidedef!
							if(mode.VisualSectorExists(sd.Sector))
							{
								BaseVisualSector vs = (mode.GetVisualSector(sd.Sector) as BaseVisualSector);
								VisualSidedefParts parts = vs.GetSidedefParts(sd);
								parts.SetupAllParts();
							}
						}

						General.Map.Data.UpdateUsedTextures();
						mode.Renderer.SetCrosshairBusy(false);
						mode.ShowTargetInfo();
					}
				}
			}
		}
		
		// Auto-align visible wall textures using one offset per sidedef.
		public virtual void OnTextureAlign(bool alignx, bool aligny)
		{
			if(alignx) AlignTextures(true);
			if(aligny) AlignTextures(false);
		}

		private sealed class AlignmentPart
		{
			public Sidedef Side;
			public int Kind;
			public double Bottom, Top, Origin;
			public Vertex Left { get { return Side.IsFront ? Side.Line.Start : Side.Line.End; } }
			public Vertex Right { get { return Side.IsFront ? Side.Line.End : Side.Line.Start; } }
		}

		internal sealed class AlignmentEdge
		{
			public int A, B;
			public double Delta, Period;
		}

		private static double AlignmentWrap(double value, double period)
		{
			return value - period * Math.Round(value / period);
		}

		private static void AddAlignmentPart(List<AlignmentPart> parts, Sidedef side, int kind,
			string name, string wanted, double bottom, double top, double origin)
		{
			if(top <= bottom || IsBlankTexture(name) || string.IsNullOrEmpty(name) || name[0] == '-' ||
				!string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)) return;
			parts.Add(new AlignmentPart { Side = side, Kind = kind, Bottom = bottom, Top = top, Origin = origin });
		}

		private static List<AlignmentPart> AlignmentParts(Sidedef side, string name, double height)
		{
			List<AlignmentPart> parts = new List<AlignmentPart>();
			double floor = side.Sector.FloorHeight, ceil = side.Sector.CeilHeight;
			bool upper = side.Line.IsFlagSet(General.Map.Config.UpperUnpeggedFlag);
			bool lower = side.Line.IsFlagSet(General.Map.Config.LowerUnpeggedFlag);
			bool mirror = side.Line.IsFlagSet("2147483648");
			if(side.Other == null)
			{
				double origin = lower ? floor + height * (mirror ? 2 : 1) : (upper ? 0 : ceil);
				AddAlignmentPart(parts, side, 0, side.MiddleTexture, name, floor, ceil, origin);
			}
			else
			{
				double bf = side.Other.Sector.FloorHeight, bc = side.Other.Sector.CeilHeight;
				if(!General.Map.IsSkyFlat(side.Other.Sector.CeilTexture))
					AddAlignmentPart(parts, side, 1, side.HighTexture, name, bc, ceil,
						upper ? ceil : bc + height * (mirror ? 2 : 1));
				AddAlignmentPart(parts, side, 2, side.LowTexture, name, floor, bf, lower ? ceil : bf);
				if(side.Line.IsFlagSet("512"))
					AddAlignmentPart(parts, side, 3, side.MiddleTexture, name, Math.Max(floor, bf), Math.Min(ceil, bc), Math.Max(floor, bf));
			}
			return parts;
		}

		private void AlignTextures(bool horizontal)
		{
			// These origins describe the Doom 64 renderer, not the classic Doom masked-wall renderer.
			if(!General.Map.FormatInterface.InDoom64Mode || PickOnly || Sidedef == null) return;
			if(!(this is VisualUpper || this is VisualLower || this is VisualMiddleSingle || this is VisualMiddleDouble)) return;
			if(!Texture.IsImageLoaded) Texture.LoadImage();
			if(!Texture.IsImageLoaded || Texture.Width <= 0 || Texture.Height <= 0) return;
			string name = GetTextureName();
			int kind = this is VisualUpper ? 1 : this is VisualLower ? 2 : this is VisualMiddleDouble ? 3 : 0;
			string mirrorFlag = horizontal ? "1073741824" : "2147483648";
			bool mirrored = Sidedef.Line.IsFlagSet(mirrorFlag);
			double scale = General.Map.Config.ScaledTextureOffsets && !Texture.WorldPanning ?
				(horizontal ? Texture.Scale.x : Texture.Scale.y) : 1.0;
			if(scale <= 0) return;
			double basePeriod = (horizontal ? Texture.ScaledWidth : Texture.ScaledHeight) / scale;
			double period = basePeriod * (mirrored ? 2 : 1);
			if(period <= 0) return;
			HashSet<Sidedef> allowed = mode.IsSingleSelection ? null : new HashSet<Sidedef>(mode.GetSelectedSidedefs());
			if(allowed != null) allowed.Add(Sidedef);
			Dictionary<Sidedef, List<AlignmentPart>> cache = new Dictionary<Sidedef, List<AlignmentPart>>();
			List<AlignmentPart> initial = AlignmentParts(Sidedef, name, Texture.ScaledHeight);
			cache.Add(Sidedef, initial);
			AlignmentPart root = initial.Find(delegate(AlignmentPart p) { return p.Kind == kind; });
			if(root == null) return;
			List<AlignmentPart> queue = new List<AlignmentPart>();
			HashSet<AlignmentPart> seen = new HashSet<AlignmentPart>();
			Dictionary<Sidedef, int> indices = new Dictionary<Sidedef, int>();
			List<Sidedef> sides = new List<Sidedef>();
			List<AlignmentEdge> edges = new List<AlignmentEdge>();
			// Vertical alignment keeps the first (nearest surface) constraint for each sidedef.
			List<double> verticalOffsets = new List<double>();
			verticalOffsets.Add(Sidedef.OffsetY);
			queue.Add(root); seen.Add(root); sides.Add(Sidedef); indices.Add(Sidedef, 0);
			for(int i = 0; i < queue.Count; i++)
			{
				AlignmentPart a = queue[i];
				foreach(Vertex vertex in new Vertex[] { a.Left, a.Right })
				{
					bool right = vertex == a.Right;
					foreach(Linedef line in vertex.Linedefs)
					{
						// Only join consistently oriented faces; never cross to the reverse face of a line.
						Sidedef side = (line.Start == vertex) == right ? line.Front : line.Back;
						if(side == null || line == a.Side.Line || (allowed != null && !allowed.Contains(side))) continue;
						List<AlignmentPart> parts;
						if(!cache.TryGetValue(side, out parts))
						{
							parts = AlignmentParts(side, name, Texture.ScaledHeight);
							cache.Add(side, parts);
						}
						foreach(AlignmentPart b in parts)
						{
							if(Math.Min(a.Top, b.Top) < Math.Max(a.Bottom, b.Bottom)) continue;
							bool fresh = seen.Add(b);
							if(fresh) queue.Add(b);
							int bi;
							if(!indices.TryGetValue(side, out bi))
							{
								bi = sides.Count; indices.Add(side, bi); sides.Add(side);
								if(!horizontal) verticalOffsets.Add(verticalOffsets[indices[a.Side]] + (a.Origin - b.Origin) / scale);
							}
							// Each oriented seam is visited from both ends; record only the forward visit.
							if(horizontal && right) edges.Add(new AlignmentEdge { A = indices[a.Side], B = bi,
								Delta = (horizontal ? a.Side.Line.Length : a.Origin - b.Origin) / scale,
								Period = basePeriod * (a.Side.Line.IsFlagSet(mirrorFlag) && side.Line.IsFlagSet(mirrorFlag) ? 2 : 1) });
						}
					}
				}
				// Matching parts on the same sidedef can meet along a horizontal boundary.
				foreach(AlignmentPart b in cache[a.Side])
					if(Math.Min(a.Top, b.Top) >= Math.Max(a.Bottom, b.Bottom) && seen.Add(b)) queue.Add(b);
			}
			if(sides.Count < 2) return;
			int n = sides.Count;
			double[] x = horizontal ? SolveHorizontalAlignment(n, edges, Sidedef.OffsetX) : verticalOffsets.ToArray();
			// Round only after solving; retain the root offset exactly.
			List<Sidedef> changed = new List<Sidedef>();
			for(int i = 1; i < n; i++)
			{
				int old = horizontal ? sides[i].OffsetX : sides[i].OffsetY;
				double sidePeriod = basePeriod * (sides[i].Line.IsFlagSet(mirrorFlag) ? 2 : 1);
				int value = (int)Math.Round(old + AlignmentWrap(x[i] - old, sidePeriod));
				if(value == old) continue;
				if(changed.Count == 0) mode.CreateUndo("Auto-align textures");
				if(horizontal) sides[i].OffsetX = value; else sides[i].OffsetY = value;
				changed.Add(sides[i]);
			}
			foreach(Sidedef side in changed)
				if(mode.VisualSectorExists(side.Sector))
					((BaseVisualSector)mode.GetVisualSector(side.Sector)).GetSidedefParts(side).SetupAllParts();
			mode.SetActionResult("Auto-aligned " + changed.Count + " sidedefs.");
		}

		// Shared by ordinary and donated wall alignment. The root stays fixed.
		internal static double[] SolveHorizontalAlignment(int n, List<AlignmentEdge> edges, double rootOffset)
		{
			List<AlignmentEdge>[] adjacent = new List<AlignmentEdge>[n];
			for(int i = 0; i < n; i++) adjacent[i] = new List<AlignmentEdge>();
			foreach(AlignmentEdge e in edges) { adjacent[e.A].Add(e); adjacent[e.B].Add(e); }
			double[] x = new double[n];
			bool[] assigned = new bool[n];
			Queue<int> pending = new Queue<int>();
			x[0] = rootOffset;
			assigned[0] = true; pending.Enqueue(0);
			while(pending.Count > 0)
			{
				int a = pending.Dequeue();
				foreach(AlignmentEdge e in adjacent[a])
				{
					int b = e.A == a ? e.B : e.A;
					if(assigned[b]) continue;
					x[b] = x[a] + (e.A == a ? e.Delta : -e.Delta);
					assigned[b] = true; pending.Enqueue(b);
				}
			}
			// Choose the nearest texture repetition for each seam, then solve the anchored
			// graph Laplacian by conjugate gradients (equal weight per visible connection).
			foreach(AlignmentEdge e in edges) e.Delta += e.Period * Math.Round((x[e.B] - x[e.A] - e.Delta) / e.Period);
			// Strip unconstrained branches. Their offsets can be reconstructed exactly
			// from the optimized core, without adding variables to the linear solve.
			int[] degree = new int[n];
			bool[] removed = new bool[n];
			List<int> leaves = new List<int>();
			AlignmentEdge[] parentEdge = new AlignmentEdge[n];
			for(int i = 0; i < n; i++) degree[i] = adjacent[i].Count;
			for(int i = 1; i < n; i++) if(degree[i] == 1) pending.Enqueue(i);
			while(pending.Count > 0)
			{
				int a = pending.Dequeue();
				if(removed[a] || degree[a] != 1) continue;
				foreach(AlignmentEdge e in adjacent[a])
				{
					int b = e.A == a ? e.B : e.A;
					if(removed[b]) continue;
					removed[a] = true; leaves.Add(a); parentEdge[a] = e;
					degree[a]--; degree[b]--;
					if(b != 0 && degree[b] == 1) pending.Enqueue(b);
					break;
				}
			}
			List<AlignmentEdge> core = edges.FindAll(delegate(AlignmentEdge e) { return !removed[e.A] && !removed[e.B]; });
			bool simpleLoop = core.Count > 1 && degree[0] == 2;
			for(int i = 1; i < n && simpleLoop; i++) if(!removed[i] && degree[i] != 2) simpleLoop = false;
			if(simpleLoop)
			{
				// Walk the cycle once and distribute its signed closure error uniformly.
				List<int> order = new List<int>();
				List<double> deltas = new List<double>();
				int a = 0; AlignmentEdge previous = null; double total = 0;
				do
				{
					AlignmentEdge next = adjacent[a].Find(delegate(AlignmentEdge e) { return e != previous && !removed[e.A] && !removed[e.B]; });
					if(next == null) break;
					double delta = next.A == a ? next.Delta : -next.Delta;
					a = next.A == a ? next.B : next.A;
					order.Add(a); deltas.Add(delta); total += delta; previous = next;
				} while(a != 0 && order.Count < core.Count);
				if(a == 0 && order.Count == core.Count)
				{
					double value = x[0], correction = total / order.Count;
					for(int i = 0; i < order.Count - 1; i++) { value += deltas[i] - correction; x[order[i]] = value; }
				}
				else simpleLoop = false;
			}
			if(!simpleLoop && core.Count > 0)
			{
				// Jacobi-preconditioned conjugate gradients on the remaining core.
				double[] r = new double[n], pvec = new double[n], ap = new double[n];
				foreach(AlignmentEdge e in core)
				{
					double error = x[e.B] - x[e.A] - e.Delta;
					r[e.A] += error; r[e.B] -= error;
				}
				r[0] = 0;
				double rr = 0;
				for(int i = 1; i < n; i++) if(degree[i] > 0) { pvec[i] = r[i] / degree[i]; rr += r[i] * pvec[i]; }
				for(int iteration = 0; iteration < Math.Min(n - leaves.Count, 4096) && rr > 1e-14; iteration++)
				{
					Array.Clear(ap, 0, n);
					foreach(AlignmentEdge e in core) { double d = pvec[e.A] - pvec[e.B]; ap[e.A] += d; ap[e.B] -= d; }
					double pap = 0; for(int i = 1; i < n; i++) pap += pvec[i] * ap[i];
					if(pap <= 0) break;
					double alpha = rr / pap, next = 0;
					for(int i = 1; i < n; i++) if(degree[i] > 0) { x[i] += alpha * pvec[i]; r[i] -= alpha * ap[i]; next += r[i] * r[i] / degree[i]; }
					for(int i = 1; i < n; i++) if(degree[i] > 0) pvec[i] = r[i] / degree[i] + next / rr * pvec[i];
					rr = next;
				}
			}
			for(int i = leaves.Count - 1; i >= 0; i--)
			{
				int a = leaves[i]; AlignmentEdge e = parentEdge[a];
				x[a] = e.A == a ? x[e.B] - e.Delta : x[e.A] + e.Delta;
			}
			// Integer refinement: only accept changes that reduce squared seam error.
			for(int i = 1; i < n; i++) x[i] = Math.Round(x[i]);
			for(int pass = 0; pass < 8; pass++)
			{
				bool improved = false;
				for(int i = 1; i < n; i++)
				{
					double gradient = 0;
					foreach(AlignmentEdge e in adjacent[i]) gradient += e.A == i ? x[i] - x[e.B] + e.Delta : x[i] - x[e.A] - e.Delta;
					int count = adjacent[i].Count;
					if(count == 0) continue;
					double step = Math.Round(-gradient / count);
					if(2 * step * gradient + count * step * step < -1e-9) { x[i] += step; improved = true; }
				}
				if(!improved) break;
			}
			return x;
		}

		// Select texture
		public virtual void OnSelectTexture()
		{
			if(General.Interface.IsActiveWindow)
			{
				string oldtexture = GetTextureName();
				string newtexture = General.Interface.BrowseTexture(General.Interface, oldtexture);
				if(newtexture != oldtexture)
				{
					mode.ApplySelectTexture(newtexture, false);
				}
			}
		}

		// Apply Texture
		public virtual void ApplyTexture(string texture)
		{
			mode.CreateUndo("Change texture " + texture);
			SetTexture(texture);
		}
		
		// Paste texture
		public virtual void OnPasteTexture()
		{
			if(BuilderPlug.Me.CopiedTexture != null)
			{
				mode.CreateUndo("Paste texture " + BuilderPlug.Me.CopiedTexture);
				mode.SetActionResult("Pasted texture " + BuilderPlug.Me.CopiedTexture + ".");
				SetTexture(BuilderPlug.Me.CopiedTexture);
			}
		}
		
		// Paste texture offsets
		public virtual void OnPasteTextureOffsets()
		{
			mode.CreateUndo("Paste texture offsets");
			Sidedef.OffsetX = BuilderPlug.Me.CopiedOffsets.X;
			Sidedef.OffsetY = BuilderPlug.Me.CopiedOffsets.Y;
			mode.SetActionResult("Pasted texture offsets " + Sidedef.OffsetX + ", " + Sidedef.OffsetY + ".");
			
			// Update sidedef geometry
			VisualSidedefParts parts = Sector.GetSidedefParts(Sidedef);
			parts.SetupAllParts();
		}
		
		// Copy texture
		public virtual void OnCopyTexture()
		{
			BuilderPlug.Me.CopiedTexture = GetTextureName();
			if(General.Map.Config.MixTexturesFlats) BuilderPlug.Me.CopiedFlat = GetTextureName();
			mode.SetActionResult("Copied texture " + GetTextureName() + ".");
		}

        // villsa
        public virtual void OnCopyLight()
        {
            Lights[] l = new Lights[5];
            l[0] = Sidedef.Sector.CeilColor;
            l[1] = Sidedef.Sector.FloorColor;
            l[2] = Sidedef.Sector.ThingColor;
            l[3] = Sidedef.Sector.TopColor;
            l[4] = Sidedef.Sector.LowerColor;

            BuilderPlug.Me.CopiedLights = l;
            mode.SetActionResult("Copied sector lights.");
        }

        // villsa
        public virtual void OnPasteLight()
        {
            if (BuilderPlug.Me.CopiedLights != null)
            {
                Lights[] l = new Lights[5];
                List<Sidedef> sidedefs = mode.GetSelectedSidedefs();

                mode.CreateUndo("Paste light properties");
                mode.SetActionResult("Pasted light properties.");

                l = BuilderPlug.Me.CopiedLights;
                foreach (Sidedef s in sidedefs)
                {
                    //s.Sector.CeilColor = l[0];
                    //s.Sector.FloorColor = l[1];
                    //s.Sector.ThingColor = l[2];
                    s.Sector.TopColor = l[3];
                    s.Sector.LowerColor = l[4];
                }

                Sector.UpdateSectorGeometry(true);
                mode.ShowTargetInfo();
            }
        }
		
		// Copy texture offsets
		public virtual void OnCopyTextureOffsets()
		{
			BuilderPlug.Me.CopiedOffsets = new Point(Sidedef.OffsetX, Sidedef.OffsetY);
			mode.SetActionResult("Copied texture offsets " + Sidedef.OffsetX + ", " + Sidedef.OffsetY + ".");
		}

		// Copy properties
		public virtual void OnCopyProperties()
		{
			BuilderPlug.Me.CopiedSidedefProps = new SidedefProperties(Sidedef);
			mode.SetActionResult("Copied sidedef properties.");
		}

		// Paste properties
		public virtual void OnPasteProperties()
		{
			if(BuilderPlug.Me.CopiedSidedefProps != null)
			{
				mode.CreateUndo("Paste sidedef properties");
				mode.SetActionResult("Pasted sidedef properties.");
				BuilderPlug.Me.CopiedSidedefProps.Apply(Sidedef);
				
				// Update sectors on both sides
				BaseVisualSector front = (BaseVisualSector)mode.GetVisualSector(Sidedef.Sector);
				if(front != null) front.Changed = true;
				if(Sidedef.Other != null)
				{
					BaseVisualSector back = (BaseVisualSector)mode.GetVisualSector(Sidedef.Other.Sector);
					if(back != null) back.Changed = true;
				}
				mode.ShowTargetInfo();
			}
		}
		
		// Return texture name
		public virtual string GetTextureName() { return ""; }
		
		// Select button pressed
		public virtual void OnSelectBegin()
		{
			mode.LockTarget();
			dragstartanglexy = General.Map.VisualCamera.AngleXY;
			dragstartanglez = General.Map.VisualCamera.AngleZ;
			dragorigin = pickintersect;
			startoffsetx = Sidedef.OffsetX;
			startoffsety = Sidedef.OffsetY;
			prevoffsetx = Sidedef.OffsetX;
			prevoffsety = Sidedef.OffsetY;
		}
		
		// Select button released
		public virtual void OnSelectEnd()
		{
			mode.UnlockTarget();
			
			// Was dragging?
			if(uvdragging)
			{
				// Dragging stops now
				uvdragging = false;
			}
			else
			{
				// Add/remove selection
				if(this.selected)
				{
					this.selected = false;
					mode.RemoveSelectedObject(this);
				}
				else
				{
					this.selected = true;
					mode.AddSelectedObject(this);
				}
			}
		}
		
		// Edit button released
		public virtual void OnEditEnd()
		{
			if(General.Interface.IsActiveWindow)
			{
				List<Linedef> linedefs = mode.GetSelectedLinedefs();
				DialogResult result = General.Interface.ShowEditLinedefs(linedefs);
				if(result == DialogResult.OK)
				{
					foreach(Linedef l in linedefs)
					{
						if(l.Front != null)
						{
							VisualSector vs = mode.GetVisualSector(l.Front.Sector);
							if(vs != null)
								(vs as BaseVisualSector).Changed = true;
						}
						
						if(l.Back != null)
						{
							VisualSector vs = mode.GetVisualSector(l.Back.Sector);
							if(vs != null)
								(vs as BaseVisualSector).Changed = true;
						}
					}
				}
			}
		}
		
		// Mouse moves
		public virtual void OnMouseMove(MouseEventArgs e)
		{
			// Dragging UV?
			if(uvdragging)
			{
				UpdateDragUV();
			}
			else
			{
				// Select button pressed?
				if(General.Actions.CheckActionActive(General.ThisAssembly, "visualselect"))
				{
					// Check if tolerance is exceeded to start UV dragging
					float deltaxy = General.Map.VisualCamera.AngleXY - dragstartanglexy;
					float deltaz = General.Map.VisualCamera.AngleZ - dragstartanglez;
					if((Math.Abs(deltaxy) + Math.Abs(deltaz)) > DRAG_ANGLE_TOLERANCE)
					{
						mode.PreAction(UndoGroup.TextureOffsetChange);
						mode.CreateUndo("Change texture offsets");

						// Start drag now
						uvdragging = true;
						mode.Renderer.ShowSelection = false;
						mode.Renderer.ShowHighlight = false;
						UpdateDragUV();
					}
				}
			}
		}
		
		// This is called to update UV dragging
		protected virtual void UpdateDragUV()
		{
			float u_ray;
			
			// Calculate intersection position
			Line2D ray = new Line2D(General.Map.VisualCamera.Position, General.Map.VisualCamera.Target);
			Sidedef.Line.Line.GetIntersection(ray, out u_ray);
			Vector3D intersect = General.Map.VisualCamera.Position + (General.Map.VisualCamera.Target - General.Map.VisualCamera.Position) * u_ray;
			
			// Calculate offsets
			Vector3D dragdelta = intersect - dragorigin;
			Vector3D dragdeltaxy = dragdelta * deltaxy;
			Vector3D dragdeltaz = dragdelta * deltaz;
			float offsetx = dragdeltaxy.GetLength();
			float offsety = dragdeltaz.GetLength();
			if((Math.Sign(dragdeltaxy.x) < 0) || (Math.Sign(dragdeltaxy.y) < 0) || (Math.Sign(dragdeltaxy.z) < 0)) offsetx = -offsetx;
			if((Math.Sign(dragdeltaz.x) < 0) || (Math.Sign(dragdeltaz.y) < 0) || (Math.Sign(dragdeltaz.z) < 0)) offsety = -offsety;
			
			// Apply offsets
			int newoffsetx = startoffsetx - (int)Math.Round(offsetx);
			int newoffsety = startoffsety + (int)Math.Round(offsety);
			mode.ApplyTextureOffsetChange(prevoffsetx - newoffsetx, prevoffsety - newoffsety);
			prevoffsetx = newoffsetx;
			prevoffsety = newoffsety;
			
			mode.ShowTargetInfo();
		}
		
		// Sector brightness change
		public virtual void OnChangeTargetBrightness(bool up)
		{
			if(!Sector.Changed)
			{
				// Change brightness
				mode.CreateUndo("Change sector brightness", UndoGroup.SectorBrightnessChange, Sector.Sector.FixedIndex);

				if(up)
					Sector.Sector.Brightness = General.Map.Config.BrightnessLevels.GetNextHigher(Sector.Sector.Brightness);
				else
					Sector.Sector.Brightness = General.Map.Config.BrightnessLevels.GetNextLower(Sector.Sector.Brightness);
				
				mode.SetActionResult("Changed sector brightness to " + Sector.Sector.Brightness + ".");

				Sector.Sector.UpdateCache();
				
				// Rebuild sector
				Sector.Changed = true;

				// Go for all things in this sector
				foreach(Thing t in General.Map.Map.Things)
				{
					if(t.Sector == Sector.Sector)
					{
						if(mode.VisualThingExists(t))
						{
							// Update thing
							BaseVisualThing vt = (mode.GetVisualThing(t) as BaseVisualThing);
							vt.Changed = true;
						}
					}
				}
			}
		}
		
		// Texture offset change
		public virtual void OnChangeTextureOffset(int horizontal, int vertical)
		{
			if((General.Map.UndoRedo.NextUndo == null) || (General.Map.UndoRedo.NextUndo.TicketID != undoticket))
				undoticket = mode.CreateUndo("Change texture offsets");
			
			// Apply offsets
			Sidedef.OffsetX -= horizontal;
			Sidedef.OffsetY -= vertical;

			mode.SetActionResult("Changed texture offsets to " + Sidedef.OffsetX + ", " + Sidedef.OffsetY + ".");
			
			// Update sidedef geometry
			VisualSidedefParts parts = Sector.GetSidedefParts(Sidedef);
			parts.SetupAllParts();
		}
		
		#endregion
	}
}
