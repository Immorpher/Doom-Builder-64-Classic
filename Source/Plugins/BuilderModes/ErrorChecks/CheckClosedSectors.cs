
#region ================== Copyright (c) 2009 Boris Iwanski

/*
 * Copyright (c) 2009 Boris Iwanski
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

#endregion

namespace CodeImp.DoomBuilder.BuilderModes
{
	[ErrorChecker("Check closed sectors", true, 300)]
	public class CheckClosedSectors : ErrorChecker
	{
		#region ================== Constants

		private const int PROGRESS_STEP = 40;

		#endregion

		#region ================== Constructor / Destructor

		// Constructor
		public CheckClosedSectors()
		{
			// Total progress is done when all sectors are checked
			SetTotalProgress(General.Map.Map.Sectors.Count / PROGRESS_STEP);
		}
		
		#endregion
		
		#region ================== Methods
		
		// This runs the check
		public override void Run()
		{
			int progress = 0;
			int stepprogress = 0;
			
            // This is a simple yet effective way to check if a sector is closed.
            // Each sidedef that belongs to a sector is checked out. The lines vertices
            // are used as the key in a Dictionary. While going through all the
            // sidedefs the values associated to the keys are set with a bitwise OR.
            //
            // The idea for this method was taken from the way DEU checks for closed
            // sectors
            //
            // The starting vertex of the side gets its 1 bit set, the ending  vertex
            // of the side gets its 2 bit set.
            // The resulting dictionary will have 1, 2 or 3 as values (unlike the DEU
            // version 0 will not appear here, since we only look at sides that belong
            // to the current sector).
            // Values 1 and 2 mean that a line they belong to has no side belonging to
            // the current sector, thereby making the sector unclosed.
            // A value of 3 usually means all lines belonging to that vertex have at least
            // one side referencing the current sector. There are (rare) cases where this
            // is not true, so a second check is done for all "opposite" vertices of the
            // vertices with values 1 and 2: if the opposite vertex has a value of 3, but
            // the line between the two vertices has no side referencing the current sector,
            // then this falsely good vertex is added to the holes, too

			MapSet map = General.Map.Map;
            EnhancedSurfaceEditor.OpenWallControlCheck openControls =
                new EnhancedSurfaceEditor.OpenWallControlCheck(map);

            // The lookup is local to this checker thread and map analysis run.
			foreach(Sector s in map.Sectors)
			{
                Dictionary<Vertex, int> vertices = new Dictionary<Vertex, int>();

                // Keep the original start/end insertion order, regardless
                // of which side of the line belongs to this sector.
                foreach(Sidedef sd in s.Sidedefs)
                {
                    MarkVertex(vertices, sd.Line.Start, sd.IsFront ? 1 : 2);
                    MarkVertex(vertices, sd.Line.End, sd.IsFront ? 2 : 1);
                }

                // Closed sectors need no hole collections. For open sectors
                // keep the original reporting order but deduplicate in O(1).
                List<Vertex> foundholes = null;
                HashSet<Vertex> seen = null;
                foreach(KeyValuePair<Vertex, int> kvp in vertices)
                {
                    if(kvp.Value == 3) continue;
                    if(foundholes == null)
                    {
                        foundholes = new List<Vertex>();
                        seen = new HashSet<Vertex>();
                    }
                    if(seen.Add(kvp.Key)) foundholes.Add(kvp.Key);

                    // A good-looking opposite vertex may still be part of
                    // a hole if the connecting line has no side in this sector.
                    foreach(Linedef cl in kvp.Key.Linedefs)
                    {
                        if((cl.Front != null && cl.Front.Sector == s) ||
                            (cl.Back != null && cl.Back.Sector == s)) continue;
                        AddOppositeHole(vertices, foundholes, seen, cl.Start);
                        AddOppositeHole(vertices, foundholes, seen, cl.End);
                    }
                }

                // Intentional open wall controls are not geometry errors.
                if(foundholes != null && !openControls.Contains(s))
                    SubmitResult(new ResultSectorUnclosed(s, foundholes));

				// Handle thread interruption
				try { Thread.Sleep(0); }
				catch(ThreadInterruptedException) { return; }

				// We are making progress!
				if((++progress / PROGRESS_STEP) > stepprogress)
				{
					stepprogress = (progress / PROGRESS_STEP);
					AddProgress(1);
				}
			}
		}
		
        private static void MarkVertex(Dictionary<Vertex, int> vertices, Vertex vertex, int flags)
        {
            int value;
            vertices.TryGetValue(vertex, out value);
            vertices[vertex] = value | flags;
        }

        private static void AddOppositeHole(Dictionary<Vertex, int> vertices,
            List<Vertex> holes, HashSet<Vertex> seen, Vertex vertex)
        {
            int value;
            if(vertices.TryGetValue(vertex, out value) && value == 3 && seen.Add(vertex))
                holes.Add(vertex);
        }

		#endregion
	}
}
