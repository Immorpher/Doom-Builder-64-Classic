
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
using CodeImp.DoomBuilder.Map;

#endregion

namespace CodeImp.DoomBuilder.IO
{
	internal abstract class MapSetIO : IMapSetIO
	{
		#region ================== Constants

		#endregion

		#region ================== Variables

		// WAD File
		protected WAD wad;

		// Map manager
		protected MapManager manager;

		#endregion

		#region ================== Properties

		public abstract int MaxSidedefs { get; }
		public abstract int MaxVertices { get; }
		public abstract int MaxLinedefs { get; }
		public abstract int MaxSectors { get; }
		public abstract int MaxThings { get; }
		public abstract int MinTextureOffset { get; }
		public abstract int MaxTextureOffset { get; }
		public abstract int VertexDecimals { get; }
		public abstract int ThingDecimals { get; }
		public abstract string DecimalsFormat { get; }
		// Compatibility properties for plugins. Both supported formats share these capabilities.
		public bool HasLinedefTag { get { return true; } }
		public bool HasThingTag { get { return true; } }
		public bool HasCustomFields { get { return false; } }
		public bool HasThingHeight { get { return true; } }
		public abstract int MaxTag { get; }
		public abstract int MinTag { get; }
		public abstract int MaxAction { get; }
		public abstract int MinAction { get; }
		public abstract int MaxEffect { get; }
		public abstract int MinEffect { get; }
		public abstract int MaxBrightness { get; }
		public abstract int MinBrightness { get; }
		public abstract int MaxThingType { get; }
		public abstract int MinThingType { get; }
		public abstract double MaxCoordinate { get; }
		public abstract double MinCoordinate { get; }
		public bool InDoom64Mode { get { return true; } }
		
		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		internal MapSetIO(WAD wad, MapManager manager)
		{
			// Initialize
			this.wad = wad;
			this.manager = manager;
		}
		
		#endregion

		#region ================== Static Methods

		// This returns and instance of the specified IO class
		public static MapSetIO Create(string classname)
		{
			return Create(classname, null, null);
		}
		
		// This returns and instance of the specified IO class
		public static MapSetIO Create(string classname, WAD wadfile, MapManager manager)
		{
			// The only supported map formats are native Doom 64 and Doom 64 Enhanced.
			switch(classname)
			{
				case "Doom64MapSetIO": return new Doom64MapSetIO(wadfile, manager);
				case "Doom64EnhancedMapSetIO": return new Doom64EnhancedMapSetIO(wadfile, manager);
				default: throw new ArgumentException("No such map format interface found: \"" + classname + "\"");
			}
		}
		
		#endregion
		
		#region ================== Methods

		// Required implementations
		public abstract MapSet Read(MapSet map, string mapname);
		public abstract void Write(MapSet map, string mapname, int position);
		
		#endregion
	}
}
