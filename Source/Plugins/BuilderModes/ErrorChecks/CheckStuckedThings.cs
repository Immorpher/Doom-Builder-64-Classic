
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
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Actions;
using CodeImp.DoomBuilder.Types;
using CodeImp.DoomBuilder.Config;
using System.Threading;
using System.Drawing;

#endregion

namespace CodeImp.DoomBuilder.BuilderModes
{
	[ErrorChecker("Check stuck things", true, 1000)]
	public class CheckStuckedThings : ErrorChecker
	{
		#region ================== Constants

		private const int PROGRESS_STEP = 10;
		private const float ALLOWED_STUCK_DISTANCE = 6.0f;

		#endregion

		#region ================== Constructor / Destructor

		// Constructor
		public CheckStuckedThings()
		{
			// Total progress is done when all things are checked
			SetTotalProgress(General.Map.Map.Things.Count / PROGRESS_STEP);
		}
		
		#endregion
		
		#region ================== Methods
		
		// This runs the check
		public override void Run()
		{
			BlockMap<BlockEntry> blockmap = BuilderPlug.Me.ErrorCheckForm.BlockMap;
			int progress = 0;
			int stepprogress = 0;
			
			Thing[] things = new List<Thing>(General.Map.Map.Things).ToArray();
			NearestLinedefIndex nearest = null;
			ICollection<Linedef> lines = General.Map.Map.Linedefs;

			// Small or lightly populated maps do not need an index.
			const int minimumthings = 16;
			if(lines.Count >= 128 && things.Length >= minimumthings)
			{
				int eligible = 0;
				try
				{
					foreach(Thing t in things)
					{
						Thread.Sleep(0);
						if(General.Map.Data.GetThingInfo(t.Type).ErrorCheck >= ThingTypeInfo.THING_ERROR_INSIDE &&
						   ++eligible >= minimumthings)
						{
							nearest = new NearestLinedefIndex(lines);
							break;
						}
					}
				}
				catch(ThreadInterruptedException) { return; }
			}

			const int batchsize = 512;
			for(int offset = 0; offset < things.Length; offset += batchsize)
			{
				int first = offset;
				int count = Math.Min(batchsize, things.Length - first);
				int[] found = new int[count];
				if(!ComputeBatch(found, count, delegate(int i) { return CheckThing(things[first + i], blockmap, nearest); })) return;
				for(int i = 0; i < count; i++)
				{
					if(found[i] == 1) SubmitResult(new ResultStuckedThing(things[first + i]));
					if(found[i] == 2) SubmitResult(new ResultThingOutside(things[first + i]));
					try { Thread.Sleep(0); }
					catch(ThreadInterruptedException) { return; }
					if((++progress / PROGRESS_STEP) > stepprogress)
					{
						stepprogress = progress / PROGRESS_STEP;
						AddProgress(1);
					}
				}
			}
		}

		private int CheckThing(Thing t, BlockMap<BlockEntry> blockmap, NearestLinedefIndex nearest)
		{
			ThingTypeInfo info = General.Map.Data.GetThingInfo(t.Type);

			// Check this thing for getting stucked?
			if( (info.ErrorCheck == ThingTypeInfo.THING_ERROR_INSIDE_STUCKED) &&
				(info.Blocking > ThingTypeInfo.THING_BLOCKING_NONE))
			{
				// Make square coordinates from thing
				float blockingsize = t.Size - ALLOWED_STUCK_DISTANCE;
				Vector2D lt = new Vector2D(t.Position.x - blockingsize, t.Position.y - blockingsize);
				Vector2D rb = new Vector2D(t.Position.x + blockingsize, t.Position.y + blockingsize);

				// Go for all the lines to see if this thing is stucked
				List<BlockEntry> blocks = blockmap.GetSquareRangeWithLines(new RectangleF(lt.x, lt.y, (rb.x - lt.x), (rb.y - lt.y)));
				HashSet<Linedef> doneblocklines = new HashSet<Linedef>();
				foreach(BlockEntry b in blocks)
				{
					foreach(Linedef l in b.Lines)
					{
						// Only test when single-sided and not already checked
						if((l.Back == null) && doneblocklines.Add(l))
						{
							// Test if line ends are inside the thing
							if(PointInRect(lt, rb, l.Start.Position) ||
							   PointInRect(lt, rb, l.End.Position))
							{
								// Thing stucked in line!
								return 1;
							}
							// Test if the line intersects the square
							else if(Line2D.GetIntersection(l.Start.Position, l.End.Position, lt.x, lt.y, rb.x, lt.y) ||
									Line2D.GetIntersection(l.Start.Position, l.End.Position, rb.x, lt.y, rb.x, rb.y) ||
									Line2D.GetIntersection(l.Start.Position, l.End.Position, rb.x, rb.y, lt.x, rb.y) ||
									Line2D.GetIntersection(l.Start.Position, l.End.Position, lt.x, rb.y, lt.x, lt.y))
							{
								// Thing stucked in line!
								return 1;
							}
						}
					}
				}
			}

			// Check this thing for being outside the map?
			if(info.ErrorCheck >= ThingTypeInfo.THING_ERROR_INSIDE)
			{
				// Get the nearest line to see if the thing is outside the map
				bool outside = false;
				Linedef l = nearest != null ? nearest.Find(t.Position) : General.Map.Map.NearestLinedef(t.Position);
				if(l == null) return 2; // No usable linedef: the thing is outside the map.
				if(l.SideOfLine(t.Position) <= 0)
				{
					outside = (l.Front == null);
				}
				else
				{
					outside = (l.Back == null);
				}

				// Outside the map?
				if(outside)
				{
					// Make result
					return 2;
				}
			}

			return 0;
		}

		// Point in rect?
		private bool PointInRect(Vector2D lt, Vector2D rb, Vector2D p)
		{
			return (p.x >= lt.x) && (p.x <= rb.x) && (p.y >= lt.y) && (p.y <= rb.y);
		}
		
		#endregion
	}
}
