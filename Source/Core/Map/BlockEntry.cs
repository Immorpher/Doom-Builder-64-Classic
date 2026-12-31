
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
	public class BlockEntry
	{
		#region ================== Variables
		
		// Members
		private List<Linedef> lines;
		private List<Thing> things;
		private List<Sector> sectors;
		
		#endregion
		
		#region ================== Properties
		
		// Allocate each collection only when it is first used.
		public List<Linedef> Lines { get { return GetList(ref lines); } }
		public List<Thing> Things { get { return GetList(ref things); } }
		public List<Sector> Sectors { get { return GetList(ref sectors); } }
		internal bool HasLines { get { return lines != null && lines.Count != 0; } }

		#endregion
		
		#region ================== Methods

		// The grid is built before analysis workers start, but public reads can
		// also request an empty collection concurrently. Publish just one list.
		private static List<T> GetList<T>(ref List<T> list)
		{
			List<T> current = list;
			if(current == null)
			{
				List<T> created = new List<T>(2);
				current = Interlocked.CompareExchange(ref list, created, null) ?? created;
			}
			return current;
		}

		#endregion
	}
}
