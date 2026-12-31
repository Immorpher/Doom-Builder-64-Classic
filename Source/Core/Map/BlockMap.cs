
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
using System.Threading;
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

namespace CodeImp.DoomBuilder.Map
{
	public class BlockMap<BE> where BE : BlockEntry, new()
	{
		#region ================== Constants
		
		#endregion
		
		#region ================== Variables
		
		// Blocks
		protected BE[,] blockmap;
		protected int blocksizeshift;
		protected int blocksize;
		protected Size size;
		protected RectangleF range;
		protected Vector2D rangelefttop;
		
		// State
		private bool isdisposed;
		
		#endregion
		
		#region ================== Properties
		
		public bool IsDisposed { get { return isdisposed; } }
		public Size Size { get { return size; } }
		public RectangleF Range { get { return range; } }
		public int BlockSize { get { return blocksize; } }
		
		#endregion
		
		#region ================== Constructor / Disposer
		
		// Constructor
		public BlockMap(RectangleF range)
		{
			Initialize(range, 128);
		}

		// Constructor
		public BlockMap(RectangleF range, int blocksize)
		{
			Initialize(range, blocksize);
		}

		// This initializes the blockmap
		private void Initialize(RectangleF range, int blocksize)
		{
			// Initialize
			this.range = range;
			this.blocksizeshift = General.BitsForInt(blocksize);
			this.blocksize = 1 << blocksizeshift;
			if((this.blocksize != blocksize) || (this.blocksize <= 1)) throw new ArgumentException("Block size must be a power of 2 greater than 1");
			rangelefttop = new Vector2D(range.Left, range.Top);
			Point lefttop = new Point((int)range.Left >> blocksizeshift, (int)range.Top >> blocksizeshift);
			Point rightbottom = new Point((int)range.Right >> blocksizeshift, (int)range.Bottom >> blocksizeshift);
			size = new Size((rightbottom.X - lefttop.X) + 1, (rightbottom.Y - lefttop.Y) + 1);
			blockmap = new BE[size.Width, size.Height];
			Clear();
		}
		
		// Disposer
		public void Dispose()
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
		protected Point GetBlockCoordinates(Vector2D v)
		{
			return new Point((int)(v.x - range.Left) >> blocksizeshift,
							 (int)(v.y - range.Top) >> blocksizeshift);
		}

		// This returns the block center in world coordinates
		protected Vector2D GetBlockCenter(Point p)
		{
			return new Vector2D((float)((p.X << blocksizeshift) + (blocksize >> 1)) + range.Left,
								(float)((p.Y << blocksizeshift) + (blocksize >> 1)) + range.Top);
		}
		
		// This returns true when the given block is inside range
		protected bool IsInRange(Point p)
		{
			return (p.X >= 0) && (p.X < size.Width) && (p.Y >= 0) && (p.Y < size.Height);
		}
		
		// This returns true when the given block is inside range
		public bool IsInRange(Vector2D p)
		{
			return (p.x >= range.Left) && (p.x < range.Right) && (p.y >= range.Top) && (p.y < range.Bottom);
		}
		
		// This crops a point into the range
		protected Point CropToRange(Point p)
		{
			return new Point(Math.Min(Math.Max(p.X, 0), size.Width - 1),
			                 Math.Min(Math.Max(p.Y, 0), size.Height - 1));
		}

		// This crops a point into the range
		protected int CropToRangeX(int x)
		{
			return Math.Min(Math.Max(x, 0), size.Width - 1);
		}

		// This crops a point into the range
		protected int CropToRangeY(int y)
		{
			return Math.Min(Math.Max(y, 0), size.Height - 1);
		}
		
		// This clears the blockmap without allocating unused cells.
		public virtual void Clear()
		{
			Array.Clear(blockmap, 0, blockmap.Length);
		}

		// Public lookups still return an independent, mutable block at each
		// coordinate. Concurrent readers can safely materialize an empty cell.
		private BE GetOrCreateBlock(int x, int y)
		{
			BE block = blockmap[x, y];
			if(block == null)
			{
				BE created = new BE();
				block = Interlocked.CompareExchange(ref blockmap[x, y], created, null) ?? created;
			}
			return block;
		}

		// This returns a blocks at the given coordinates, if any
		// Returns null when out of range
		public virtual BE GetBlockAt(Vector2D pos)
		{
			// Calculate block coordinates
			Point p = GetBlockCoordinates(pos);
			return IsInRange(p) ? GetOrCreateBlock(p.X, p.Y) : null;
		}

		// This returns a range of blocks in a square
		public virtual List<BE> GetSquareRange(RectangleF rect)
		{
			return GetSquareRange(rect, false);
		}

		// Read-only analysis queries do not need blocks without linedefs.
		public List<BE> GetSquareRangeWithLines(RectangleF rect)
		{
			return GetSquareRange(rect, true);
		}

		private List<BE> GetSquareRange(RectangleF rect, bool linesonly)
		{
			// Calculate block coordinates
			Point lt = GetBlockCoordinates(new Vector2D(rect.Left, rect.Top));
			Point rb = GetBlockCoordinates(new Vector2D(rect.Right, rect.Bottom));
			
			// Crop coordinates to range
			lt = CropToRange(lt);
			rb = CropToRange(rb);
			
			// Go through the range to make a list
			int entriescount = ((rb.X - lt.X) + 1) * ((rb.Y - lt.Y) + 1);
			List<BE> entries = new List<BE>(entriescount);
			for(int x = lt.X; x <= rb.X; x++)
			{
				for(int y = lt.Y; y <= rb.Y; y++)
				{
					AddQueryBlock(x, y, entries, linesonly);
				}
			}
			
			// Return list
			return entries;
		}

		// This returns all blocks along the given line
		public virtual List<BE> GetLineBlocks(Vector2D v1, Vector2D v2)
		{
			return GetLineBlocks(v1, v2, false);
		}

		public List<BE> GetLineBlocksWithLines(Vector2D v1, Vector2D v2)
		{
			return GetLineBlocks(v1, v2, true);
		}

		private List<BE> GetLineBlocks(Vector2D v1, Vector2D v2, bool linesonly)
		{
			int entriescount = (int)(Vector2D.ManhattanDistance(v1, v2) * 2.0f) / blocksize;
			List<BE> entries = new List<BE>(entriescount);
			WalkLineBlocks(v1, v2, entries, null, linesonly);
			return entries;
		}

		// Insertion and lookup share the same bounded traversal, without allocating
		// a temporary list when building the blockmap.
		private void WalkLineBlocks(Vector2D v1, Vector2D v2, List<BE> entries, Linedef line, bool linesonly)
		{
			Point pos = GetBlockCoordinates(v1);
			Point end = GetBlockCoordinates(v2);
			v1 -= rangelefttop;
			v2 -= rangelefttop;

			if(pos.Y == end.Y)
			{
				pos.X = CropToRangeX(pos.X);
				end.X = CropToRangeX(end.X);
				if(IsInRange(pos))
				{
					int dirx = Math.Sign(v2.x - v1.x);
					if(dirx != 0)
						for(int x = pos.X; x != end.X; x += dirx)
							VisitLineBlock(x, pos.Y, entries, line, linesonly);

					VisitLineBlock(end.X, end.Y, entries, line, linesonly);
				}
			}
			else if(pos.X == end.X)
			{
				pos.Y = CropToRangeY(pos.Y);
				end.Y = CropToRangeY(end.Y);
				if(IsInRange(pos))
				{
					int diry = Math.Sign(v2.y - v1.y);
					if(diry != 0)
						for(int y = pos.Y; y != end.Y; y += diry)
							VisitLineBlock(pos.X, y, entries, line, linesonly);

					VisitLineBlock(end.X, end.Y, entries, line, linesonly);
				}
			}
			else
			{
				if(IsInRange(pos)) VisitLineBlock(pos.X, pos.Y, entries, line, linesonly);
				GridLineStepper stepper = new GridLineStepper(pos, end, v1, v2, blocksize, line != null);
				while(stepper.MoveNext(ref pos))
				{
					if(IsInRange(pos)) VisitLineBlock(pos.X, pos.Y, entries, line, linesonly);
				}
			}
		}

		private void VisitLineBlock(int x, int y, List<BE> entries, Linedef line, bool linesonly)
		{
			if(entries != null) AddQueryBlock(x, y, entries, linesonly);
			else GetOrCreateBlock(x, y).Lines.Add(line);
		}

		private void AddQueryBlock(int x, int y, List<BE> entries, bool linesonly)
		{
			if(linesonly)
			{
				BE block = blockmap[x, y];
				if(block != null && block.HasLines) entries.Add(block);
			}
			else entries.Add(GetOrCreateBlock(x, y));
		}

		// This puts a thing in the blockmap
		public virtual void AddThingsSet(ICollection<Thing> things)
		{
			foreach(Thing t in things) AddThing(t);
		}
		
		// This puts a thing in the blockmap
		public virtual void AddThing(Thing t)
		{
			Point p = GetBlockCoordinates(t.Position);
			if(IsInRange(p)) GetOrCreateBlock(p.X, p.Y).Things.Add(t);
		}

		// This puts a secotr in the blockmap
		public virtual void AddSectorsSet(ICollection<Sector> sectors)
		{
			foreach(Sector s in sectors) AddSector(s);
		}

		// This puts a sector in the blockmap
		public virtual void AddSector(Sector s)
		{
            if(s.HasVirtualFlat) return; // Editor-only outline, no physical spatial entry.
			Point p1 = GetBlockCoordinates(new Vector2D(s.BBox.Left, s.BBox.Top));
			Point p2 = GetBlockCoordinates(new Vector2D(s.BBox.Right, s.BBox.Bottom));
			p1 = CropToRange(p1);
			p2 = CropToRange(p2);
			for(int x = p1.X; x <= p2.X; x++)
			{
				for(int y = p1.Y; y <= p2.Y; y++)
				{
					GetOrCreateBlock(x, y).Sectors.Add(s);
				}
			}
		}
		
		// This puts a whole set of linedefs in the blocks they cross
		public virtual void AddLinedefsSet(ICollection<Linedef> lines)
		{
			foreach(Linedef l in lines) AddLinedef(l);
		}
		
		// This puts a single linedef in all blocks it crosses
		public virtual void AddLinedef(Linedef line)
		{
			WalkLineBlocks(line.Start.Position, line.End.Position, null, line, false);
		}
		
		#endregion
	}
}
