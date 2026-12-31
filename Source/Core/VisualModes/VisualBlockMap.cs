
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
using CodeImp.DoomBuilder.Windows;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Actions;
using CodeImp.DoomBuilder.Geometry;
using System.Drawing;
using SlimDX;
using CodeImp.DoomBuilder.Editing;

#endregion

namespace CodeImp.DoomBuilder.VisualModes
{
	public sealed class VisualBlockMap
	{
		#region ================== Constants
		
		public const int BLOCK_SIZE_SHIFT = 7;
		public const int BLOCK_SIZE = 1 << BLOCK_SIZE_SHIFT;
		public const float BLOCK_RADIUS = BLOCK_SIZE * Angle2D.SQRT2;
		
		#endregion
		
		#region ================== Variables
		
		// Blocks
		private Dictionary<ulong, VisualBlockEntry> blockmap;
		
		// State
		private bool isdisposed;
		
		#endregion
		
		#region ================== Properties
		
		public bool IsDisposed { get { return isdisposed; } }
		
		#endregion
		
		#region ================== Constructor / Disposer
		
		// Constructor
		internal VisualBlockMap()
		{
			// Initialize
			blockmap = new Dictionary<ulong,VisualBlockEntry>();
		}
		
		// Disposer
		internal void Dispose()
		{
			// Not already disposed?
			if(!isdisposed)
			{
				// Clean up
				blockmap = null;
				
				// Done
				isdisposed = true;
			}
		}
		
		#endregion
		
		#region ================== Methods
		
		// This returns the block coordinates
		public Point GetBlockCoordinates(Vector2D v)
		{
			return new Point((int)v.x >> BLOCK_SIZE_SHIFT,
							 (int)v.y >> BLOCK_SIZE_SHIFT);
		}

		// This returns the block center in world coordinates
		public Vector2D GetBlockCenter(Point p)
		{
			return new Vector2D((float)((p.X << BLOCK_SIZE_SHIFT) + (BLOCK_SIZE >> 1)),
								(float)((p.Y << BLOCK_SIZE_SHIFT) + (BLOCK_SIZE >> 1)));
		}

		// This returns the key for a block at the given coordinates
		// TODO: Could we just use the Point struct as key?
		private ulong GetBlockKey(Point p)
		{
			return unchecked( ((ulong)(uint)p.X << 32) + (ulong)(uint)p.Y );
		}
		
		// This returns the block with the given coordinates
		// Creates the block if it doesn't exist yet
		public VisualBlockEntry GetBlock(Point p)
		{
			ulong k = GetBlockKey(p);
			VisualBlockEntry block;
			if(!blockmap.TryGetValue(k, out block))
				blockmap.Add(k, block = new VisualBlockEntry());
			return block;
		}
		
		// This clears the blockmap
		public void Clear()
		{
			blockmap = new Dictionary<ulong,VisualBlockEntry>();
		}
		
		// This returns a range of blocks in a square
		public List<VisualBlockEntry> GetSquareRange(RectangleF rect)
		{
			// Calculate block coordinates
			Point lt = GetBlockCoordinates(new Vector2D(rect.Left, rect.Top));
			Point rb = GetBlockCoordinates(new Vector2D(rect.Right, rect.Bottom));
			
			// Go through the range to make a list
			int entriescount = (rb.X - lt.X) * (rb.Y - lt.Y);
			List<VisualBlockEntry> entries = new List<VisualBlockEntry>(entriescount);
			for(int x = lt.X; x <= rb.X; x++)
			{
				for(int y = lt.Y; y <= rb.Y; y++)
				{
					entries.Add(GetBlock(new Point(x, y)));
				}
			}

			// Return list
			return entries;
		}

		// This returns a range of blocks in a frustum
		public List<VisualBlockEntry> GetFrustumRange(ProjectedFrustum2D frustum)
		{
			return GetFrustumRange(frustum, new List<VisualBlockEntry>());
		}

		// This does the same, but fills the given list (which is cleared first) instead of creating a new one
		public List<VisualBlockEntry> GetFrustumRange(ProjectedFrustum2D frustum, List<VisualBlockEntry> entries)
		{
			return GetFrustumRange(frustum, entries, true);
		}

		// Rendering only reads existing geometry. Do not populate the sparse grid
		// with empty cells merely because the camera can see them.
		internal List<VisualBlockEntry> GetExistingFrustumRange(ProjectedFrustum2D frustum, List<VisualBlockEntry> entries)
		{
			return GetFrustumRange(frustum, entries, false);
		}

		private List<VisualBlockEntry> GetFrustumRange(ProjectedFrustum2D frustum, List<VisualBlockEntry> entries, bool create)
		{
			entries.Clear();
			
			// Make square range from frustum circle
			// This will be the range in which we will test blocks
			Point lt = GetBlockCoordinates(frustum.Center - frustum.Radius);
			Point rb = GetBlockCoordinates(frustum.Center + frustum.Radius);

			// Constants we need
			float blockfrustumdistance2 = (frustum.Radius * frustum.Radius) + (BLOCK_RADIUS * BLOCK_RADIUS);
			
			// Go through the range to make a list
			int entriescount = (rb.X - lt.X) * (rb.Y - lt.Y);
			if(create && entries.Capacity < entriescount) entries.Capacity = entriescount;
			for(int x = lt.X; x <= rb.X; x++)
			{
				for(int y = lt.Y; y <= rb.Y; y++)
				{
					// First check if the block circle is intersecting the frustum circle
					Point block = new Point(x, y);
					Vector2D blockcenter = GetBlockCenter(block);
					if(Vector2D.DistanceSq(frustum.Center, blockcenter) < blockfrustumdistance2)
					{
						// Add the block if the block circle is inside the frustum
						if(frustum.IntersectCircle(blockcenter, BLOCK_RADIUS))
							CollectBlock(block, entries, create);
					}
				}
			}
			
			// Return list
			return entries;
		}

		// This returns all blocks along the given line
		public List<VisualBlockEntry> GetLineBlocks(Vector2D v1, Vector2D v2)
		{
			int entriescount = (int)(Vector2D.ManhattanDistance(v1, v2) * 2.0f) / BLOCK_SIZE;
			List<VisualBlockEntry> entries = new List<VisualBlockEntry>(entriescount);
			WalkLineBlocks(v1, v2, entries, null, true);
			return entries;
		}

		// Picking reads the cells along a ray but does not need to create empty ones.
		internal List<VisualBlockEntry> GetExistingLineBlocks(Vector2D v1, Vector2D v2)
		{
			List<VisualBlockEntry> entries = new List<VisualBlockEntry>();
			WalkLineBlocks(v1, v2, entries, null, false);
			return entries;
		}

		private void CollectBlock(Point p, List<VisualBlockEntry> entries, bool create)
		{
			if(create)
				entries.Add(GetBlock(p));
			else
			{
				VisualBlockEntry block;
				if(blockmap.TryGetValue(GetBlockKey(p), out block)) entries.Add(block);
			}
		}

		private void WalkLineBlocks(Vector2D v1, Vector2D v2, List<VisualBlockEntry> entries, Linedef line, bool create)
		{
			Point pos = GetBlockCoordinates(v1);
			Point end = GetBlockCoordinates(v2);

			// Preserve the original insertion fast paths for straight block rows.
			// Queries retain their original general stepping arithmetic.
			if(line != null && pos.Y == end.Y)
			{
				int dirx = Math.Sign(v2.x - v1.x);
				for(int x = pos.X; x != end.X; x += dirx)
					GetBlock(new Point(x, pos.Y)).Lines.Add(line);
				GetBlock(end).Lines.Add(line);
				return;
			}
			if(line != null && pos.X == end.X)
			{
				int diry = Math.Sign(v2.y - v1.y);
				for(int y = pos.Y; y != end.Y; y += diry)
					GetBlock(new Point(pos.X, y)).Lines.Add(line);
				GetBlock(end).Lines.Add(line);
				return;
			}

			VisitLineBlock(pos, entries, line, create);
			if(pos != end)
			{
				GridLineStepper stepper = new GridLineStepper(pos, end, v1, v2, BLOCK_SIZE, line != null);
				while(stepper.MoveNext(ref pos))
					VisitLineBlock(pos, entries, line, create);
			}
		}

		private void VisitLineBlock(Point p, List<VisualBlockEntry> entries, Linedef line, bool create)
		{
			if(entries != null) CollectBlock(p, entries, create);
			else GetBlock(p).Lines.Add(line);
		}

		// This puts a thing in the blockmap
		public void AddThingsSet(ICollection<Thing> things)
		{
			foreach(Thing t in things) AddThing(t);
		}
		
		// This puts a thing in the blockmap
		public void AddThing(Thing t)
		{
			Point p = GetBlockCoordinates(t.Position);
			VisualBlockEntry block = GetBlock(p);
			block.Things.Add(t);
		}

		// This takes a thing out of the block that it was in at the given (old) position
		public void RemoveThing(Thing t, Vector2D oldpos)
		{
			Point p = GetBlockCoordinates(oldpos);
			GetBlock(p).Things.Remove(t);
		}

		// This puts a secotr in the blockmap
		public void AddSectorsSet(ICollection<Sector> sectors)
		{
			foreach(Sector s in sectors) AddSector(s);
		}

		// This puts a sector in the blockmap
		public void AddSector(Sector s)
		{
            if(s.HasVirtualFlat) return; // Editor-only outline, no physical spatial entry.
			Point p1 = GetBlockCoordinates(new Vector2D(s.BBox.Left, s.BBox.Top));
			Point p2 = GetBlockCoordinates(new Vector2D(s.BBox.Right, s.BBox.Bottom));
			for(int x = p1.X; x <= p2.X; x++)
			{
				for(int y = p1.Y; y <= p2.Y; y++)
				{
					VisualBlockEntry block = GetBlock(new Point(x, y));
					block.Sectors.Add(s);
				}
			}
		}
		
		// This puts a whole set of linedefs in the blocks they cross
		public void AddLinedefsSet(ICollection<Linedef> lines)
		{
			foreach(Linedef l in lines) AddLinedef(l);
		}
		
		// This puts a single linedef in all blocks it crosses
		public void AddLinedef(Linedef line)
		{
			WalkLineBlocks(line.Start.Position, line.End.Position, null, line, true);
		}
		
		#endregion
	}
}
