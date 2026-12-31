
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
using System.IO;
using System.Drawing;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Config;   // villsa
using CodeImp.DoomBuilder.Data;

#endregion

namespace CodeImp.DoomBuilder.IO
{
	internal class Doom64MapSetIO : MapSetIO
	{
		#region ================== Constants

		private const int THING_SIZE = 14;
		private const int VERTEX_SIZE = 8;
		private const int LINEDEF_SIZE = 16;
		private const int SIDEDEF_SIZE = 12;
		private const int SECTOR_SIZE = 24;
		private const int LIGHT_SIZE = 6;

		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		public Doom64MapSetIO(WAD wad, MapManager manager) : base(wad, manager)
		{
		}

        #endregion

        #region ================== Properties

        public override int MaxSidedefs { get { return ushort.MaxValue; } }
		public override int MaxVertices { get { return ushort.MaxValue; } }
		public override int MaxLinedefs { get { return ushort.MaxValue; } }
		public override int MaxSectors { get { return ushort.MaxValue; } }
		public override int MaxThings { get { return int.MaxValue; } }
		public override int MinTextureOffset { get { return short.MinValue; } }
		public override int MaxTextureOffset { get { return short.MaxValue; } }
		// VERTEXES is 16.16 fixed point, so vertices may sit between whole units (the original maps do this).
		// 5 decimals is finer than 1/65536, so a read/snap/write cycle preserves the stored value.
		public override int VertexDecimals { get { return 5; } }
		// Things are stored as whole Int16 units
		public override int ThingDecimals { get { return 0; } }
		public override string DecimalsFormat { get { return "0.#####"; } }
		public override int MaxTag { get { return short.MaxValue; } }
		public override int MinTag { get { return short.MinValue; } }
        public override int MaxAction { get { return 511; } }
        public override int MinAction { get { return ushort.MinValue; } }
		public override int MaxEffect { get { return ushort.MaxValue; } }
		public override int MinEffect { get { return ushort.MinValue; } }
		public override int MaxBrightness { get { return short.MaxValue; } }
		public override int MinBrightness { get { return short.MinValue; } }
		public override int MaxThingType { get { return ushort.MaxValue; } }
		public override int MinThingType { get { return ushort.MinValue; } }
		public override double MaxCoordinate { get { return (double)short.MaxValue; } }
		public override double MinCoordinate { get { return (double)short.MinValue; } }

        #endregion

        #region ================== Light Functions

        // Compare only the fields the native light writer has always compared.
        // Alpha and the sector's own tag are not part of a LIGHTS matching key.
        private struct LightSlotKey : IEquatable<LightSlotKey>
        {
            private readonly int originalIndex;
            private readonly ulong colorTag;

            internal LightSlotKey(int originalIndex, ulong colorTag)
            {
                this.originalIndex = originalIndex;
                this.colorTag = colorTag;
            }

            public bool Equals(LightSlotKey other)
            {
                return originalIndex == other.originalIndex && colorTag == other.colorTag;
            }

            public override bool Equals(object obj)
            {
                return obj is LightSlotKey && Equals((LightSlotKey)obj);
            }

            public override int GetHashCode()
            {
                return unchecked((originalIndex * 397) ^ colorTag.GetHashCode());
            }
        }

        // Only lives during one write. Keep entries in creation order; the
        // dictionaries are never enumerated to determine the native lump order.
        private sealed class LightWriteTable
        {
            internal readonly List<Lights> Entries = new List<Lights>();
            internal readonly List<int> OriginalIndices = new List<int>();
            private readonly Dictionary<LightSlotKey, int> originalSlots = new Dictionary<LightSlotKey, int>();
            private readonly Dictionary<ulong, int> taggedColors = new Dictionary<ulong, int>();

            private static ulong ColorTag(Lights light)
            {
                return ((ulong)unchecked((ushort)light.tag) << 24) |
                       ((ulong)light.color.r << 16) |
                       ((ulong)light.color.g << 8) | (ulong)light.color.b;
            }

            internal int Add(Lights light)
            {
                // Direct grayscale values do not consume a LIGHTS entry.
                if(light.isDirect && light.color.r == light.color.g &&
                   light.color.r == light.color.b && light.tag == 0)
                    return light.color.r;

                ulong colorTag = ColorTag(light);
                int index;
                int originalIndex = light.hasOriginalIndex ? light.originalIndex : -1;
                LightSlotKey slot = new LightSlotKey(originalIndex, colorTag);

                // Preserve exact physical sharing first, even between sectors with
                // different tags (important for MAP23/MAP29 interpolation).
                // A requested index with changed RGB/tag must not match an
                // unrelated entry; coincidental sharing broke MAP02 fidelity.
                if(light.hasOriginalIndex && originalSlots.TryGetValue(slot, out index))
                    return 256 + index;

                // Tagged colors can share the earliest identical RGB+tag entry:
                // native light-tag actions affect every entry with that tag.
                if(light.tag != 0 && taggedColors.TryGetValue(colorTag, out index))
                    return 256 + index;

                // Never merge unrelated untagged colors just because their RGB
                // values happen to match. Preserve the earliest physical match
                // (including the old -1 sentinel for fresh entries) in each index.
                index = Entries.Count;
                Entries.Add(light);
                OriginalIndices.Add(originalIndex);
                if(light.hasOriginalIndex || !originalSlots.ContainsKey(slot))
                    originalSlots.Add(slot, index);
                if(light.tag != 0) taggedColors.Add(colorTag, index);
                return 256 + index;
            }
        }

        #endregion

        // Rounds to the nearest integer (halves away from zero) and clamps to the Int16 range
        private static int RoundToShort(float value)
        {
            double r = Math.Round((double)value, MidpointRounding.AwayFromZero);
            if (r < short.MinValue) return short.MinValue;
            if (r > short.MaxValue) return short.MaxValue;
            return (int)r;
        }

        // Converts a map coordinate to 16.16 fixed point, clamped to the Int32 range
        private static int ToFixed16(float value)
        {
            double r = Math.Round((double)value * 65536.0, MidpointRounding.AwayFromZero);
            if (r < int.MinValue) return int.MinValue;
            if (r > int.MaxValue) return int.MaxValue;
            return (int)r;
        }

        #region ================== Texture Hash Functions

        private Dictionary<string, uint> texturehashlookup;
        private HashSet<uint> knowntexturehashes;
        private HashSet<string> warnedtextures;

        // Builds fast lookups from the texture hash table (first entry of a name wins)
        private void BuildTextureHashLookups()
        {
            texturehashlookup = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            knowntexturehashes = new HashSet<uint>();
            warnedtextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < General.Map.TextureHashKey.Count; i++)
            {
                if (!texturehashlookup.ContainsKey(General.Map.TextureHashName[i]))
                    texturehashlookup.Add(General.Map.TextureHashName[i], General.Map.TextureHashKey[i]);

                knowntexturehashes.Add(General.Map.TextureHashKey[i]);
            }
        }

        // Returns the hash to write for a texture name. originalhash is the hash that was read
        // from the map file; it is only used to keep references to textures that could not be
        // resolved to a name when the map was loaded (they would otherwise be lost on save).
        private uint GetTextureHashToWrite(string name, uint originalhash)
        {
            uint hash;

            if (string.IsNullOrEmpty(name) || name == "-" || name == "?")
            {
                // Unresolved reference from the loaded file? Keep it as it was.
                if (originalhash != 0 && !knowntexturehashes.Contains(originalhash))
                    return originalhash;

                // "None" is stored as the hash of the "?" texture
                if (texturehashlookup.TryGetValue("?", out hash))
                    return hash;

                return 0;
            }

            if (texturehashlookup.TryGetValue(name, out hash))
                return hash;

            // Not in the texture table: compute the hash instead of silently writing 0
            if (warnedtextures.Add(name))
                General.ErrorLogger.Add(ErrorType.Warning, "Texture \"" + name + "\" was not found in the loaded textures. Its hash was computed from the name.");

            return WADReader.GetTextureNameHash(name);
        }

        #endregion

            #region ================== Reading

            // This reads a map from the file and returns a MapSet
        protected virtual bool SupportsEnhanced { get { return false; } }
        protected virtual void ReadEnhancedLinks(Dictionary<int, Sector> sectors, Dictionary<int, Linedef> lines, Dictionary<int, Thing> things) { }

        public override MapSet Read(MapSet map, string mapname)
		{
			int firstindex;
			Dictionary<int, Vertex> vertexlink;
			Dictionary<int, Sector> sectorlink;

            //ReadMapInfo(map, mapname); // DON'T USE
			
			// Find the index where first map lump begins
			firstindex = wad.FindLumpIndex(mapname) + 1;
            if(!SupportsEnhanced && wad.FindLump("ENHANCED", firstindex) != null)
                throw new InvalidDataException("This map contains ENHANCED data. Open it with the Doom 64 Enhanced configuration.");

			// Read vertices
			vertexlink = ReadVertices(map, firstindex);

			// Read sectors
			sectorlink = ReadSectors(map, firstindex);

			// Read linedefs and sidedefs
			Dictionary<int, Linedef> linelink = ReadLinedefs(map, firstindex, vertexlink, sectorlink);

			// Read things
			Dictionary<int, Thing> thinglink = ReadThings(map, firstindex);
            if(SupportsEnhanced) ReadEnhancedLinks(sectorlink, linelink, thinglink);

            // Read macros
            //ReadMacros(map, firstindex);
			
			// Remove unused vertices
			map.RemoveUnusedVertices();
			
			// Return result;
			return map;
		}

        // This reads the map info header from WAD file
        /*private void ReadMapInfo(MapSet map, string mapname)
        {
            MemoryStream mem;
            BinaryReader reader;
            PixelColor color;

            if (wad.Lumps[wad.FindLumpIndex(mapname)].Length <= 0)
                return;

            Lump lump = wad.FindLump(mapname);
            mem = new MemoryStream(lump.Stream.ReadAllBytes());
            reader = new BinaryReader(mem);

            General.Map.Map.MapInfo.MapName = General.Map.Map.MapInfo.ReadString(reader);

            for (int i = 0; i < MapInfo.INTERMISSION_LINES; i++)
                map.MapInfo.IntermissionText[i] = map.MapInfo.ReadString(reader);

            General.Map.Map.MapInfo.OverrideSky = reader.ReadBoolean();
            General.Map.Map.MapInfo.Finale = reader.ReadBoolean();
            General.Map.Map.MapInfo.Type = reader.ReadByte();

            color = new PixelColor();

            color.b = reader.ReadByte();
            color.g = reader.ReadByte();
            color.r = reader.ReadByte();
            color.a = reader.ReadByte();

            General.Map.Map.MapInfo.FogColor = color;

            color.b = reader.ReadByte();
            color.g = reader.ReadByte();
            color.r = reader.ReadByte();
            color.a = reader.ReadByte();

            General.Map.Map.MapInfo.TopSkyColor = color;

            color.b = reader.ReadByte();
            color.g = reader.ReadByte();
            color.r = reader.ReadByte();
            color.a = reader.ReadByte();

            General.Map.Map.MapInfo.LowerSkyColor = color;

            General.Map.Map.MapInfo.MusicID = reader.ReadUInt16();

            // Done
            mem.Dispose();
        }*/

        // This reads the THINGS from WAD file
        private Dictionary<int, Thing> ReadThings(MapSet map, int firstindex)
		{
			MemoryStream mem;
			BinaryReader reader;
			int num, i, tag, z, x, y, type, flags;
			Dictionary<string, bool> stringflags;
			float angle;
			Thing t;
			
			// Get the lump from wad file
			Lump lump = wad.FindLump("THINGS", firstindex);
			if(lump == null) throw new Exception("Could not find required lump THINGS!");
			
			// Prepare to read the items
			mem = new MemoryStream(lump.Stream.ReadAllBytes());
            num = (int)lump.Stream.Length / THING_SIZE;
            Dictionary<int, Thing> link = new Dictionary<int, Thing>(num);
			reader = new BinaryReader(mem);
			
			// Read items from the lump
			map.SetCapacity(0, 0, 0, 0, map.Things.Count + num);
			for(i = 0; i < num; i++)
			{
				// Read properties from stream
				x = reader.ReadInt16();
				y = reader.ReadInt16();
				z = reader.ReadInt16();
				angle = Angle2D.DoomToReal(reader.ReadInt16());
				type = reader.ReadUInt16();
				flags = reader.ReadUInt16();
                tag = (short)reader.ReadUInt16();

				// Make string flags
				stringflags = new Dictionary<string, bool>();
				foreach(KeyValuePair<string, string> f in manager.Config.ThingFlags)
				{
					int fnum;
					if(int.TryParse(f.Key, out fnum)) stringflags[f.Key] = ((flags & fnum) == fnum);
				}
				
				// Create new item
				t = map.CreateThing();
                t.Update(type, x, y, z, angle, stringflags, tag, 0);
                link.Add(i, t);
			}

			// Done
			mem.Dispose();
            return link;
		}

		// This reads the VERTICES from WAD file
		// Returns a lookup table with indices
		private Dictionary<int, Vertex> ReadVertices(MapSet map, int firstindex)
		{
			MemoryStream mem;
			Dictionary<int, Vertex> link;
			BinaryReader reader;
			int num, i;
			double x, y;
			Vertex v;
			
			// Get the lump from wad file
			Lump lump = wad.FindLump("VERTEXES", firstindex);
			if(lump == null) throw new Exception("Could not find required lump VERTEXES!");

			// Prepare to read the items
			mem = new MemoryStream(lump.Stream.ReadAllBytes());
			num = (int)lump.Stream.Length / VERTEX_SIZE;
			reader = new BinaryReader(mem);

			// Create lookup table
			link = new Dictionary<int, Vertex>(num);

			// Read items from the lump
			map.SetCapacity(map.Vertices.Count + num, 0, 0, 0, 0);
			for(i = 0; i < num; i++)
			{
				// Read properties from stream
				// 16.16 fixed point; keep the fractional part
				x = reader.ReadInt32() / 65536.0;
				y = reader.ReadInt32() / 65536.0;

				// Create new item
				v = map.CreateVertex(new Vector2D((float)x, (float)y));
				
				// Add it to the lookup table
				link.Add(i, v);
			}

			// Done
			mem.Dispose();

			// Return lookup table
			return link;
		}

		// This reads the SECTORS from WAD file
		// Returns a lookup table with indices
		private Dictionary<int, Sector> ReadSectors(MapSet map, int firstindex)
		{
			MemoryStream mem;
            MemoryStream lightmem;
			Dictionary<int, Sector> link;
			BinaryReader reader;
            BinaryReader lightreader;
			int num, i, hfloor, hceil, special, tag, flags;
            int lightnum;
            int[] colors = new int[Sector.NUM_COLORS];
			uint tfloor, tceil;
            Lights[] lightColors;
            Dictionary<string, bool> stringflags;
			Sector s;
            string fname = "-";
            string cname = "-";

			// Get the lump from wad file
			Lump lump = wad.FindLump("SECTORS", firstindex);
			if(lump == null) throw new Exception("Could not find required lump SECTORS!");

            // Get the lights lump from wad file
            Lump lightlump = wad.FindLump("LIGHTS", firstindex);
            if (lightlump == null) throw new Exception("Could not find required lump LIGHTS!");

			// Prepare to read the items
			mem = new MemoryStream(lump.Stream.ReadAllBytes());
            lightmem = new MemoryStream(lightlump.Stream.ReadAllBytes());
			num = (int)lump.Stream.Length / SECTOR_SIZE;
            lightnum = (int)lightlump.Stream.Length / LIGHT_SIZE;
			reader = new BinaryReader(mem);
            lightreader = new BinaryReader(lightmem);

			// Create lookup table
			link = new Dictionary<int, Sector>(num);

            // Get light table
            lightColors = new Lights[lightnum];
            for (i = 0; i < lightnum; i++)
            {
                lightColors[i].color.r = lightreader.ReadByte();
                lightColors[i].color.g = lightreader.ReadByte();
                lightColors[i].color.b = lightreader.ReadByte();
                lightColors[i].color.a = lightreader.ReadByte();
                lightColors[i].tag = (short)lightreader.ReadUInt16();

                // styd: remember which physical LIGHTS-lump slot this entry came from, so
                // the light writer can restore the exact original sharing on save.
                lightColors[i].originalIndex = i;
                lightColors[i].hasOriginalIndex = true;
            }

            // Read items from the lump
            map.SetCapacity(0, 0, 0, map.Sectors.Count + num, 0);
			for(i = 0; i < num; i++)
			{
				// Read properties from stream
				hfloor = reader.ReadInt16();
				hceil = reader.ReadInt16();
                tfloor = reader.ReadUInt16();
                tceil = reader.ReadUInt16();
                colors[0] = reader.ReadUInt16();
                colors[1] = reader.ReadUInt16();
                colors[2] = reader.ReadUInt16();
                colors[3] = reader.ReadUInt16();
                colors[4] = reader.ReadUInt16();
				special = reader.ReadUInt16();
				tag = reader.ReadInt16();
                flags = reader.ReadUInt16();

                // Make string flags
                stringflags = new Dictionary<string, bool>();
                foreach (string f in manager.Config.SortedSectorFlags)
                {
                    int fnum;
                    if (int.TryParse(f, out fnum)) stringflags[f] = ((flags & fnum) == fnum);
                }
				
				// Create new item
				s = map.CreateSector();

                s.HashFloor = tfloor;
                s.HashCeiling = tceil;

                s.Update(stringflags, hfloor, hceil, fname, cname, special, tag, lightColors, colors);

				// Add it to the lookup table
				link.Add(i, s);
			}

			// Done
			mem.Dispose();
            lightmem.Dispose();

			// Return lookup table
			return link;
		}
		
		// This reads the LINEDEFS and SIDEDEFS from WAD file
		private Dictionary<int, Linedef> ReadLinedefs(MapSet map, int firstindex,
			Dictionary<int, Vertex> vertexlink, Dictionary<int, Sector> sectorlink)
		{
			MemoryStream linedefsmem, sidedefsmem;
			BinaryReader readline, readside;
			Lump linedefslump, sidedefslump;
			int num, numsides, i, offsetx, offsety, v1, v2;
			int s1, s2, action, sc, tag;
            uint flags;
            int switchmask;
			Dictionary<string, bool> stringflags;
			uint thigh, tmid, tlow;
			Linedef l;
			Sidedef s;
            string hname = "-";
            string lname = "-";
            string mname = "-";

			// Get the linedefs lump from wad file
			linedefslump = wad.FindLump("LINEDEFS", firstindex);
			if(linedefslump == null) throw new Exception("Could not find required lump LINEDEFS!");

			// Get the sidedefs lump from wad file
			sidedefslump = wad.FindLump("SIDEDEFS", firstindex);
			if(sidedefslump == null) throw new Exception("Could not find required lump SIDEDEFS!");

			// Prepare to read the items
			linedefsmem = new MemoryStream(linedefslump.Stream.ReadAllBytes());
			sidedefsmem = new MemoryStream(sidedefslump.Stream.ReadAllBytes());
			num = (int)linedefslump.Stream.Length / LINEDEF_SIZE;
            Dictionary<int, Linedef> linelink = new Dictionary<int, Linedef>(num);
			numsides = (int)sidedefslump.Stream.Length / SIDEDEF_SIZE;
			readline = new BinaryReader(linedefsmem);
			readside = new BinaryReader(sidedefsmem);

			// Read items from the lump
			map.SetCapacity(0, map.Linedefs.Count + num, map.Sidedefs.Count + numsides, 0, 0);
			for(i = 0; i < num; i++)
			{
				// Read properties from stream
				v1 = readline.ReadUInt16();
				v2 = readline.ReadUInt16();
				flags = readline.ReadUInt32();
				action = readline.ReadUInt16();
                tag = readline.ReadInt16();
				s1 = readline.ReadUInt16();
				s2 = readline.ReadUInt16();

                switchmask = 0;

                if ((flags & 0x2000) == 0x2000)
                    switchmask |= 0x2000;

                if ((flags & 0x4000) == 0x4000)
                    switchmask |= 0x4000;

                if ((flags & 0x8000) == 0x8000)
                    switchmask |= 0x8000;

                // styd: ML_CHECKFLOORHEIGHT captured here directly, same as the 3 bits
                // above, instead of relying on it being registered as a named flag in
                // linedefflags (Doom64_misc.cfg) - makes Switch Setup fully independent
                // of that config entry, whatever state it's in.
                if ((flags & 0x10000) == 0x10000)
                    switchmask |= 0x10000;

                // Make string flags
                stringflags = new Dictionary<string, bool>();
				foreach(string f in manager.Config.SortedLinedefFlags)
				{
					uint fnum;
					if(uint.TryParse(f, out fnum)) stringflags[f] = ((flags & fnum) == fnum);
				}
				
				// Create new linedef
				if(vertexlink.ContainsKey(v1) && vertexlink.ContainsKey(v2))
				{
					// Check if not zero-length
					if(Vector2D.ManhattanDistance(vertexlink[v1].Position, vertexlink[v2].Position) > 0.0001f)
					{
						l = map.CreateLinedef(vertexlink[v1], vertexlink[v2]);
                        linelink.Add(i, l);
                        l.Update(stringflags, action & ~511, tag, action & 511, switchmask);
						l.UpdateCache();

						// Line has a front side?
						if(s1 != ushort.MaxValue)
						{
							// Read front sidedef
							sidedefsmem.Seek(s1 * SIDEDEF_SIZE, SeekOrigin.Begin);
							if(((long)s1 * SIDEDEF_SIZE) <= (sidedefsmem.Length - SIDEDEF_SIZE))
							{
								offsetx = readside.ReadInt16();
								offsety = readside.ReadInt16();
                                thigh = readside.ReadUInt16();
                                tlow = readside.ReadUInt16();
                                tmid = readside.ReadUInt16();
								sc = readside.ReadUInt16();

								// Create front sidedef
								if(sectorlink.ContainsKey(sc))
								{
									s = map.CreateSidedef(l, true, sectorlink[sc]);

                                    s.HashTexHigh = thigh;
                                    s.HashTexMid = tmid;
                                    s.HashTexLow = tlow;

                                    s.Update(offsetx, offsety, hname, mname, lname);
								}
								else
								{
									General.ErrorLogger.Add(ErrorType.Warning, "Sidedef " + s1 + " references invalid sector " + sc + ". Sidedef has been removed and will be permanently lost when the map is saved.");
								}
							}
							else
							{
								General.ErrorLogger.Add(ErrorType.Warning, "Linedef " + i + " references invalid sidedef " + s1 + ". Sidedef has been removed and will be permanently lost when the map is saved.");
							}
						}

						// Line has a back side?
						if(s2 != ushort.MaxValue)
						{
							// Read back sidedef
							sidedefsmem.Seek(s2 * SIDEDEF_SIZE, SeekOrigin.Begin);
							if(((long)s2 * SIDEDEF_SIZE) <= (sidedefsmem.Length - SIDEDEF_SIZE))
							{
								offsetx = readside.ReadInt16();
								offsety = readside.ReadInt16();
                                thigh = readside.ReadUInt16();
                                tlow = readside.ReadUInt16();
                                tmid = readside.ReadUInt16();
								sc = readside.ReadUInt16();

								// Create back sidedef
								if(sectorlink.ContainsKey(sc))
								{
									s = map.CreateSidedef(l, false, sectorlink[sc]);

                                    s.HashTexHigh = thigh;
                                    s.HashTexMid = tmid;
                                    s.HashTexLow = tlow;

                                    s.Update(offsetx, offsety, hname, mname, lname);
								}
								else
								{
									General.ErrorLogger.Add(ErrorType.Warning, "Sidedef " + s2 + " references invalid sector " + sc + ". Sidedef has been removed and will be permanently lost when the map is saved.");
								}
							}
							else
							{
								General.ErrorLogger.Add(ErrorType.Warning, "Linedef " + i + " references invalid sidedef " + s2 + ". Sidedef has been removed and will be permanently lost when the map is saved.");
							}
						}
					}
					else
					{
						General.ErrorLogger.Add(ErrorType.Warning, "Linedef " + i + " is zero-length. Linedef has been removed and will be permanently lost when the map is saved.");
					}
				}
				else
				{
					General.ErrorLogger.Add(ErrorType.Warning, "Linedef " + i + " references one or more invalid vertices. Linedef has been removed and will be permanently lost when the map is saved.");
				}
			}

			// Done
			linedefsmem.Dispose();
			sidedefsmem.Dispose();
            return linelink;
		}

        // This reads the MACROS from WAD file
        /*private void ReadMacros(MapSet map, int firstindex)
        {
            MemoryStream mem;
            BinaryReader reader;
            int count;
            int setcount;
            int specials;
            int type, tag, batch;
            int i = 0;

            // Get the lump from wad file
            Lump lump = wad.FindLump("MACROS", firstindex);
            if (lump == null) throw new Exception("Could not find required lump MACROS!");

            if (lump.Length <= 4)
                return;

            // Prepare to read the items
            mem = new MemoryStream(lump.Stream.ReadAllBytes());
            reader = new BinaryReader(mem);

            count = reader.ReadUInt16();
            specials = reader.ReadUInt16();

            map.NumMacros = count;

            if (count > 0)
            {
                // Read items from the lump
                for(i = 0; i < count; i++)
                {
                    setcount = reader.ReadUInt16();
                    map.Macros[i] = new Macro(setcount);
                    for (int j = 0; j < setcount + 1; j++)
                    {
                        batch = reader.ReadInt16();
                        tag = reader.ReadInt16();
                        type = reader.ReadInt16();

                        if(j < setcount)    // avoid reading the 'dummy' macro
                            map.Macros[i].Set(j, type, batch, tag);
                    }
                }
            }

            // Done
            mem.Dispose();
        }*/
		
		#endregion

		#region ================== Writing

		// This writes a MapSet to the file
		public override void Write(MapSet map, string mapname, int position)
		{
			Dictionary<Vertex, int> vertexids = new Dictionary<Vertex, int>(map.Vertices.Count);
			Dictionary<Sidedef, int> sidedefids = new Dictionary<Sidedef, int>(map.Sidedefs.Count);
			Dictionary<Sector, int> sectorids = new Dictionary<Sector, int>(map.Sectors.Count);

			BuildTextureHashLookups();

            //WriteMapInfo(map, mapname);   // DON'T USE

			// First index everything
			foreach(Vertex v in map.Vertices) vertexids.Add(v, vertexids.Count);
			foreach(Sidedef sd in map.Sidedefs) sidedefids.Add(sd, sidedefids.Count);
			foreach(Sector s in map.Sectors) sectorids.Add(s, sectorids.Count);
			
			// Write lumps to wad (note the backwards order because they
			// are all inserted at position+1 when not found)
            //WriteMacros(map, position, manager.Config.MapLumpNames);
            Dictionary<Sector, int[]> lightindices = WriteLights(map, position, manager.Config.MapLumpNames);
			WriteSectors(map, position, manager.Config.MapLumpNames, lightindices);
			WriteVertices(map, position, manager.Config.MapLumpNames);
			WriteSidedefs(map, position, manager.Config.MapLumpNames, sectorids);
			WriteLinedefs(map, position, manager.Config.MapLumpNames, sidedefids, vertexids);
			WriteThings(map, position, manager.Config.MapLumpNames);
		}

        // This writes the map information to the map header lump
        /*private void WriteMapInfo(MapSet map, string mapname)
        {
            MemoryStream mem;
            BinaryWriter writer;
            Lump lump;
            string name = General.Map.Map.MapInfo.MapName;
            int musid = General.Map.Map.MapInfo.MusicID;
            PixelColor fogcolor = General.Map.Map.MapInfo.FogColor;
            PixelColor topcolor = General.Map.Map.MapInfo.TopSkyColor;
            PixelColor lowercolor = General.Map.Map.MapInfo.LowerSkyColor;
            string[] intertext = General.Map.Map.MapInfo.IntermissionText;
            bool overridesky = General.Map.Map.MapInfo.OverrideSky;
            bool finale = General.Map.Map.MapInfo.Finale;
            byte type = General.Map.Map.MapInfo.Type;

            mem = new MemoryStream();
            writer = new BinaryWriter(mem, WAD.ENCODING);

            General.Map.Map.MapInfo.WriteString(writer, name, 16);

            for (int i = 0; i < MapInfo.INTERMISSION_LINES; i++)
                map.MapInfo.WriteString(writer, intertext[i], 28);

            writer.Write((bool)overridesky);
            writer.Write((bool)finale);
            writer.Write((byte)type);
            writer.Write((int)fogcolor.ToInt());
            writer.Write((int)topcolor.ToInt());
            writer.Write((int)lowercolor.ToInt());
            writer.Write((Int16)musid);

            MapManager.RemoveSpecificLump(wad, mapname, 0, MapManager.TEMP_MAP_HEADER, manager.Config.MapLumpNames);
            lump = wad.Insert(mapname, 0, (int)mem.Length);
            lump.Stream.Seek(0, SeekOrigin.Begin);
            mem.WriteTo(lump.Stream);
            mem.Flush();
        }*/

		// Replace a map lump at its existing directory position; missing lumps
		// keep the original insertion rule immediately after the map header.
		private void WriteNativeLump(string name, int position, IDictionary maplumps, MemoryStream mem)
		{
			int insertpos = MapManager.RemoveSpecificLump(wad, name, position, MapManager.TEMP_MAP_HEADER, maplumps);
			if(insertpos == -1) insertpos = position + 1;
			if(insertpos > wad.Lumps.Count) insertpos = wad.Lumps.Count;

			Lump lump = wad.Insert(name, insertpos, (int)mem.Length);
			lump.Stream.Seek(0, SeekOrigin.Begin);
			mem.WriteTo(lump.Stream);
		}

		// This writes the THINGS to WAD file
		private void WriteThings(MapSet map, int position, IDictionary maplumps)
		{
			MemoryStream mem;
			BinaryWriter writer;
			int flags;
			
			// Create memory to write to
			mem = new MemoryStream(checked(map.Things.Count * THING_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);
			
			// Go for all things
			foreach(Thing t in map.Things)
			{
				// Convert flags
				flags = 0;
				foreach(KeyValuePair<string, bool> f in t.Flags)
				{
					int fnum;
					if(f.Value && int.TryParse(f.Key, out fnum)) flags |= fnum;
				}

				// Write properties to stream
				writer.Write((Int16)RoundToShort(t.Position.x));
				writer.Write((Int16)RoundToShort(t.Position.y));
				writer.Write((Int16)RoundToShort(t.Position.z));
				writer.Write((Int16)(((Angle2D.RealToDoom(t.Angle) % 360) + 360) % 360));
				writer.Write((UInt16)t.Type);
				writer.Write((UInt16)flags);
                writer.Write((short)t.Tag);
			}
			
			WriteNativeLump("THINGS", position, maplumps, mem);
		}

		// This writes the VERTEXES to WAD file
		private void WriteVertices(MapSet map, int position, IDictionary maplumps)
		{
			MemoryStream mem;
			BinaryWriter writer;

			// Create memory to write to
			mem = new MemoryStream(checked(map.Vertices.Count * VERTEX_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);

			// Go for all vertices
			foreach(Vertex v in map.Vertices)
			{
				// Write properties to stream
				writer.Write(ToFixed16(v.Position.x));
				writer.Write(ToFixed16(v.Position.y));
			}

			WriteNativeLump("VERTEXES", position, maplumps, mem);
		}

		// This writes the LINEDEFS to WAD file
		private void WriteLinedefs(MapSet map, int position, IDictionary maplumps, IDictionary<Sidedef, int> sidedefids, IDictionary<Vertex, int> vertexids)
		{
			MemoryStream mem;
			BinaryWriter writer;
			ushort sid;
            uint flags;
			
			// Create memory to write to
			mem = new MemoryStream(checked(map.Linedefs.Count * LINEDEF_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);

			// Go for all lines
			foreach(Linedef l in map.Linedefs)
			{
				// Convert flags
				flags = 0;
				foreach(KeyValuePair<string, bool> f in l.Flags)
				{
					uint fnum;
                    if (f.Value && uint.TryParse(f.Key, out fnum)) flags |= fnum;
				}
				
				// Write properties to stream
				writer.Write((UInt16)vertexids[l.Start]);
				writer.Write((UInt16)vertexids[l.End]);
				writer.Write((UInt32)(flags | unchecked((uint)l.SwitchMask)));
                writer.Write((UInt16)((l.Action & 511) | (l.Activate & ~511)));
                writer.Write((UInt16)l.Tag);

				// Front sidedef
				if(l.Front == null) sid = ushort.MaxValue;
					else sid = (UInt16)sidedefids[l.Front];
				writer.Write(sid);

				// Back sidedef
				if(l.Back == null) sid = ushort.MaxValue;
					else sid = (UInt16)sidedefids[l.Back];
				writer.Write(sid);
			}

			WriteNativeLump("LINEDEFS", position, maplumps, mem);
		}

		// This writes the SIDEDEFS to WAD file
		private void WriteSidedefs(MapSet map, int position, IDictionary maplumps, IDictionary<Sector, int> sectorids)
		{
			MemoryStream mem;
			BinaryWriter writer;
            int low, mid, top;

			// Create memory to write to
			mem = new MemoryStream(checked(map.Sidedefs.Count * SIDEDEF_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);

			// Go for all sidedefs
			foreach(Sidedef sd in map.Sidedefs)
			{
				// Write properties to stream
				writer.Write((Int16)sd.OffsetX);
				writer.Write((Int16)sd.OffsetY);

                top = (int)GetTextureHashToWrite(sd.HighTexture, sd.HashTexHigh);
                low = (int)GetTextureHashToWrite(sd.LowTexture, sd.HashTexLow);
                mid = (int)GetTextureHashToWrite(sd.MiddleTexture, sd.HashTexMid);

                writer.Write((Int16)top);
                writer.Write((Int16)low);
                writer.Write((Int16)mid);
				writer.Write((UInt16)sectorids[sd.Sector]);
			}

			WriteNativeLump("SIDEDEFS", position, maplumps, mem);
        }

        // This writes the LIGHTS to WAD file
        private Dictionary<Sector, int[]> WriteLights(MapSet map, int position, IDictionary maplumps)
        {
            MemoryStream mem;
            BinaryWriter writer;

            LightWriteTable table = new LightWriteTable();
            Dictionary<Sector, int[]> sectorWrittenIndices = new Dictionary<Sector, int[]>(map.Sectors.Count);

            // styd: construct indices properly — each slot = unique entry
            foreach (Sector s in map.Sectors)
            {
                int[] indices = new int[5];
                indices[0] = table.Add(s.FloorColor);
                indices[1] = table.Add(s.CeilColor);
                indices[2] = table.Add(s.ThingColor);
                indices[3] = table.Add(s.TopColor);
                indices[4] = table.Add(s.LowerColor);
                sectorWrittenIndices[s] = indices;
            }

            // styd: reorder the collected LIGHTS entries to match their original physical
            // position in the source WAD when known, so re-saving an unmodified map
            // reproduces the exact original LIGHTS lump content AND order - not just the
            // same set of colors at different offsets. Entries without a known original
            // position (freshly created sectors, or colors manually re-pointed via the
            // Index field) are placed after all the ones that do have one, keeping their
            // relative creation order among themselves.
            List<Lights> light = table.Entries;
            List<int> lightOriginalIndex = table.OriginalIndices;
            int[] order = new int[light.Count];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;

            Array.Sort(order, (a, b) =>
            {
                int oa = lightOriginalIndex[a];
                int ob = lightOriginalIndex[b];
                if (oa == -1 && ob == -1) return a.CompareTo(b);
                if (oa == -1) return 1;
                if (ob == -1) return -1;
                return oa.CompareTo(ob);
            });

            int[] remap = new int[light.Count];
            for (int newIndex = 0; newIndex < order.Length; newIndex++)
                remap[order[newIndex]] = newIndex;

            foreach (Sector s in map.Sectors)
            {
                int[] indices = sectorWrittenIndices[s];
                for (int k = 0; k < indices.Length; k++)
                {
                    if (indices[k] >= 256)
                        indices[k] = 256 + remap[indices[k] - 256];
                }
            }

            mem = new MemoryStream(checked(light.Count * LIGHT_SIZE));
            writer = new BinaryWriter(mem, WAD.ENCODING);

            foreach (int oldIndex in order)
            {
                Lights l = light[oldIndex];
                // Write properties to stream
                writer.Write((byte)l.color.r);
                writer.Write((byte)l.color.g);
                writer.Write((byte)l.color.b);
                writer.Write((byte)0);
                writer.Write((UInt16)l.tag);
            }

            WriteNativeLump("LIGHTS", position, maplumps, mem);
            return sectorWrittenIndices;
        }

        // This writes the SECTORS to WAD file
        private void WriteSectors(MapSet map, int position, IDictionary maplumps, Dictionary<Sector, int[]> sectorWrittenIndices)
		{
			MemoryStream mem;
			BinaryWriter writer;
            int flr, ceil;
            int flags;

			// Create memory to write to
			mem = new MemoryStream(checked(map.Sectors.Count * SECTOR_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);

			// Go for all sectors
			foreach(Sector s in map.Sectors)
			{
				// Write properties to stream
				writer.Write((Int16)s.FloorHeight);
				writer.Write((Int16)s.CeilHeight);

                flr = (int)GetTextureHashToWrite(s.FloorTexture, s.HashFloor);
                ceil = (int)GetTextureHashToWrite(s.CeilTexture, s.HashCeiling);

                writer.Write((Int16)flr);
                writer.Write((Int16)ceil);

                // styd: use the indices actually written in LIGHTS
                int[] idx = sectorWrittenIndices[s];
                writer.Write((Int16)idx[0]); // FloorColor
                writer.Write((Int16)idx[1]); // CeilColor
                writer.Write((Int16)idx[2]); // ThingColor
                writer.Write((Int16)idx[3]); // TopColor
                writer.Write((Int16)idx[4]); // LowerColor

                writer.Write((UInt16)s.Effect);
				writer.Write((UInt16)s.Tag);

                // Convert flags
                flags = 0;
                foreach (KeyValuePair<string, bool> f in s.Flags)
                {
                    int fnum;
                    if (f.Value && int.TryParse(f.Key, out fnum)) flags |= fnum;
                }

                writer.Write((UInt16)flags);
			}

			WriteNativeLump("SECTORS", position, maplumps, mem);
		}

        // This writes the MACROS to WAD file
        /*private void WriteMacros(MapSet map, int position, IDictionary maplumps)
        {
            MemoryStream mem;
            BinaryWriter writer;
            Lump lump;
            int insertpos;
            int count = 0;
            int specials = 0;
            int i = 0;

            // Create memory to write to
            mem = new MemoryStream();
            writer = new BinaryWriter(mem, WAD.ENCODING);

            // find line with highest action type
            foreach (Linedef l in map.Linedefs)
            {
                if (l.Action >= 256)
                {
                    if(i < l.Action)
                        i = l.Action;
                }
            }

            // set number of macros
            if (i <= 0)
                count = 1;
            else
                count = (i - 256) + 1;

            // count macro actions per batch
            for (i = 0; i < count; i++)
            {
                // empty macro? then allocate a blank one
                if (General.Map.Map.Macros[i] == null)
                    General.Map.Map.Macros[i] = new Macro(1);

                specials += General.Map.Map.Macros[i].Count;
            }

            // write macro count and action count
            writer.Write((UInt16)count);
            writer.Write((UInt16)specials);

            // write actual macro data
            for (i = 0; i < count; i++)
            {
                Macro m = General.Map.Map.Macros[i];

                writer.Write((UInt16)m.Count);

                for (int j = 0; j < m.Count; j++)
                {
                    writer.Write((UInt16)m.MacroData[j].batch);
                    writer.Write((UInt16)m.MacroData[j].tag);
                    writer.Write((UInt16)m.MacroData[j].type);
                }

                // write 'dummy' macro padding at end
                writer.Write((UInt16)0);
                writer.Write((UInt16)0);
                writer.Write((UInt16)0);
            }

            // Find insert position and remove old lump
            insertpos = MapManager.RemoveSpecificLump(wad, "MACROS", position, MapManager.TEMP_MAP_HEADER, maplumps);
            if (insertpos == -1) insertpos = position + 1;
            if (insertpos > wad.Lumps.Count) insertpos = wad.Lumps.Count;

            // Create the lump from memory
            lump = wad.Insert("MACROS", insertpos, (int)mem.Length);
            lump.Stream.Seek(0, SeekOrigin.Begin);
            mem.WriteTo(lump.Stream);
        }*/
		
		#endregion
	}
}
