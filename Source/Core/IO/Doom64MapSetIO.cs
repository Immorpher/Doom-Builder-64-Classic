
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
using System.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Geometry;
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
        private const int ACTION_MASK = 511;
        // Three switch display bits and ML_CHECKFLOORHEIGHT, independent of configuration.
        private const uint SWITCH_MASK = 0x1E000;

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
        public override int MaxAction { get { return ACTION_MASK; } }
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

        #region ================== Native Flags

        // The 16-bit flag fields historically parse signed decimal keys; linedefs
        // use unsigned 32-bit keys. Keep both rules, including zero/composite masks.
        private static bool TryParseFlagMask(string name, bool wide, out uint mask)
        {
            if(wide) return uint.TryParse(name, out mask);
            int signed;
            bool valid = int.TryParse(name, out signed);
            mask = unchecked((uint)signed);
            return valid;
        }

        // Parse the configuration once per lump instead of once per record.
        private sealed class NativeFlagDecoder
        {
            private readonly List<KeyValuePair<string, uint>> masks = new List<KeyValuePair<string, uint>>();
            private readonly Dictionary<string, bool> values = new Dictionary<string, bool>();

            internal NativeFlagDecoder(IEnumerable<string> names, bool wide)
            {
                foreach(string name in names)
                {
                    uint mask;
                    if(TryParseFlagMask(name, wide, out mask))
                        masks.Add(new KeyValuePair<string, uint>(name, mask));
                }
            }

            // Thing.Update, Sector.Update and Linedef.Update all copy the flags
            // into their own dictionary, so this scratch dictionary can be reused.
            internal Dictionary<string, bool> Decode(uint flags)
            {
                foreach(KeyValuePair<string, uint> mask in masks)
                    values[mask.Key] = (flags & mask.Value) == mask.Value;
                return values;
            }
        }

        private static uint EncodeFlags(Dictionary<string, bool> flags, bool wide)
        {
            uint result = 0;
            foreach(KeyValuePair<string, bool> flag in flags)
            {
                uint mask;
                if(flag.Value && TryParseFlagMask(flag.Key, wide, out mask)) result |= mask;
            }
            return result;
        }

        #endregion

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
        protected virtual void ReadEnhancedLinks(IList<EnhancedRecord> records, Dictionary<int, Sector> sectors,
            Dictionary<int, Linedef> lines, Dictionary<int, Thing> things) { }

        public override MapSet Read(MapSet map, string mapname)
        {
            return ReadNativeMap(map, mapname, null);
        }

        protected MapSet ReadNativeMap(MapSet map, string mapname, IList<EnhancedRecord> records)
		{
			int firstindex;
			Dictionary<int, Vertex> vertexlink;
			Dictionary<int, Sector> sectorlink;

			// Find the index where first map lump begins
			firstindex = wad.FindLumpIndex(mapname) + 1;
            if(!SupportsEnhanced && wad.FindLump("ENHANCED", firstindex) != null)
                throw new InvalidDataException("This map contains ENHANCED data. Open it with the Doom 64 Enhanced configuration.");

			// Read vertices
			vertexlink = ReadVertices(map, firstindex);

			// Read sectors
			sectorlink = ReadSectors(map, firstindex);

            // Only retain source-index maps needed by actual Enhanced records.
            bool indexLines = false, indexThings = false;
            if(records != null)
            {
                foreach(EnhancedRecord record in records)
                {
                    switch(record.Kind)
                    {
                        case EnhancedKind.LineLabel:
                        case EnhancedKind.NoBlockmap:
                        case EnhancedKind.MergeSides:
                        case EnhancedKind.NoBsp:
                        case EnhancedKind.Wall: indexLines = true; break;
                        case EnhancedKind.ThingLabel: indexThings = true; break;
                    }
                }
            }

			// Read linedefs and sidedefs
			Dictionary<int, Linedef> linelink = ReadLinedefs(map, firstindex, vertexlink, sectorlink, indexLines);

			// Read things
			Dictionary<int, Thing> thinglink = ReadThings(map, firstindex, indexThings);
            if(records != null) ReadEnhancedLinks(records, sectorlink, linelink, thinglink);

			// Remove unused vertices
			map.RemoveUnusedVertices();
			
			// Return result;
			return map;
		}

        // This reads the THINGS from WAD file
        private Dictionary<int, Thing> ReadThings(MapSet map, int firstindex, bool indexLinks)
		{
			MemoryStream mem;
			BinaryReader reader;
			int num, i, tag, z, x, y, type, flags;
			float angle;
			Thing t;
			
			// Get the lump from wad file
			Lump lump = wad.FindLump("THINGS", firstindex);
			if(lump == null) throw new Exception("Could not find required lump THINGS!");
			
			// Prepare to read the items
			mem = new MemoryStream(lump.Stream.ReadAllBytes());
            num = (int)lump.Stream.Length / THING_SIZE;
            Dictionary<int, Thing> link = indexLinks ? new Dictionary<int, Thing>(num) : null;
            NativeFlagDecoder flagdecoder = new NativeFlagDecoder(manager.Config.ThingFlags.Keys, false);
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

				// Create new item
				t = map.CreateThing();
                t.Update(type, x, y, z, angle, flagdecoder.Decode((uint)flags), tag, 0);
                if(link != null) link.Add(i, t);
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
            NativeFlagDecoder flagdecoder = new NativeFlagDecoder(manager.Config.SortedSectorFlags, false);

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

				// Create new item
				s = map.CreateSector();

                s.HashFloor = tfloor;
                s.HashCeiling = tceil;

                s.Update(flagdecoder.Decode((uint)flags), hfloor, hceil, fname, cname, special, tag, lightColors, colors);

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
			Dictionary<int, Vertex> vertexlink, Dictionary<int, Sector> sectorlink, bool indexLinks)
		{
			MemoryStream linedefsmem, sidedefsmem;
			BinaryReader readline, readside;
			Lump linedefslump, sidedefslump;
			int num, numsides, i, v1, v2;
			int s1, s2, action, tag;
            uint flags;
			Linedef l;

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
            Dictionary<int, Linedef> linelink = indexLinks ? new Dictionary<int, Linedef>(num) : null;
            NativeFlagDecoder flagdecoder = new NativeFlagDecoder(manager.Config.SortedLinedefFlags, true);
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

				// Create new linedef
                Vertex start, end;
				if(vertexlink.TryGetValue(v1, out start) && vertexlink.TryGetValue(v2, out end))
				{
					// Check if not zero-length
					if(Vector2D.ManhattanDistance(start.Position, end.Position) > 0.0001f)
					{
						l = map.CreateLinedef(start, end);
                        if(linelink != null) linelink.Add(i, l);
                        l.Update(flagdecoder.Decode(flags), action & ~ACTION_MASK, tag,
                                 action & ACTION_MASK, (int)(flags & SWITCH_MASK));
						l.UpdateCache();

                        ReadSidedef(map, l, i, s1, true, numsides, readside, sectorlink);
                        ReadSidedef(map, l, i, s2, false, numsides, readside, sectorlink);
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

        // A compressed native sidedef may be referenced by several linedefs.
        // Always create a separate editable side for each reference, as before.
        private static void ReadSidedef(MapSet map, Linedef line, int lineindex, int index,
            bool front, int count, BinaryReader reader, Dictionary<int, Sector> sectors)
        {
            if(index == ushort.MaxValue) return;
            if(index >= count)
            {
                General.ErrorLogger.Add(ErrorType.Warning, "Linedef " + lineindex + " references invalid sidedef " + index + ". Sidedef has been removed and will be permanently lost when the map is saved.");
                return;
            }

            reader.BaseStream.Seek(index * SIDEDEF_SIZE, SeekOrigin.Begin);
            int offsetx = reader.ReadInt16();
            int offsety = reader.ReadInt16();
            uint high = reader.ReadUInt16();
            uint low = reader.ReadUInt16();
            uint middle = reader.ReadUInt16();
            int sectorindex = reader.ReadUInt16();

            Sector sector;
            if(!sectors.TryGetValue(sectorindex, out sector))
            {
                General.ErrorLogger.Add(ErrorType.Warning, "Sidedef " + index + " references invalid sector " + sectorindex + ". Sidedef has been removed and will be permanently lost when the map is saved.");
                return;
            }

            Sidedef side = map.CreateSidedef(line, front, sector);
            side.HashTexHigh = high;
            side.HashTexMid = middle;
            side.HashTexLow = low;
            side.Update(offsetx, offsety, "-", "-", "-");
        }

		#endregion

		#region ================== Writing

		// This writes a MapSet to the file
		public override void Write(MapSet map, string mapname, int position)
		{
			Dictionary<Vertex, int> vertexids = new Dictionary<Vertex, int>(map.Vertices.Count);
			Dictionary<Sidedef, int> sidedefids = new Dictionary<Sidedef, int>(map.Sidedefs.Count);
			Dictionary<Sector, int> sectorids = new Dictionary<Sector, int>(map.Sectors.Count);

			BuildTextureHashLookups();

			// First index everything
			foreach(Vertex v in map.Vertices) vertexids.Add(v, vertexids.Count);
			foreach(Sidedef sd in map.Sidedefs) sidedefids.Add(sd, sidedefids.Count);
			foreach(Sector s in map.Sectors) sectorids.Add(s, sectorids.Count);
			
			// Write lumps to wad (note the backwards order because they
			// are all inserted at position+1 when not found)
			using(wad.DeferDirectoryWrites())
			{
				Dictionary<Sector, int[]> lightindices = WriteLights(map, position, manager.Config.MapLumpNames);
				WriteSectors(map, position, manager.Config.MapLumpNames, lightindices);
				WriteVertices(map, position, manager.Config.MapLumpNames);
				WriteSidedefs(map, position, manager.Config.MapLumpNames, sectorids);
				WriteLinedefs(map, position, manager.Config.MapLumpNames, sidedefids, vertexids);
				WriteThings(map, position, manager.Config.MapLumpNames);
			}
		}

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
			// Create memory to write to
			mem = new MemoryStream(checked(map.Things.Count * THING_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);
			
			// Go for all things
			foreach(Thing t in map.Things)
			{
				// Write properties to stream
				writer.Write((Int16)RoundToShort(t.Position.x));
				writer.Write((Int16)RoundToShort(t.Position.y));
				writer.Write((Int16)RoundToShort(t.Position.z));
				writer.Write((Int16)(((Angle2D.RealToDoom(t.Angle) % 360) + 360) % 360));
				writer.Write((UInt16)t.Type);
				writer.Write(unchecked((UInt16)EncodeFlags(t.Flags, false)));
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
			// Create memory to write to
			mem = new MemoryStream(checked(map.Linedefs.Count * LINEDEF_SIZE));
			writer = new BinaryWriter(mem, WAD.ENCODING);

			// Go for all lines
			foreach(Linedef l in map.Linedefs)
			{
				// Write properties to stream
				writer.Write((UInt16)vertexids[l.Start]);
				writer.Write((UInt16)vertexids[l.End]);
				writer.Write(EncodeFlags(l.Flags, true) | unchecked((uint)l.SwitchMask));
                writer.Write((UInt16)((l.Action & ACTION_MASK) | (l.Activate & ~ACTION_MASK)));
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

                writer.Write(unchecked((UInt16)EncodeFlags(s.Flags, false)));
			}

			WriteNativeLump("SECTORS", position, maplumps, mem);
		}

		#endregion
	}
}
